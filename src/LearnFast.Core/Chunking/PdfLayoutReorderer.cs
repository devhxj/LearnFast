using System.Text;
using System.Text.RegularExpressions;
using LearnFast.Contracts.Ingest;

namespace LearnFast.Core.Chunking;

/// <summary>PDF 原始字符包围盒（归一化坐标，原点左上角，范围 <c>[0, 1]</c>）。</summary>
public readonly record struct RawPdfCharBox(char Character, double X0, double Y0, double X1, double Y1);

/// <summary>PDF 原始文字行（归一化左上角坐标）。</summary>
public sealed record RawPdfLine(string Text, double X0, double Y0, double X1, double Y1);

/// <summary>PDF 单页原始几何文本。</summary>
public sealed record RawPdfPageText(int PageNumber, IReadOnlyList<RawPdfLine> Lines);

/// <summary>
/// PDF 坐标阅读顺序重排器（纯逻辑）：字符聚行、双栏判定、跨页重复页眉页脚过滤。
/// </summary>
/// <remarks>
/// 坐标统一使用归一化左上角系（<c>x,y ∈ [0,1]</c>）。
/// 双栏检测保守处理：仅当左右半页各自至少 2 行且跨中缝长行较少时切分为「上通栏 → 左栏 → 右栏 → 下通栏」。
/// </remarks>
public static partial class PdfLayoutReorderer
{
    private const double HeaderBandBottom = 0.10;
    private const double FooterBandTop = 0.90;
    private const double ColumnSplitLeftMax = 0.52;
    private const double ColumnSplitRightMin = 0.48;

    /// <summary>将 PDFium 逐字符框按基线接近度与水平间距聚合为文字行。</summary>
    public static IReadOnlyList<RawPdfLine> GroupCharsIntoLines(IReadOnlyList<RawPdfCharBox> chars)
    {
        if (chars.Count == 0)
        {
            return [];
        }

        // 先按垂直中心排序，再聚入相邻行桶。
        var sorted = chars
            .Where(c => c.Character != '\0' && c.Character != '\r' && c.Character != '\n')
            .OrderBy(c => 0.5 * (c.Y0 + c.Y1))
            .ThenBy(c => c.X0)
            .ToList();

        var lineBuckets = new List<List<RawPdfCharBox>>();
        foreach (var ch in sorted)
        {
            var midY = 0.5 * (ch.Y0 + ch.Y1);
            var h = Math.Max(0.004, ch.Y1 - ch.Y0);
            List<RawPdfCharBox>? target = null;

            // sorted 已按垂直中心升序排列，自末尾向前扫描并在垂直距离超过行高阈值时立即终止。
            for (var bIdx = lineBuckets.Count - 1; bIdx >= 0; bIdx--)
            {
                var bucket = lineBuckets[bIdx];
                var refChar = bucket[^1];
                var refMidY = 0.5 * (refChar.Y0 + refChar.Y1);
                var refH = Math.Max(0.004, refChar.Y1 - refChar.Y0);
                var deltaY = midY - refMidY;
                if (Math.Abs(deltaY) <= Math.Max(h, refH) * 0.55)
                {
                    target = bucket;
                    break;
                }

                if (deltaY > Math.Max(h, refH) * 2.0)
                {
                    break;
                }
            }

            if (target is null)
            {
                lineBuckets.Add([ch]);
            }
            else
            {
                target.Add(ch);
            }
        }

        var lines = new List<RawPdfLine>();
        foreach (var bucket in lineBuckets)
        {
            var ordered = bucket.OrderBy(c => c.X0).ToList();
            // 若一行内部存在跨双栏大空白缝隙（> 6% 页宽），拆成两个独立片段以免左右栏串行。
            var segment = new List<RawPdfCharBox> { ordered[0] };
            for (var i = 1; i < ordered.Count; i++)
            {
                var prev = ordered[i - 1];
                var curr = ordered[i];
                var gap = curr.X0 - prev.X1;
                if (gap > 0.06)
                {
                    FlushSegment(segment, lines);
                    segment.Clear();
                }

                segment.Add(curr);
            }

            FlushSegment(segment, lines);
        }

        return lines;
    }

    /// <summary>对多页 PDF 执行重复页眉/页脚剥离与单/双栏阅读顺序重排。</summary>
    public static IReadOnlyList<IReadOnlyList<OcrLinePayload>> ReorderPages(IReadOnlyList<RawPdfPageText> pages)
    {
        if (pages.Count == 0)
        {
            return [];
        }

        var repeatedHeaderFooter = pages.Count >= 3
            ? DetectRepeatedHeaderFooterPatterns(pages)
            : new HashSet<string>(StringComparer.Ordinal);

        var output = new List<IReadOnlyList<OcrLinePayload>>(pages.Count);
        foreach (var page in pages)
        {
            var kept = page.Lines
                .Where(l => !IsRepeatedHeaderFooter(l, repeatedHeaderFooter))
                .ToList();

            var ordered = OrderSinglePageLines(kept);
            var payloadLines = ordered
                .Select(l => new OcrLinePayload(
                    l.Text,
                    [Clamp01(l.X0), Clamp01(l.Y0), Clamp01(Math.Max(0, l.X1 - l.X0)), Clamp01(Math.Max(0, l.Y1 - l.Y0))],
                    Confidence: 1.0))
                .ToList();
            output.Add(payloadLines);
        }

        return output;
    }

    private static IReadOnlyList<RawPdfLine> OrderSinglePageLines(List<RawPdfLine> lines)
    {
        if (lines.Count < 4)
        {
            return lines.OrderBy(l => l.Y0).ThenBy(l => l.X0).ToList();
        }

        var left = new List<RawPdfLine>();
        var right = new List<RawPdfLine>();
        var spanning = new List<RawPdfLine>();

        foreach (var line in lines)
        {
            if (line.X1 <= ColumnSplitLeftMax)
            {
                left.Add(line);
            }
            else if (line.X0 >= ColumnSplitRightMin)
            {
                right.Add(line);
            }
            else
            {
                spanning.Add(line);
            }
        }

        if (left.Count >= 2 && right.Count >= 2)
        {
            var bodyTop = Math.Min(left.Min(l => l.Y0), right.Min(l => l.Y0));
            var bodyBottom = Math.Max(left.Max(l => l.Y1), right.Max(l => l.Y1));
            var topSpan = new List<RawPdfLine>();
            var midSpan = new List<RawPdfLine>();
            var bottomSpan = new List<RawPdfLine>();

            // 单遍互斥分类，防止 bodyHeight < 0.04 时 topSpan 与 bottomSpan 同时命中导致同一行重复输出。
            foreach (var line in spanning)
            {
                if (line.Y1 <= bodyTop + 0.02)
                {
                    topSpan.Add(line);
                }
                else if (line.Y0 >= bodyBottom - 0.02)
                {
                    bottomSpan.Add(line);
                }
                else
                {
                    midSpan.Add(line);
                }
            }

            var result = new List<RawPdfLine>(lines.Count);
            result.AddRange(topSpan.OrderBy(l => l.Y0).ThenBy(l => l.X0));
            result.AddRange(left.OrderBy(l => l.Y0).ThenBy(l => l.X0));
            result.AddRange(right.OrderBy(l => l.Y0).ThenBy(l => l.X0));
            // 极少数跨栏公式或插图标题放在主体后保留，不丢失信息。
            result.AddRange(midSpan.OrderBy(l => l.Y0).ThenBy(l => l.X0));
            result.AddRange(bottomSpan.OrderBy(l => l.Y0).ThenBy(l => l.X0));
            return result;
        }

        return lines.OrderBy(l => l.Y0).ThenBy(l => l.X0).ToList();
    }

    private static HashSet<string> DetectRepeatedHeaderFooterPatterns(IReadOnlyList<RawPdfPageText> pages)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var page in pages)
        {
            var seenOnPage = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in page.Lines)
            {
                if (line.Y1 <= HeaderBandBottom || line.Y0 >= FooterBandTop)
                {
                    var key = NormalizeHeaderFooterPattern(line.Text);
                    if (key.Length > 0 && seenOnPage.Add(key))
                    {
                        counts[key] = counts.TryGetValue(key, out var c) ? c + 1 : 1;
                    }
                }
            }
        }

        var threshold = (int)Math.Ceiling(pages.Count * 0.6);
        return counts
            .Where(kv => kv.Value >= threshold)
            .Select(kv => kv.Key)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static bool IsRepeatedHeaderFooter(RawPdfLine line, HashSet<string> patterns)
    {
        if (patterns.Count == 0)
        {
            return false;
        }

        if (line.Y1 > HeaderBandBottom && line.Y0 < FooterBandTop)
        {
            return false;
        }

        return patterns.Contains(NormalizeHeaderFooterPattern(line.Text));
    }

    private static string NormalizeHeaderFooterPattern(string text)
    {
        var s = DigitsRegex().Replace(text.Trim(), "#");
        return MultiSpaceRegex().Replace(s, " ");
    }

    private static void FlushSegment(List<RawPdfCharBox> segment, List<RawPdfLine> output)
    {
        if (segment.Count == 0)
        {
            return;
        }

        // 采用行内非空白字符的中位宽度估计字间距阈值，避免 i/l/r/f 等窄字形把正常词内字距误判为空格。
        var widths = segment
            .Where(c => !char.IsWhiteSpace(c.Character) && c.X1 - c.X0 > 0)
            .Select(c => c.X1 - c.X0)
            .OrderBy(w => w)
            .ToList();
        var medianWidth = widths.Count > 0 ? widths[widths.Count / 2] : 0.008;
        var inferredSpaceGap = Math.Max(0.005, medianWidth * 0.55);

        var sb = new StringBuilder(segment.Count + 4);
        double x0 = segment[0].X0, y0 = segment[0].Y0, x1 = segment[0].X1, y1 = segment[0].Y1;

        for (var i = 0; i < segment.Count; i++)
        {
            var ch = segment[i];
            if (i > 0)
            {
                var prev = segment[i - 1];
                var gap = ch.X0 - prev.X1;
                if (gap > inferredSpaceGap && !char.IsWhiteSpace(prev.Character) && !char.IsWhiteSpace(ch.Character)
                    && !(IsCjk(prev.Character) && IsCjk(ch.Character)))
                {
                    sb.Append(' ');
                }
            }

            sb.Append(ch.Character);
            x0 = Math.Min(x0, ch.X0);
            y0 = Math.Min(y0, ch.Y0);
            x1 = Math.Max(x1, ch.X1);
            y1 = Math.Max(y1, ch.Y1);
        }

        var text = MultiSpaceRegex().Replace(sb.ToString().Trim(), " ");
        if (text.Length > 0)
        {
            output.Add(new RawPdfLine(text, x0, y0, x1, y1));
        }
    }

    private static double Clamp01(double v) => Math.Clamp(v, 0.0, 1.0);
    private static bool IsCjk(char ch) => ch is >= '\u4E00' and <= '\u9FFF' or >= '\u3400' and <= '\u4DBF';

    [GeneratedRegex(@"\d+", RegexOptions.CultureInvariant)]
    private static partial Regex DigitsRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex MultiSpaceRegex();
}
