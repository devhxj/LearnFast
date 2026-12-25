using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Harness;

/// <summary>
/// 按保守 Token 估算裁剪代理对话历史：超过窗口 75% 时先裁剪旧工具结果与长参数，仍超限则移除最旧非系统轮次。
/// </summary>
/// <remarks>
/// 中文字符通常占用更高 Token 密度，因此采用字符数 ÷ 2.5 的保守估算。
/// 永不删除 <see cref="ChatRole.System"/> 消息和末尾保留轮次，避免破坏约束与当前工具调用配对。
/// </remarks>
public static class ContextTrimmer
{
    public const double DefaultTrimThresholdRatio = 0.75;
    public const double AggressiveTrimThresholdRatio = 0.50;
    private const double CharsPerTokenConservative = 2.5;
    private const int MinResultCharsAfterTrim = 120;
    private const int KeepTrailingMessages = 2;
    private const string TrimmedPlaceholder = "[已按上下文预算裁剪]";

    public static int EstimateTokens(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var totalChars = 0;
        foreach (var message in messages)
        {
            foreach (var content in message.Contents)
            {
                totalChars += content switch
                {
                    TextContent text => text.Text?.Length ?? 0,
                    FunctionResultContent result => result.Result?.ToString()?.Length ?? 0,
                    FunctionCallContent call => (call.Name?.Length ?? 0) + EstimateDictionaryLength(call.Arguments),
                    _ => 32
                };
            }
        }

        return (int)Math.Ceiling(totalChars / CharsPerTokenConservative);
    }

    public static (IList<ChatMessage> Messages, bool WasTrimmed) TrimIfNeeded(
        IReadOnlyList<ChatMessage> messages,
        int contextWindowTokens,
        double thresholdRatio = DefaultTrimThresholdRatio)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (contextWindowTokens <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(contextWindowTokens), "上下文窗口上限必须大于 0。");
        }

        var budget = Math.Max(1, (int)(contextWindowTokens * thresholdRatio));
        var working = messages.ToList();
        if (EstimateTokens(working) <= budget)
        {
            return (working, false);
        }

        var trimmed = false;
        var protectedStart = Math.Max(0, working.Count - KeepTrailingMessages);

        // 第一阶段：从最旧的非系统消息开始裁剪长工具结果，尽量保留对话骨架与最近上下文。
        for (var i = 0; i < protectedStart && EstimateTokens(working) > budget; i++)
        {
            var msg = working[i];
            if (msg.Role == ChatRole.System)
            {
                continue;
            }

            List<AIContent>? updated = null;
            for (var c = 0; c < msg.Contents.Count; c++)
            {
                if (msg.Contents[c] is FunctionResultContent fnResult)
                {
                    var text = fnResult.Result?.ToString();
                    if (text is { Length: > MinResultCharsAfterTrim })
                    {
                        updated ??= msg.Contents.ToList();
                        var preview = text[..MinResultCharsAfterTrim];
                        updated[c] = new FunctionResultContent(fnResult.CallId, $"{preview} {TrimmedPlaceholder}");
                        trimmed = true;
                    }
                }
            }

            if (updated is not null)
            {
                working[i] = new ChatMessage(msg.Role, updated) { AuthorName = msg.AuthorName };
            }
        }

        // 第二阶段：仍超预算时，整条丢弃最旧的非系统消息，直到低于预算或仅剩受保护尾部。
        var removeIndex = 0;
        while (EstimateTokens(working) > budget && working.Count > KeepTrailingMessages)
        {
            while (removeIndex < working.Count - KeepTrailingMessages && working[removeIndex].Role == ChatRole.System)
            {
                removeIndex++;
            }

            if (removeIndex >= working.Count - KeepTrailingMessages)
            {
                break;
            }

            working.RemoveAt(removeIndex);
            trimmed = true;
        }

        return (working, trimmed);
    }

    private static int EstimateDictionaryLength(IDictionary<string, object?>? args)
    {
        if (args is null || args.Count == 0)
        {
            return 0;
        }

        var total = 0;
        foreach (var pair in args)
        {
            total += pair.Key.Length + (pair.Value?.ToString()?.Length ?? 0) + 4;
        }

        return total;
    }
}
