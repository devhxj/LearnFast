using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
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
    public const string CurrentChunkerVersion = "v1";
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
            var confirmedPages = source.Pages
                .Where(p => string.Equals(p.Status, LearnFastDomainConstants.SourcePageStatuses.Confirmed, StringComparison.Ordinal))
                .OrderBy(p => p.PageNumber)
                .ToList();

            foreach (var page in confirmedPages)
            {
                var normalizedText = BuildConfirmedPageText(page);
                if (string.IsNullOrWhiteSpace(normalizedText))
                {
                    continue;
                }

                fpBuilder.Append(source.SourceId)
                    .Append('|').Append(source.RawSha256)
                    .Append('|').Append(page.PageNumber)
                    .Append('|').Append(normalizedText.Length)
                    .Append('|').Append(ComputeShortHash(normalizedText))
                    .Append('\n');

                var locator = BuildLocator(source.SourceKind, page);
                var locatorJson = JsonSerializer.Serialize(locator, ContractsJsonContext.Default.SourceLocatorPayload);
                var isTimeBased = source.SourceKind is LearnFastDomainConstants.SourceKinds.Subtitle or LearnFastDomainConstants.SourceKinds.Audio;
                var pageOrSegment = isTimeBased
                    ? $"seg-{page.PageNumber:D4}"
                    : $"p{page.PageNumber:D4}";
                var headingPath = $"{source.Title} / {(source.SourceKind == LearnFastDomainConstants.SourceKinds.Pptx ? $"幻灯片 {page.PageNumber}" : isTimeBased ? $"片段 {page.PageNumber}" : $"第 {page.PageNumber} 页")}";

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
        var normalized = NormalizeLineEndings(text);
        var rawParagraphs = normalized.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (rawParagraphs.Length == 0)
        {
            return [];
        }

        var paragraphs = new List<string>(rawParagraphs.Length);
        for (var i = 0; i < rawParagraphs.Length; i++)
        {
            var p = rawParagraphs[i];
            if (string.IsNullOrWhiteSpace(p))
            {
                continue;
            }

            if (p.Length <= maxChunkChars)
            {
                paragraphs.Add(p);
            }
            else
            {
                AppendSplitLongParagraph(p, maxChunkChars, paragraphs);
            }
        }

        if (paragraphs.Count == 0)
        {
            return [];
        }

        var result = new List<string>();
        var current = new StringBuilder(Math.Min(maxChunkChars, normalized.Length));
        for (var i = 0; i < paragraphs.Count; i++)
        {
            var para = paragraphs[i];
            if (current.Length == 0)
            {
                current.Append(para);
            }
            else if (current.Length + 2 + para.Length <= maxChunkChars)
            {
                current.Append("\n\n").Append(para);
            }
            else
            {
                result.Add(current.ToString());
                current.Clear();
                current.Append(para);
            }
        }

        if (current.Length > 0)
        {
            result.Add(current.ToString());
        }

        return result;
    }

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

    private static SourceLocatorPayload BuildLocator(string sourceKind, SourcePagePayload page) => sourceKind switch
    {
        LearnFastDomainConstants.SourceKinds.Pptx => new SourceLocatorPayload { Kind = "slide", Slide = page.PageNumber },
        LearnFastDomainConstants.SourceKinds.Subtitle or LearnFastDomainConstants.SourceKinds.Audio => new SourceLocatorPayload
        {
            Kind = "time",
            Start = page.StartSeconds,
            End = page.EndSeconds
        },
        _ => new SourceLocatorPayload { Kind = "page", Page = page.PageNumber }
    };

    /// <summary>拼合页面正文与用户在读取检查中修订的公式/图示标注，确保修订进入索引与指纹。</summary>
    public static string BuildConfirmedPageText(SourcePagePayload page)
    {
        var baseText = NormalizeLineEndings(page.Text);
        var hasFormulas = page.FormulaRegions is { Count: > 0 };
        var hasFigures = page.FigureRegions is { Count: > 0 };
        if (!hasFormulas && !hasFigures)
        {
            return baseText;
        }

        var sb = new StringBuilder(baseText);
        if (hasFormulas)
        {
            foreach (var f in page.FormulaRegions)
            {
                if (!string.IsNullOrWhiteSpace(f.Latex))
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(f.Latex.Trim());
                }
            }
        }

        if (hasFigures)
        {
            foreach (var fig in page.FigureRegions)
            {
                if (!string.IsNullOrWhiteSpace(fig.Caption))
                {
                    if (sb.Length > 0) sb.Append('\n');
                    sb.Append(fig.Caption.Trim());
                }
            }
        }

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
