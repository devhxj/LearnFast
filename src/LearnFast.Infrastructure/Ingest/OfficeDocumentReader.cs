using System.Buffers;
using System.IO.Compression;
using LearnFast.Core.Chunking;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>受限 ZIP 解包安全预算。</summary>
public sealed record ZipSafetyLimits
{
    public int MaxEntries { get; init; } = 1_000;
    public long MaxEntryUncompressedBytes { get; init; } = 16 * 1024 * 1024;
    public long MaxTotalUncompressedBytes { get; init; } = 128 * 1024 * 1024;
    public double MaxCompressionRatio { get; init; } = 100.0;

    public static ZipSafetyLimits Default { get; } = new();
}

/// <summary>文档中实际出现的内嵌图像。只保存包内数据，说明文字来自该次引用的替代文本。</summary>
public sealed record OfficePicture(string PartName, ReadOnlyMemory<byte> Bytes, string? Description);

/// <summary>从 PPTX 或 DOCX 提取的一页。正文已按原顺序包含表格行，TableRows 只供结构化检查。</summary>
public sealed record ExtractedOfficePage(int PageNumber, string Text, string? SpeakerNotes,
    IReadOnlyList<string> TableRows, IReadOnlyList<OfficePicture> Pictures)
{
    public int EmbeddedImageCount => Pictures.Count;
}

/// <summary>受限 Office Open XML 资料读取器。仅解压文档、内部关系和受支持的位图，不执行任何嵌入内容。</summary>
public static partial class OfficeDocumentReader
{
    public static IReadOnlyList<ExtractedOfficePage> ReadPptx(Stream zipStream, ZipSafetyLimits? limits = null)
    {
        limits ??= ZipSafetyLimits.Default;
        var entries = ReadSafeZipEntries(zipStream, limits, path =>
            path.Equals("ppt/presentation.xml", StringComparison.OrdinalIgnoreCase) ||
            path.Equals("ppt/_rels/presentation.xml.rels", StringComparison.OrdinalIgnoreCase) ||
            ((Under(path, "ppt/slides/") || Under(path, "ppt/notesSlides/")) &&
                (path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".rels", StringComparison.OrdinalIgnoreCase))) ||
            IsPicture(path, "ppt/"));
        var pages = new List<ExtractedOfficePage>();
        var content = new OfficeContent(entries, limits);
        foreach (var part in SlideOrder(entries))
        {
            var links = Relationships(entries, part);
            var slide = content.Read(part, links, isSlide: true).Single();
            var notesPart = links.Values.FirstOrDefault(path => Under(path, "ppt/notesSlides/"));
            // 无关系清单的旧式导出可能只按编号存储备注。有清单时不得把其他幻灯片的同号备注移入。
            if (notesPart is null && !entries.ContainsKey(RelationshipPath(part)))
                notesPart = $"ppt/notesSlides/notesSlide{ExtractTrailingNumber(part)}.xml";
            if (notesPart is not null && entries.ContainsKey(notesPart))
            {
                var notes = content.Read(notesPart, Relationships(entries, notesPart), isSlide: true).Single();
                slide = slide with { SpeakerNotes = notes.Text, Pictures = [.. slide.Pictures, .. notes.Pictures] };
            }
            pages.Add(slide with { PageNumber = pages.Count + 1 });
        }
        if (pages.Count == 0) throw new InvalidDataException("PPTX 缺少幻灯片。");
        return pages;
    }

    public static IReadOnlyList<ExtractedOfficePage> ReadDocx(Stream zipStream, ZipSafetyLimits? limits = null)
    {
        const string part = "word/document.xml";
        limits ??= ZipSafetyLimits.Default;
        var entries = ReadSafeZipEntries(zipStream, limits, path =>
            path.Equals(part, StringComparison.OrdinalIgnoreCase) || path.Equals("word/styles.xml", StringComparison.OrdinalIgnoreCase)
            || path.Equals(RelationshipPath(part), StringComparison.OrdinalIgnoreCase) || IsPicture(path, "word/"));
        if (!entries.ContainsKey(part)) throw new InvalidDataException("DOCX 缺少 word/document.xml。");
        return new OfficeContent(entries, limits).Read(part, Relationships(entries, part), isSlide: false);
    }

    private static bool Under(string path, string prefix) => path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);

    private static bool IsPicture(string path, string root) => Under(path, root + "media/") &&
        SourceFileFormats.Matches(SourceFileFormats.Extension(path), Kinds.Image);

    /// <summary>校验并安全读入压缩包条目（可按需跳过大体积媒体二进制解压，同时仍执行路径安全、重名与压缩比校验）。</summary>
    public static Dictionary<string, byte[]> ReadSafeZipEntries(
        Stream zipStream,
        ZipSafetyLimits? limits = null,
        Func<string, bool>? shouldDecompress = null)
    {
        limits ??= ZipSafetyLimits.Default;
        ArgumentNullException.ThrowIfNull(zipStream);

        using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read, leaveOpen: true);
        if (archive.Entries.Count > limits.MaxEntries)
        {
            throw new InvalidDataException($"压缩包条目数 {archive.Entries.Count} 超过上限 {limits.MaxEntries}。");
        }

        var result = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long totalBytes = 0;
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            foreach (var entry in archive.Entries)
            {
                ValidateZipEntryPathAndAttributes(entry);

                if (entry.Length > limits.MaxEntryUncompressedBytes)
                {
                    throw new InvalidDataException($"压缩包条目 {entry.FullName} 声明大小超限。");
                }

                if (entry.CompressedLength > 0 && (double)entry.Length / entry.CompressedLength > limits.MaxCompressionRatio)
                {
                    throw new InvalidDataException($"检测到可疑高压缩比条目（Zip Bomb）: {entry.FullName}");
                }

                if (string.IsNullOrEmpty(entry.Name))
                {
                    continue;
                }

                var normalizedName = entry.FullName.Replace('\\', '/');
                if (result.ContainsKey(normalizedName))
                {
                    throw new InvalidDataException($"压缩包包含重复路径条目: {normalizedName}");
                }

                // 跳过视频、字体等不参与解析的资源，仍记录路径以拒绝重名。
                if (shouldDecompress is not null && !shouldDecompress(normalizedName))
                {
                    result[normalizedName] = [];
                    continue;
                }

                using var entryStream = entry.Open();
                using var ms = new MemoryStream();
                long entryBytes = 0;
                int read;
                while ((read = entryStream.Read(buffer, 0, 8192)) > 0)
                {
                    entryBytes += read;
                    totalBytes += read;

                    if (entryBytes > limits.MaxEntryUncompressedBytes)
                    {
                        throw new InvalidDataException($"压缩包条目 {entry.FullName} 实际解压字节超限。");
                    }

                    if (totalBytes > limits.MaxTotalUncompressedBytes)
                    {
                        throw new InvalidDataException($"压缩包总解压字节超过上限 {limits.MaxTotalUncompressedBytes}。");
                    }

                    if (entry.CompressedLength > 0 && (double)entryBytes / entry.CompressedLength > limits.MaxCompressionRatio)
                    {
                        throw new InvalidDataException($"检测到实际高压缩比条目（Zip Bomb）: {entry.FullName}");
                    }

                    ms.Write(buffer, 0, read);
                }

                if (entryBytes != entry.Length) throw new InvalidDataException("Office 条目实际长度与声明不一致。");
                result[normalizedName] = ms.ToArray();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        return result;
    }

    private static void ValidateZipEntryPathAndAttributes(ZipArchiveEntry entry)
    {
        var raw = entry.FullName;
        if (string.IsNullOrWhiteSpace(raw))
        {
            throw new InvalidDataException("压缩包存在空路径条目。");
        }

        if (raw.StartsWith('/') || raw.StartsWith('\\') || Path.IsPathRooted(raw) || raw.Contains(':'))
        {
            throw new InvalidDataException($"禁止绝对路径或盘符条目: {raw}");
        }

        var normalized = raw.Replace('\\', '/');
        if (normalized.TrimEnd('/').Split('/').Any(seg => seg is ".." or "." or ""))
        {
            throw new InvalidDataException($"禁止路径穿越条目: {raw}");
        }

        // POSIX 外部属性高 16 位中 S_IFLNK (0xA000) 表示符号链接，直接拒绝。
        var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixMode == 0xA000)
        {
            throw new InvalidDataException($"禁止符号链接条目: {raw}");
        }
    }

    private static int ExtractTrailingNumber(string path)
    {
        var stem = Path.GetFileNameWithoutExtension(path);
        var idx = stem.Length;
        while (idx > 0 && char.IsDigit(stem[idx - 1]))
        {
            idx--;
        }

        return idx < stem.Length && int.TryParse(stem[idx..], out var num) ? num : 0;
    }
}
