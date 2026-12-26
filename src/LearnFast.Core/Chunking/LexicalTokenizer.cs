using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace LearnFast.Core.Chunking;

/// <summary>
/// 纯托管词法分词器与 RRF（倒数排名融合）工具，兼顾中文、英文、希腊字母与数字/公式词元。
/// </summary>
/// <remarks>
/// 遵循检索约定：大小写与变音符归一化；数字/公式整体成词；希腊字母按名称保留；
/// 中文按单字切分，无空格连续中文查询额外生成相邻双字（bigram）兜底以提升短语召回。
/// </remarks>
public static partial class LexicalTokenizer
{
    private static readonly FrozenDictionary<char, string> GreekNames = new Dictionary<char, string>
    {
        ['α'] = "alpha", ['β'] = "beta", ['γ'] = "gamma", ['δ'] = "delta",
        ['ε'] = "epsilon", ['ζ'] = "zeta", ['η'] = "eta", ['θ'] = "theta",
        ['κ'] = "kappa", ['λ'] = "lambda", ['μ'] = "mu", ['ν'] = "nu",
        ['ξ'] = "xi", ['π'] = "pi", ['ρ'] = "rho", ['σ'] = "sigma",
        ['τ'] = "tau", ['φ'] = "phi", ['χ'] = "chi", ['ψ'] = "psi",
        ['ω'] = "omega",
        ['Γ'] = "gamma", ['Δ'] = "delta", ['Θ'] = "theta", ['Λ'] = "lambda",
        ['Π'] = "pi", ['Σ'] = "sigma", ['Φ'] = "phi", ['Ψ'] = "psi", ['Ω'] = "omega"
    }.ToFrozenDictionary();

    private static readonly FrozenSet<string> StopWords = new HashSet<string>(StringComparer.Ordinal)
    {
        "the", "and", "for", "that", "this", "with", "from", "are", "was", "were", "is", "of", "in", "to", "a", "an"
    }.ToFrozenSet(StringComparer.Ordinal);

    public static IReadOnlyList<string> Tokenize(string text, bool includeChineseBigrams = true)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        var normalized = NormalizeText(text);
        var normalizedSpan = normalized.AsSpan();
        var tokens = new List<string>(Math.Max(8, normalized.Length / 3));
        var cjkBuffer = new List<char>(16);

        void FlushCjk()
        {
            if (cjkBuffer.Count == 0)
            {
                return;
            }

            foreach (var ch in cjkBuffer)
            {
                tokens.Add(ch.ToString());
            }

            if (includeChineseBigrams && cjkBuffer.Count >= 2)
            {
                for (var i = 0; i < cjkBuffer.Count - 1; i++)
                {
                    tokens.Add(string.Concat(cjkBuffer[i], cjkBuffer[i + 1]));
                }
            }

            cjkBuffer.Clear();
        }

        foreach (var match in TokenChunkRegex().EnumerateMatches(normalizedSpan))
        {
            var raw = normalizedSpan.Slice(match.Index, match.Length);
            if (raw.Length == 1 && IsCjk(raw[0]))
            {
                cjkBuffer.Add(raw[0]);
                continue;
            }

            FlushCjk();

            if (raw.Length == 1 && GreekNames.TryGetValue(raw[0], out var greek))
            {
                tokens.Add(greek);
                continue;
            }

            var lower = raw.ToString().ToLowerInvariant();
            if (lower.StartsWith('\\') && lower.Length > 1)
            {
                // 保留完整 LaTeX 指令（如 \theta、\sin）作为整体词元。
                tokens.Add(lower);
                continue;
            }

            if (!StopWords.Contains(lower))
            {
                tokens.Add(lower);
            }
        }

        FlushCjk();
        return tokens;
    }

    /// <summary>倒数排名融合（Reciprocal Rank Fusion），合并词法与向量排名列表。</summary>
    public static IReadOnlyList<(string Id, double Score)> ReciprocalRankFusion(
        IEnumerable<IReadOnlyList<string>> rankedLists,
        int k = 60,
        int topN = 30)
    {
        var scores = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var list in rankedLists)
        {
            for (var i = 0; i < list.Count; i++)
            {
                var id = list[i];
                var add = 1.0 / (k + i + 1);
                scores[id] = scores.TryGetValue(id, out var existing) ? existing + add : add;
            }
        }

        return scores
            .OrderByDescending(pair => pair.Value)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Take(topN)
            .Select(pair => (pair.Key, pair.Value))
            .ToList();
    }

    private static string NormalizeText(string text)
    {
        // 纯 ASCII 文本不含变音符，走零分配快路径直接返回。
        var isAscii = true;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] > 0x7F)
            {
                isAscii = false;
                break;
            }
        }

        if (isAscii)
        {
            return text;
        }

        var formD = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(formD.Length);
        foreach (var ch in formD)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(ch);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static bool IsCjk(char ch) =>
        ch is >= '\u4E00' and <= '\u9FFF'
           or >= '\u3400' and <= '\u4DBF';

    [GeneratedRegex(@"\\[A-Za-z]+|\d+(?:\.\d+)?|[A-Za-z0-9_]+|[\u4E00-\u9FFF\u3400-\u4DBF]|[αβγδεζηθκλμνξπρστφχψωΓΔΘΛΠΣΦΨΩ]", RegexOptions.CultureInvariant)]
    private static partial Regex TokenChunkRegex();
}
