using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Harness;

/// <summary>
/// 在模型客户端外围执行三项宿主护栏：上下文 75% 裁剪（超长再裁重试一次）、
/// 被长度上限截断的工具调用拦截，以及输入/输出/缓存前缀 Token 用量统计。
/// </summary>
public sealed class GuardedChatClient : DelegatingChatClient
{
    private readonly int _contextWindowTokens;
    private int _contextTrimCount;
    private int _truncatedToolCallsRejected;
    private int _lengthLimitedReplies;
    private long _inputTokens;
    private long _outputTokens;
    private long _cachedInputTokens;

    public GuardedChatClient(IChatClient innerClient, int contextWindowTokens)
        : base(innerClient)
    {
        if (contextWindowTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(contextWindowTokens), "上下文窗口上限必须大于 0。");
        }

        _contextWindowTokens = contextWindowTokens;
    }

    public int ContextTrimCount => Volatile.Read(ref _contextTrimCount);
    public int TruncatedToolCallsRejected => Volatile.Read(ref _truncatedToolCallsRejected);
    /// <summary>流式工具代理可能已执行提案工具才收到被截断的最终正文。宿主不能据此签发审批。</summary>
    public int LengthLimitedReplies => Volatile.Read(ref _lengthLimitedReplies);
    public int InputTokens => (int)Math.Min(int.MaxValue, Volatile.Read(ref _inputTokens));
    public int OutputTokens => (int)Math.Min(int.MaxValue, Volatile.Read(ref _outputTokens));
    public int CachedInputTokens => (int)Math.Min(int.MaxValue, Volatile.Read(ref _cachedInputTokens));

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var original = messages.ToList();
        var (trimmedMessages, wasTrimmed) = ContextTrimmer.TrimIfNeeded(original, _contextWindowTokens);
        if (wasTrimmed)
        {
            Interlocked.Increment(ref _contextTrimCount);
        }

        ChatResponse response;
        try
        {
            response = await base.GetResponseAsync(trimmedMessages, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (IsContextOverflow(ex))
        {
            // 供应商报上下文超长时按 50% 预算激进裁剪并仅重试一次。
            var (aggressive, didTrim) = ContextTrimmer.TrimIfNeeded(
                original,
                _contextWindowTokens,
                ContextTrimmer.AggressiveTrimThresholdRatio);
            if (!didTrim)
            {
                throw;
            }

            Interlocked.Increment(ref _contextTrimCount);
            response = await base.GetResponseAsync(aggressive, options, cancellationToken).ConfigureAwait(false);
        }

        RecordUsage(response.Usage);
        return SanitizeTruncatedToolCalls(response);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var original = messages.ToList();
        var (trimmedMessages, wasTrimmed) = ContextTrimmer.TrimIfNeeded(original, _contextWindowTokens);
        if (wasTrimmed)
        {
            Interlocked.Increment(ref _contextTrimCount);
        }

        // 实时透传纯文本/用量增量片段，仅暂存携带 FunctionCallContent 的片段至流尾确认未因长度上限被截断，避免“假流式”全流缓冲。
        var heldToolUpdates = new List<ChatResponseUpdate>();
        var pendingCalls = new List<FunctionCallContent>();
        var sawLengthFinish = false;
        var observedAnyUpdate = false;

        IAsyncEnumerator<ChatResponseUpdate>? enumerator = null;
        Exception? overflowException = null;

        try
        {
            enumerator = base.GetStreamingResponseAsync(trimmedMessages, options, cancellationToken)
                .GetAsyncEnumerator(cancellationToken);

            while (true)
            {
                bool moved;
                try
                {
                    moved = await enumerator.MoveNextAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (IsContextOverflow(ex) && !observedAnyUpdate && overflowException is null)
                {
                    overflowException = ex;
                    break;
                }

                if (!moved)
                {
                    break;
                }

                observedAnyUpdate = true;
                var immediate = ProcessStreamingUpdate(enumerator.Current, heldToolUpdates, pendingCalls, ref sawLengthFinish);
                if (immediate is not null)
                {
                    yield return immediate;
                }
            }
        }
        finally
        {
            if (enumerator is not null)
            {
                await enumerator.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (overflowException is not null)
        {
            var (aggressive, didTrim) = ContextTrimmer.TrimIfNeeded(
                original,
                _contextWindowTokens,
                ContextTrimmer.AggressiveTrimThresholdRatio);
            if (!didTrim)
            {
                ExceptionDispatchInfo.Capture(overflowException).Throw();
            }

            Interlocked.Increment(ref _contextTrimCount);
            await foreach (var update in base.GetStreamingResponseAsync(aggressive, options, cancellationToken).ConfigureAwait(false))
            {
                var immediate = ProcessStreamingUpdate(update, heldToolUpdates, pendingCalls, ref sawLengthFinish);
                if (immediate is not null)
                {
                    yield return immediate;
                }
            }
        }

        if (sawLengthFinish) Interlocked.Increment(ref _lengthLimitedReplies);
        if (sawLengthFinish && pendingCalls.Count > 0)
        {
            // 被长度上限截断的工具调用绝不能下发给 Harness 执行；全部拦截并告知模型分批重发。
            Interlocked.Add(ref _truncatedToolCallsRejected, pendingCalls.Count);
            foreach (var update in heldToolUpdates)
            {
                var filtered = update.Contents.Where(c => c is not FunctionCallContent).ToList();
                if (filtered.Count > 0 || update.FinishReason is not null)
                {
                    yield return CloneUpdate(update, filtered);
                }
            }

            yield return new ChatResponseUpdate(
                ChatRole.Assistant,
                "【宿主拦截】上一次工具调用因输出长度上限被截断，宿主未执行该调用，请缩短参数或分批重新提交。");
            yield break;
        }

        foreach (var update in heldToolUpdates)
        {
            yield return update;
        }
    }

    private ChatResponseUpdate? ProcessStreamingUpdate(
        ChatResponseUpdate update,
        List<ChatResponseUpdate> heldToolUpdates,
        List<FunctionCallContent> pendingCalls,
        ref bool sawLengthFinish)
    {
        if (update.FinishReason == ChatFinishReason.Length)
        {
            sawLengthFinish = true;
        }

        var hasFunctionCall = false;
        foreach (var content in update.Contents)
        {
            if (content is UsageContent usage)
            {
                RecordUsage(usage.Details);
            }
            else if (content is FunctionCallContent call)
            {
                pendingCalls.Add(call);
                hasFunctionCall = true;
            }
        }

        if (hasFunctionCall || heldToolUpdates.Count > 0)
        {
            heldToolUpdates.Add(update);
            return null;
        }

        return update;
    }

    private ChatResponse SanitizeTruncatedToolCalls(ChatResponse response)
    {
        if (response.FinishReason != ChatFinishReason.Length)
        {
            return response;
        }

        var rejected = 0;
        foreach (var message in response.Messages)
        {
            for (var i = message.Contents.Count - 1; i >= 0; i--)
            {
                if (message.Contents[i] is FunctionCallContent)
                {
                    message.Contents.RemoveAt(i);
                    rejected++;
                }
            }
        }

        if (rejected > 0)
        {
            Interlocked.Add(ref _truncatedToolCallsRejected, rejected);
            response.Messages.Add(new ChatMessage(
                ChatRole.Assistant,
                "【宿主拦截】工具调用因输出长度上限被截断，宿主未执行该调用，请分批重新提交。"));
        }

        return response;
    }

    private void RecordUsage(UsageDetails? usage)
    {
        if (usage is null)
        {
            return;
        }

        if (usage.InputTokenCount is > 0)
        {
            Interlocked.Add(ref _inputTokens, usage.InputTokenCount.Value);
        }

        if (usage.OutputTokenCount is > 0)
        {
            Interlocked.Add(ref _outputTokens, usage.OutputTokenCount.Value);
        }

        if (usage.CachedInputTokenCount is > 0)
        {
            Interlocked.Add(ref _cachedInputTokens, usage.CachedInputTokenCount.Value);
        }
    }

    private static ChatResponseUpdate CloneUpdate(ChatResponseUpdate source, List<AIContent> contents) =>
        new(source.Role, contents)
        {
            AuthorName = source.AuthorName,
            FinishReason = source.FinishReason,
            ModelId = source.ModelId,
            ResponseId = source.ResponseId,
            MessageId = source.MessageId
        };

    private static bool IsContextOverflow(Exception ex)
    {
        // 429 的错误正文可能同时描述上下文额度，只允许上层执行限流退避。
        if (ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests }) return false;
        var msg = ex.Message;
        return msg.Contains("context length", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("context_length_exceeded", StringComparison.OrdinalIgnoreCase)
            || msg.Contains("maximum context", StringComparison.OrdinalIgnoreCase);
    }
}
