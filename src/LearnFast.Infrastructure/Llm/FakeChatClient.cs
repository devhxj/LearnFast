using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Llm;

/// <summary>
/// 脚本化的 <see cref="IChatClient"/> 替身，供离线演示、G7 基线回归和 V2 冒烟使用。
/// </summary>
/// <remarks>
/// 可按轮次返回流式文本、真实工具调用、截断工具调用（<see cref="ChatFinishReason.Length"/>）、
/// 提示前缀缓存用量（<see cref="UsageDetails"/>）以及模拟上下文超长异常，并支持可调延迟以覆盖流式竞态。
/// </remarks>
public sealed class FakeChatClient : IChatClient
{
    private readonly Queue<FakeChatTurn> _script;
    private int _callCount;
    private readonly List<IReadOnlyList<ChatMessage>> _recordedRequests = [];

    public FakeChatClient(IEnumerable<FakeChatTurn> script, TimeSpan? chunkDelay = null)
    {
        ArgumentNullException.ThrowIfNull(script);
        _script = new Queue<FakeChatTurn>(script);
        ChunkDelay = chunkDelay ?? TimeSpan.Zero;
    }

    public TimeSpan ChunkDelay { get; }
    public int CallCount => Volatile.Read(ref _callCount);
    public IReadOnlyList<IReadOnlyList<ChatMessage>> RecordedRequests => _recordedRequests;

    public ChatClientMetadata Metadata { get; } = new("LearnFast.FakeAI", null, "fake-text-baseline");

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var snapshot = messages.ToList();
        lock (_recordedRequests)
        {
            _recordedRequests.Add(snapshot);
        }

        Interlocked.Increment(ref _callCount);
        cancellationToken.ThrowIfCancellationRequested();

        if (ChunkDelay > TimeSpan.Zero)
        {
            await Task.Delay(ChunkDelay, cancellationToken).ConfigureAwait(false);
        }

        var turn = DequeueOrDefault();
        if (turn.ExceptionToThrow is not null)
        {
            throw turn.ExceptionToThrow;
        }

        var responseMessage = new ChatMessage(ChatRole.Assistant, turn.Contents.ToList());
        return new ChatResponse(responseMessage)
        {
            FinishReason = turn.FinishReason,
            Usage = turn.Usage,
            ModelId = "fake-text-baseline"
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var snapshot = messages.ToList();
        lock (_recordedRequests)
        {
            _recordedRequests.Add(snapshot);
        }

        Interlocked.Increment(ref _callCount);
        var turn = DequeueOrDefault();
        if (turn.ExceptionToThrow is not null)
        {
            throw turn.ExceptionToThrow;
        }

        foreach (var content in turn.Contents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (ChunkDelay > TimeSpan.Zero)
            {
                await Task.Delay(ChunkDelay, cancellationToken).ConfigureAwait(false);
            }

            if (content is TextContent text && !string.IsNullOrEmpty(text.Text))
            {
                // 分两段吐出文本以验证流式事件增量路径。
                var mid = Math.Max(1, text.Text.Length / 2);
                yield return new ChatResponseUpdate(ChatRole.Assistant, text.Text[..mid]);
                if (mid < text.Text.Length)
                {
                    if (ChunkDelay > TimeSpan.Zero)
                    {
                        await Task.Delay(ChunkDelay, cancellationToken).ConfigureAwait(false);
                    }

                    yield return new ChatResponseUpdate(ChatRole.Assistant, text.Text[mid..]);
                }
            }
            else
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            }
        }

        var terminal = new ChatResponseUpdate(ChatRole.Assistant, [])
        {
            FinishReason = turn.FinishReason
        };
        if (turn.Usage is not null)
        {
            terminal.Contents.Add(new UsageContent(turn.Usage));
        }

        yield return terminal;
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;
    }

    public void Dispose()
    {
    }

    private FakeChatTurn DequeueOrDefault()
    {
        lock (_script)
        {
            if (_script.Count > 0)
            {
                return _script.Dequeue();
            }
        }

        return FakeChatTurn.Text("（模拟模型已完成当前回合）");
    }
}

/// <summary>模拟模型单轮脚本输出。</summary>
public sealed record FakeChatTurn
{
    public IReadOnlyList<AIContent> Contents { get; init; } = [];
    public ChatFinishReason FinishReason { get; init; } = ChatFinishReason.Stop;
    public UsageDetails? Usage { get; init; }
    public Exception? ExceptionToThrow { get; init; }

    public static FakeChatTurn Text(string text, UsageDetails? usage = null) => new()
    {
        Contents = [new TextContent(text)],
        FinishReason = ChatFinishReason.Stop,
        Usage = usage
    };

    public static FakeChatTurn ToolCall(
        string callId,
        string toolName,
        IDictionary<string, object?> arguments,
        ChatFinishReason finishReason = default,
        UsageDetails? usage = null) => new()
    {
        Contents = [new FunctionCallContent(callId, toolName, arguments)],
        FinishReason = finishReason == default ? ChatFinishReason.ToolCalls : finishReason,
        Usage = usage
    };

    public static FakeChatTurn Throw(Exception exception) => new()
    {
        ExceptionToThrow = exception
    };
}
