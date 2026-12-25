using LearnFast.Contracts.Course;

namespace LearnFast.Core.Speech;

/// <summary>术语表纠偏结果，保留原文以便用户一键撤销。</summary>
public sealed record HotwordCorrectionResult(
    string OriginalText,
    string CorrectedText,
    IReadOnlyList<(string From, string To)> AppliedReplacements)
{
    public bool WasModified => AppliedReplacements.Count > 0;
}

/// <summary>
/// 纯逻辑课程术语表热词生成与确定性纠偏器（无网络基线路径，结果可撤销）。
/// </summary>
public static class GlossaryHotwordCorrector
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

    /// <summary>按术语表别名映射执行确定性替换（仅替换别名，不改写句式）。</summary>
    public static HotwordCorrectionResult ApplyGlossaryAliases(string rawText, IReadOnlyList<GlossaryEntryPayload>? glossary)
    {
        if (string.IsNullOrEmpty(rawText) || glossary is null || glossary.Count == 0)
        {
            return new HotwordCorrectionResult(rawText ?? string.Empty, rawText ?? string.Empty, []);
        }

        var current = rawText;
        var applied = new List<(string From, string To)>();

        foreach (var entry in glossary)
        {
            if (string.IsNullOrWhiteSpace(entry.Term) || entry.Aliases is null)
            {
                continue;
            }

            var canonical = entry.Term.Trim();
            foreach (var alias in entry.Aliases.Where(a => !string.IsNullOrWhiteSpace(a)).OrderByDescending(a => a.Length))
            {
                var trimmedAlias = alias.Trim();
                if (string.Equals(trimmedAlias, canonical, StringComparison.Ordinal))
                {
                    continue;
                }

                if (current.Contains(trimmedAlias, StringComparison.OrdinalIgnoreCase))
                {
                    current = current.Replace(trimmedAlias, canonical, StringComparison.OrdinalIgnoreCase);
                    applied.Add((trimmedAlias, canonical));
                }
            }
        }

        return new HotwordCorrectionResult(rawText, current, applied);
    }
}
