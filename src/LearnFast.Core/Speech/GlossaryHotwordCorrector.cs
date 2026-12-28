using LearnFast.Contracts.Course;

namespace LearnFast.Core.Speech;

/// <summary>术语表纠偏结果，保留原文以便用户一键撤销。</summary>
public sealed record HotwordCorrectionResult(
    string OriginalText,
    string CorrectedText,
    IReadOnlyList<(string From, string To)> AppliedReplacements)
{
    public bool WasModified => !string.Equals(OriginalText, CorrectedText, StringComparison.Ordinal);
}

/// <summary>
/// 纯逻辑课程术语表热词生成与确定性纠偏器（无网络基线路径，结果可撤销）。
/// </summary>
public static partial class GlossaryHotwordCorrector
{
    /// <summary>从课程术语表提取传给本地 <c>sherpa-onnx</c> 的热词清单。</summary>
    public static IReadOnlyList<string> BuildHotwordList(IReadOnlyList<GlossaryEntryPayload>? glossary)
    {
        if (glossary is null || glossary.Count == 0)
        {
            return [];
        }

        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in glossary)
        {
            if (!string.IsNullOrWhiteSpace(entry.Term))
            {
                set.Add(entry.Term.Trim());
            }

            if (entry.Aliases is not null)
            {
                foreach (var alias in entry.Aliases)
                {
                    if (!string.IsNullOrWhiteSpace(alias))
                    {
                        set.Add(alias.Trim());
                    }
                }
            }
        }

        return set.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// 按术语表别名映射执行确定性单遍替换（仅替换别名，不改写句式）。
    /// </summary>
    /// <remarks>
    /// 采用按长度降序的全局单遍扫描：已命中标准词本身的位置会被原样跳过（防止「正弦」将「正弦函数」重复拼成「正弦函数函数」），
    /// 纯 ASCII 别名强制匹配词边界（防止 "ai" 误改 "train"），并彻底消除跨词条级联二次替换。
    /// </remarks>
    public static HotwordCorrectionResult ApplyGlossaryAliases(string rawText, IReadOnlyList<GlossaryEntryPayload>? glossary)
    {
        if (string.IsNullOrEmpty(rawText) || glossary is null || glossary.Count == 0)
        {
            return new HotwordCorrectionResult(rawText ?? string.Empty, rawText ?? string.Empty, []);
        }

        // 汇总全部（匹配串 -> 标准词，是否为标准词本身）；使用精确 Ordinal 去重，确保 "AI" 规范词不会吞掉小写别名 "ai"。
        var rules = new List<(string Match, string Canonical, bool IsCanonical, bool IsAsciiWord)>();
        var seenMatches = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in glossary)
        {
            if (string.IsNullOrWhiteSpace(entry.Term))
            {
                continue;
            }

            var canonical = entry.Term.Trim();
            if (seenMatches.Add(canonical))
            {
                rules.Add((canonical, canonical, true, IsPureAsciiWord(canonical)));
            }

            if (entry.Aliases is null)
            {
                continue;
            }

            foreach (var alias in entry.Aliases)
            {
                if (string.IsNullOrWhiteSpace(alias))
                {
                    continue;
                }

                var trimmedAlias = alias.Trim();
                if (string.Equals(trimmedAlias, canonical, StringComparison.Ordinal))
                {
                    continue;
                }

                if (seenMatches.Add(trimmedAlias))
                {
                    rules.Add((trimmedAlias, canonical, false, IsPureAsciiWord(trimmedAlias)));
                }
            }
        }

        if (rules.All(r => r.IsCanonical))
        {
            return new HotwordCorrectionResult(rawText, rawText, []);
        }

        rules.Sort((a, b) =>
        {
            var lenCmp = b.Match.Length.CompareTo(a.Match.Length);
            if (lenCmp != 0) return lenCmp;
            // 同长度优先精确匹配规范词，避免把已正确大小写的规范词记为替换。
            return b.IsCanonical.CompareTo(a.IsCanonical);
        });

        var sb = new System.Text.StringBuilder(rawText.Length);
        var applied = new List<(string From, string To)>();
        var pos = 0;

        while (pos < rawText.Length)
        {
            var matched = false;
            foreach (var rule in rules)
            {
                if (pos + rule.Match.Length > rawText.Length)
                {
                    continue;
                }

                // 规范词自身按精确 Ordinal 跳过（如已是大写 "AI"），别名按 OrdinalIgnoreCase 匹配并替换为规范词。
                var comparison = rule.IsCanonical ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
                if (!rawText.AsSpan(pos, rule.Match.Length).Equals(rule.Match.AsSpan(), comparison))
                {
                    continue;
                }

                if (rule.IsAsciiWord && !HasAsciiWordBoundaries(rawText, pos, rule.Match.Length))
                {
                    continue;
                }

                if (rule.IsCanonical)
                {
                    sb.Append(rawText.AsSpan(pos, rule.Match.Length));
                }
                else
                {
                    sb.Append(rule.Canonical);
                    applied.Add((rule.Match, rule.Canonical));
                }

                pos += rule.Match.Length;
                matched = true;
                break;
            }

            if (!matched)
            {
                sb.Append(rawText[pos]);
                pos++;
            }
        }

        return new HotwordCorrectionResult(rawText, applied.Count > 0 ? sb.ToString() : rawText, applied);
    }

    private static bool IsPureAsciiWord(string s)
    {
        if (s.Length == 0) return false;
        foreach (var ch in s)
        {
            if (!(char.IsAsciiLetterOrDigit(ch) || ch == '_'))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasAsciiWordBoundaries(string text, int start, int length)
    {
        var leftOk = start == 0 || !(char.IsAsciiLetterOrDigit(text[start - 1]) || text[start - 1] == '_');
        var end = start + length;
        var rightOk = end >= text.Length || !(char.IsAsciiLetterOrDigit(text[end]) || text[end] == '_');
        return leftOk && rightOk;
    }
}
