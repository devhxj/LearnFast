using System.Collections.Frozen;
using System.Globalization;
using System.Runtime.InteropServices;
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

    private static readonly FrozenSet<string>.AlternateLookup<ReadOnlySpan<char>> StopWordsSpanLookup =
        StopWords.GetAlternateLookup<ReadOnlySpan<char>>();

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
        Span<char> lowerStack = stackalloc char[64];

        void FlushCjk()
        {
            var count = cjkBuffer.Count;
            if (count == 0)
            {
                return;
            }

            for (var i = 0; i < count; i++)
            {
                tokens.Add(char.ToString(cjkBuffer[i]));
            }

            if (includeChineseBigrams && count >= 2)
            {
                Span<char> bigram = stackalloc char[2];
                for (var i = 0; i < count - 1; i++)
                {
                    bigram[0] = cjkBuffer[i];
                    bigram[1] = cjkBuffer[i + 1];
                    tokens.Add(new string(bigram));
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

            if (raw.Length <= lowerStack.Length)
            {
                var written = raw.ToLowerInvariant(lowerStack);
                var lowerSpan = lowerStack[..written];
                if (lowerSpan.Length > 1 && lowerSpan[0] == '\\')
                {
                    // 保留完整 LaTeX 指令（如 \theta、\sin）作为整体词元。
                    tokens.Add(new string(lowerSpan));
                    continue;
                }

                if (!StopWordsSpanLookup.Contains(lowerSpan))
                {
                    tokens.Add(new string(lowerSpan));
                }
            }
            else
            {
                var lower = raw.ToString().ToLowerInvariant();
                if (lower.StartsWith('\\') && lower.Length > 1)
                {
                    tokens.Add(lower);
                    continue;
                }

                if (!StopWords.Contains(lower))
                {
                    tokens.Add(lower);
                }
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
                ref var existing = ref CollectionsMarshal.GetValueRefOrAddDefault(scores, id, out _);
                existing += add;
            }
        }

        if (scores.Count == 0 || topN <= 0)
        {
            return [];
        }

        var items = new List<(string Id, double Score)>(scores.Count);
        foreach (var pair in scores)
        {
            items.Add((pair.Key, pair.Value));
        }

        items.Sort(static (a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Id, b.Id);
        });

        if (items.Count > topN)
        {
            items.RemoveRange(topN, items.Count - topN);
        }

        return items;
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
