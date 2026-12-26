using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Harness;

/// <summary>
/// 按保守 Token 估算裁剪代理对话历史：超过窗口 75% 时先裁剪旧工具结果与长参数，仍超限则按原子回合组移除最旧非系统轮次。
/// </summary>
/// <remarks>
/// 中文字符通常占用更高 Token 密度，因此采用字符数 ÷ 2.5 的保守估算。
/// 永不删除 <see cref="ChatRole.System"/> 消息，且始终保持 <c>Assistant(FunctionCall)</c> 与后续所有 <c>Tool(FunctionResult)</c>
/// 成组保留或成组丢弃，防止多协议（OpenAI / Anthropic / Google）因孤立工具结果返回 HTTP 400。
/// </remarks>
public static class ContextTrimmer
{
    public const double DefaultTrimThresholdRatio = 0.75;
    public const double AggressiveTrimThresholdRatio = 0.50;
    private const double CharsPerTokenConservative = 2.5;
    private const int MinResultCharsAfterTrim = 120;
    private const int MaxCallArgCharsAfterTrim = 240;
    private const int KeepTrailingMessages = 2;
    private const string TrimmedPlaceholder = "[已按上下文预算裁剪]";

    public static int EstimateTokens(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var totalChars = 0;
        foreach (var message in messages)
        {
            totalChars += EstimateMessageChars(message);
        }

        return CharsToTokens(totalChars);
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
        var totalChars = 0;
        foreach (var msg in working)
        {
            totalChars += EstimateMessageChars(msg);
        }

        if (CharsToTokens(totalChars) <= budget)
        {
            return (working, false);
        }

        var trimmed = false;
        var protectedStart = ComputeSafeProtectedStart(working);

        // 第一阶段：从最旧的非系统消息开始裁剪长工具结果与过长工具调用参数，尽量保留对话骨架与最近上下文。
        for (var i = 0; i < protectedStart && CharsToTokens(totalChars) > budget; i++)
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
                else if (msg.Contents[c] is FunctionCallContent fnCall && fnCall.Arguments is { Count: > 0 })
                {
                    Dictionary<string, object?>? trimmedArgs = null;
                    foreach (var pair in fnCall.Arguments)
                    {
                        var valStr = pair.Value?.ToString();
                        if (valStr is { Length: > MaxCallArgCharsAfterTrim })
                        {
                            trimmedArgs ??= new Dictionary<string, object?>(fnCall.Arguments, StringComparer.Ordinal);
                            trimmedArgs[pair.Key] = $"{valStr[..MaxCallArgCharsAfterTrim]} {TrimmedPlaceholder}";
                        }
                    }

                    if (trimmedArgs is not null)
                    {
                        updated ??= msg.Contents.ToList();
                        updated[c] = new FunctionCallContent(fnCall.CallId, fnCall.Name, trimmedArgs);
                        trimmed = true;
                    }
                }
            }

            if (updated is not null)
            {
                var beforeChars = EstimateMessageChars(msg);
                var replacement = new ChatMessage(msg.Role, updated) { AuthorName = msg.AuthorName };
                working[i] = replacement;
                totalChars += EstimateMessageChars(replacement) - beforeChars;
            }
        }

        // 第二阶段：仍超预算时，按完整原子回合组（Assistant(FunctionCall) + 后续匹配 Tool(FunctionResult)）成组移除。
        var removeIndex = 0;
        while (CharsToTokens(totalChars) > budget)
        {
            var safeProtected = ComputeSafeProtectedStart(working);
            while (removeIndex < safeProtected && working[removeIndex].Role == ChatRole.System)
            {
                removeIndex++;
            }

            if (removeIndex >= safeProtected)
            {
                break;
            }

            var groupEnd = ComputeAtomicGroupEnd(working, removeIndex, safeProtected);
            var groupCount = groupEnd - removeIndex;
            if (groupCount <= 0 || removeIndex + groupCount > safeProtected)
            {
                break;
            }

            for (var k = removeIndex; k < groupEnd; k++)
            {
                totalChars -= EstimateMessageChars(working[k]);
            }

            working.RemoveRange(removeIndex, groupCount);
            trimmed = true;
        }

        return (working, trimmed);
    }

    /// <summary>确保受保护尾部起点不会落在 <c>Tool</c> 消息上，以免切断其对应的前序 <c>Assistant(FunctionCall)</c>。</summary>
    private static int ComputeSafeProtectedStart(List<ChatMessage> working)
    {
        var start = Math.Max(0, working.Count - KeepTrailingMessages);
        while (start > 0 && IsToolResultMessage(working[start]))
        {
            start--;
            if (start > 0 && HasFunctionCall(working[start]))
            {
                break;
            }
        }

        return start;
    }

    /// <summary>若当前消息发起工具调用，则将紧随其后的连续工具结果消息纳入同一原子组一并移除。</summary>
    private static int ComputeAtomicGroupEnd(List<ChatMessage> working, int startIndex, int limitExclusive)
    {
        var end = startIndex + 1;
        if (HasFunctionCall(working[startIndex]))
        {
            while (end < limitExclusive && IsToolResultMessage(working[end]))
            {
                end++;
            }
        }

        return end;
    }

    private static bool HasFunctionCall(ChatMessage message)
    {
        foreach (var content in message.Contents)
        {
            if (content is FunctionCallContent)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsToolResultMessage(ChatMessage message)
    {
        if (message.Role == ChatRole.Tool)
        {
            return true;
        }

        foreach (var content in message.Contents)
        {
            if (content is FunctionResultContent)
            {
                return true;
            }
        }

        return false;
    }

    private static int CharsToTokens(int totalChars) =>
        (int)Math.Ceiling(Math.Max(0, totalChars) / CharsPerTokenConservative);

    private static int EstimateMessageChars(ChatMessage message)
    {
        var total = 0;
        foreach (var content in message.Contents)
        {
            total += content switch
            {
                TextContent text => text.Text?.Length ?? 0,
                FunctionResultContent result => result.Result?.ToString()?.Length ?? 0,
                FunctionCallContent call => (call.Name?.Length ?? 0) + EstimateDictionaryLength(call.Arguments),
                _ => 32
            };
        }

        return total;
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
