using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;

namespace LearnFast.Core.Chunking;

/// <summary>切分后的待索引文档片段。</summary>
public sealed record DocumentChunk(
    string ChunkId,
    string SourceId,
    string PageOrSegment,
    string LocatorJson,
    string HeadingPath,
    string Text);

/// <summary>
/// 确定性文档切片器（纯逻辑）：仅处理已确认资料页，按段落边界切分并生成稳定编号与来源指纹。
/// </summary>
/// <remarks>
/// 遵循检索约定：本地 BGE 上限 480 字符，在线模型上限 1800 字符；
/// 任何未确认（<c>pending_check</c> / <c>pending_ocr</c> / <c>excluded</c> / <c>failed</c>）页绝不进入索引（不变量 3）。
/// </remarks>
public static class DocumentChunker
{
    public const string CurrentChunkerVersion = "v2";
    public const int LocalMaxChunkChars = 480;
    public const int OnlineMaxChunkChars = 1_800;

    /// <summary>按资料来源与已确认页生成切片列表与整体来源指纹。</summary>
    public static (IReadOnlyList<DocumentChunk> Chunks, string SourcesFingerprint) BuildConfirmedChunks(
        IReadOnlyList<SourceManifestPayload> sources,
        int maxChunkChars = LocalMaxChunkChars)
    {
        ArgumentNullException.ThrowIfNull(sources);
        maxChunkChars = Math.Clamp(maxChunkChars, 120, 4_000);

        var chunks = new List<DocumentChunk>();
        var fpBuilder = new StringBuilder();
        fpBuilder.Append(CurrentChunkerVersion).Append('\n');

        foreach (var source in sources.OrderBy(s => s.SourceId, StringComparer.Ordinal))
        {
            foreach (var evidence in SourceEvidence.ConfirmedPages(source))
            {
                var page = evidence.Page;
                var normalizedText = evidence.Text;
                var locator = evidence.Locator;
                var locatorJson = JsonSerializer.Serialize(locator, ContractsJsonContext.Default.SourceLocatorPayload);

                fpBuilder.Append(source.SourceId)
                    .Append('|').Append(source.RawSha256)
                    .Append(source.CompanionSubtitle is { } file ? $"|{file.Sha256}" : string.Empty)
                    .Append('|').Append(page.PageNumber)
                    .Append('|').Append(locatorJson)
                    .Append('|').Append(normalizedText.Length)
                    .Append('|').Append(ComputeShortHash(normalizedText))
                    .Append('\n');

                var pageOrSegment = evidence.PageOrSegment;
                var headingPath = evidence.HeadingPath;

                var parts = SplitIntoParagraphChunks(normalizedText, maxChunkChars);
                for (var i = 0; i < parts.Count; i++)
                {
                    var part = parts[i];
                    var chunkId = $"{source.SourceId}:{pageOrSegment}:{i:D3}";
                    chunks.Add(new DocumentChunk(chunkId, source.SourceId, pageOrSegment, locatorJson, headingPath, part));
                }
            }
        }

        var fingerprint = $"sha256:{ComputeUtf8Sha256Hex(fpBuilder.ToString())}";
        return (chunks, fingerprint);
    }

    public static IReadOnlyList<string> SplitIntoParagraphChunks(string text, int maxChunkChars)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxChunkChars, 2);
        var normalized = NormalizeLineEndings(text);
        var result = new List<string>();
        var start = -1;
        var end = 0;
        void Flush()
        {
            if (start >= 0) result.Add(normalized[start..end].Trim());
            start = -1;
        }

        // 每个片段都必须能逐字返回已确认正文。合并自然段时保留原有分隔符，
        // 长段内的断句只切分，不能再次用空行拼接，否则引用回查时会找不到原文。
        foreach (var range in normalized.AsSpan().Split("\n\n"))
        {
            if (normalized.AsSpan(range).IsWhiteSpace()) continue;
            if (start >= 0 && range.End.Value - start > maxChunkChars) Flush();
            if (range.End.Value - range.Start.Value > maxChunkChars)
            {
                AppendSplitLongParagraph(normalized[range], maxChunkChars, result);
                continue;
            }
            if (start < 0) start = range.Start.Value;
            end = range.End.Value;
        }
        Flush();
        return result;
    }

    private static string[] Paragraphs(string normalized) =>
        normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal static string NormalizeParagraphs(string text) => string.Join("\n\n", Paragraphs(NormalizeLineEndings(text)));

    private static void AppendSplitLongParagraph(string paragraph, int maxChunkChars, List<string> destination)
    {
        var start = 0;
        while (start < paragraph.Length)
        {
            var len = Math.Min(maxChunkChars, paragraph.Length - start);
            if (start + len < paragraph.Length)
            {
                var split = FindPreferredBreak(paragraph, start, len);
                if (split > start + maxChunkChars / 3)
                {
                    len = split - start;
                }
            }

            // 预算以 UTF-16 单元计数。切点位于代理对中间时，两半均留到下一块。
            if (start + len < paragraph.Length && char.IsSurrogatePair(paragraph, start + len - 1)) len--;
            var sliceSpan = paragraph.AsSpan(start, len).Trim();
            if (!sliceSpan.IsEmpty)
            {
                destination.Add(sliceSpan.ToString());
            }

            start += len;
        }
    }

    private static int FindPreferredBreak(string text, int start, int length)
    {
        var end = start + length;
        for (var i = end - 1; i > start; i--)
        {
            var ch = text[i];
            if (ch is '\n' or '。' or '！' or '？' or '；' or '.' or '!' or '?' or ';')
            {
                return i + 1;
            }
        }

        for (var i = end - 1; i > start; i--)
        {
            if (char.IsWhiteSpace(text[i]))
            {
                return i + 1;
            }
        }

        return end;
    }

    /// <summary>拼合页面正文与用户在读取检查中修订的公式/图示标注，确保修订进入索引与指纹。</summary>
    public static string BuildConfirmedPageText(SourcePagePayload page) => ComposePage(page, null);

    /// <summary>仅在摘录唯一匹配时返回与之相交的行框及标注，偏移与切片使用同一套正文拼合规则。</summary>
    public static IReadOnlyList<double[]> FindExcerptBoxes(SourcePagePayload page, string? excerpt)
    {
        if (string.IsNullOrWhiteSpace(excerpt)) return [];
        var regions = new List<(int Start, int End, double[] Box)>();
        var text = ComposePage(page, regions);
        var start = text.IndexOf(excerpt, StringComparison.Ordinal);
        if (start < 0 || start != text.LastIndexOf(excerpt, StringComparison.Ordinal)) return [];
        return regions.Where(r => r.Start < start + excerpt.Length && r.End > start).Select(r => r.Box).ToArray();
    }

    private static string ComposePage(SourcePagePayload page, List<(int Start, int End, double[] Box)>? regions)
    {
        var body = NormalizeLineEndings(page.Text);
        if (regions is not null && page.Lines.Count > 0)
        {
            var offset = 0;
            foreach (var line in page.Lines)
            {
                var value = NormalizeLineEndings(line.Text);
                if (offset > body.Length || !body.AsSpan(offset).StartsWith(value, StringComparison.Ordinal)) break;
                if (value.Length > 0) regions.Add((offset, offset + value.Length, line.Box));
                offset += value.Length;
                if (offset == body.Length || body[offset] != '\n') break;
                offset++;
            }
        }
        if (page.FormulaRegions.Count == 0 && page.FigureRegions.Count == 0) return body;

        var sb = new StringBuilder(body);
        void Append(string? value, double[] box)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            if (sb.Length > 0) sb.Append('\n');
            var start = sb.Length;
            sb.Append(value.Trim());
            regions?.Add((start, sb.Length, box));
        }
        foreach (var formula in page.FormulaRegions) Append(formula.Latex, formula.Box);
        foreach (var figure in page.FigureRegions) Append(figure.Caption, figure.Box);
        return sb.ToString();
    }

    private static string NormalizeLineEndings(string text)
    {
        var span = text.AsSpan();
        var hasBom = span.Length > 0 && span[0] == '\uFEFF';
        var hasCr = span.Contains('\r');
        if (!hasBom && !hasCr)
        {
            return text;
        }

        var cleaned = hasBom ? text.TrimStart('\uFEFF') : text;
        return hasCr ? cleaned.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : cleaned;
    }

    private static string ComputeShortHash(string text) => ComputeUtf8Sha256Hex(text, truncateChars: 16);

    private static string ComputeUtf8Sha256Hex(string text, int truncateChars = 64)
    {
        var maxBytes = Encoding.UTF8.GetMaxByteCount(text.Length);
        Span<byte> hash = stackalloc byte[32];
        if (maxBytes <= 1024)
        {
            Span<byte> utf8 = stackalloc byte[maxBytes];
            var written = Encoding.UTF8.GetBytes(text.AsSpan(), utf8);
            SHA256.HashData(utf8[..written], hash);
        }
        else
        {
            var rented = ArrayPool<byte>.Shared.Rent(maxBytes);
            try
            {
                var written = Encoding.UTF8.GetBytes(text.AsSpan(), rented);
                SHA256.HashData(rented.AsSpan(0, written), hash);
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        var hex = Convert.ToHexStringLower(hash);
        return truncateChars < hex.Length ? hex[..truncateChars] : hex;
    }
}
