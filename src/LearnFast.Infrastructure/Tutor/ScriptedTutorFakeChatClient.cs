using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LearnFast.Infrastructure.Llm;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Tutor;

/// <summary>
/// 离线演示与 G7 回归专用的脚本化导师假模型。
/// </summary>
/// <remarks>
/// 走真实 <see cref="FunctionCallContent"/> 工具调用序列（先调 <c>search_sources</c>，再带真实引用作答），
/// 并在练习提示、旁问、出题与记忆建议等语境下产出确定性中文响应，不依赖任何网络或外部密钥。
/// </remarks>
public sealed partial class ScriptedTutorFakeChatClient : IChatClient
{
    private readonly bool _supportsTools;
    private readonly List<IReadOnlyList<ChatMessage>> _recordedRequests = [];
    private int _callCount;

    public ScriptedTutorFakeChatClient(bool supportsTools = true)
    {
        _supportsTools = supportsTools;
    }

    public int CallCount => Volatile.Read(ref _callCount);
    public IReadOnlyList<IReadOnlyList<ChatMessage>> RecordedRequests => _recordedRequests;
    public ChatClientMetadata Metadata { get; } = new("LearnFast.FakeTutor", null, "fake-tutor-baseline");

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        lock (_recordedRequests)
        {
            _recordedRequests.Add(list);
        }

        Interlocked.Increment(ref _callCount);
        var turn = DecideNextTurn(list, options);
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, turn.Contents.ToList()))
        {
            FinishReason = turn.FinishReason,
            ModelId = "fake-tutor-baseline",
            Usage = new UsageDetails { InputTokenCount = 120, OutputTokenCount = 64 }
        };
        return Task.FromResult(response);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        lock (_recordedRequests)
        {
            _recordedRequests.Add(list);
        }

        Interlocked.Increment(ref _callCount);
        var turn = DecideNextTurn(list, options);

        foreach (var content in turn.Contents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            await Task.Yield();
        }

        yield return new ChatResponseUpdate(ChatRole.Assistant, [])
        {
            FinishReason = turn.FinishReason
        };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private FakeChatTurn DecideNextTurn(List<ChatMessage> messages, ChatOptions? options)
    {
        var joinedUser = string.Join("\n", messages.Where(m => m.Role == ChatRole.User).Select(m => m.Text ?? string.Empty));
        var instructions = options?.Instructions ?? string.Join("\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text ?? string.Empty));
        var toolResults = messages.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();

        // 1. 临时旁问：直接围绕摘录回答，绝不调用工具。
        if (joinedUser.Contains("【临时旁问模式】", StringComparison.Ordinal) || instructions.Contains("临时旁问助手", StringComparison.Ordinal))
        {
            return FakeChatTurn.Text("旁问简答：这段摘录强调先把握核心定义，再代入边界条件检验直觉。");
        }

        // 2. 练习提示：不泄露最终答案。
        if (joinedUser.Contains("【当前练习提示语境】", StringComparison.Ordinal))
        {
            return FakeChatTurn.Text("提示：先回到定义本身，检查输入角所在象限以及符号约定，再一步步代入验证。");
        }

        // 3. 工具模式：首轮先调用 search_sources；次轮按请求决定是否附带审批提案。
        if (_supportsTools && options?.Tools is { Count: > 0 })
        {
            if (toolResults.Count == 0)
            {
                return FakeChatTurn.ToolCall(
                    "tutor-call-search-1",
                    "search_sources",
                    new Dictionary<string, object?> { ["query"] = "核心概念" });
            }

            if (toolResults.Count == 1 && joinedUser.Contains("记住", StringComparison.Ordinal))
            {
                return FakeChatTurn.ToolCall(
                    "tutor-call-mem-1",
                    "propose_memory",
                    new Dictionary<string, object?>
                    {
                        ["payload_json"] = """{"layer":"preference","content":"讲解数学概念时优先用几何直觉配合符号推导。","summary":"记录讲解偏好"}"""
                    });
            }

            if (toolResults.Count == 1 && joinedUser.Contains("出一道题", StringComparison.Ordinal))
            {
                return FakeChatTurn.ToolCall(
                    "tutor-call-ex-1",
                    "propose_exercise",
                    new Dictionary<string, object?>
                    {
                        ["payload_json"] = """{"topic_id":"t01","title":"新增单选巩固题","summary":"检验基础概念理解","exercise":{"id":"e_tutor_01","type":"single_choice","topic_id":"t01","difficulty":2,"prompt":"单位圆的半径是多少？","options":["0","1","2","π"],"answer":1,"hints":["回忆单位圆定义。"],"solution":"单位圆定义半径恒为 1。"}}"""
                    });
            }

            var firstCit = ExtractFirstCitationId(string.Join("\n", toolResults.Select(r => r.Result?.ToString() ?? string.Empty)));
            var citeTag = firstCit is null ? string.Empty : $" [{firstCit}]";
            return FakeChatTurn.Text($"根据本课资料，建议先定位核心定义并对照例题核对条件{citeTag}。");
        }

        // 4. 无工具回退：使用预检索证据中的真实引用编号作答。
        var fallbackCit = ExtractFirstCitationId(joinedUser);
        var fallbackTag = fallbackCit is null ? string.Empty : $" [{fallbackCit}]";
        return FakeChatTurn.Text($"已基于预检索资料整理回答：请结合定义、前提与反例逐步检查{fallbackTag}。");
    }

    private static string? ExtractFirstCitationId(string text)
    {
        var match = CitIdRegex().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex("\"citation_id\"\\s*:\\s*\"([a-zA-Z0-9_-]+)\"")]
    private static partial Regex CitIdRegex();
}
