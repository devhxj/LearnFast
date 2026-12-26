using System.Buffers;
using System.IO.Compression;
using System.Text;
using System.Xml;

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

/// <summary>从 PPTX 或 DOCX 提取的单页结果。</summary>
public sealed record ExtractedOfficePage(
    int PageNumber,
    string Text,
    string? SpeakerNotes,
    IReadOnlyList<string> TableRows,
    int EmbeddedImageCount);

/// <summary>
/// 不依赖 Open XML SDK 的受限 PPTX / DOCX 读取器（V8）。
/// </summary>
/// <remarks>
/// 全程在内存中读取压缩包条目，拒绝绝对路径、<c>..</c> 路径穿越、符号链接与高膨胀炸弹包；
/// XML 解析禁用 DTD 与实体展开（防 XXE）。
/// </remarks>
public static class OfficeDocumentReader
{
    public static IReadOnlyList<ExtractedOfficePage> ReadPptx(Stream zipStream, ZipSafetyLimits? limits = null)
    {
        limits ??= ZipSafetyLimits.Default;
        var entries = ReadSafeZipEntries(
            zipStream,
            limits,
            shouldDecompress: static path =>
                (path.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase)
                 || path.StartsWith("ppt/notesSlides/notesSlide", StringComparison.OrdinalIgnoreCase))
                && path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));

        var slideKeys = entries.Keys
            .Where(k => k.StartsWith("ppt/slides/slide", StringComparison.OrdinalIgnoreCase) && k.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
            .OrderBy(ExtractTrailingNumber)
            .ToList();

        var mediaCountBySlide = CountMediaFiles(entries.Keys, "ppt/media/");
        var pages = new List<ExtractedOfficePage>(slideKeys.Count);

        for (var i = 0; i < slideKeys.Count; i++)
        {
            var slideNum = ExtractTrailingNumber(slideKeys[i]);
            var (text, tables) = ParseXmlTextAndTables(entries[slideKeys[i]], paragraphLocalName: "p", textLocalName: "t", tableRowLocalName: "tr");

            string? notes = null;
            var notesKey = $"ppt/notesSlides/notesSlide{slideNum}.xml";
            if (entries.TryGetValue(notesKey, out var notesBytes))
            {
                notes = ParseXmlTextAndTables(notesBytes, paragraphLocalName: "p", textLocalName: "t", tableRowLocalName: "tr").Text;
            }

            pages.Add(new ExtractedOfficePage(slideNum, text, notes, tables, i == 0 ? mediaCountBySlide : 0));
        }

        return pages;
    }

    public static IReadOnlyList<ExtractedOfficePage> ReadDocx(Stream zipStream, ZipSafetyLimits? limits = null)
    {
        limits ??= ZipSafetyLimits.Default;
        var entries = ReadSafeZipEntries(
            zipStream,
            limits,
            shouldDecompress: static path => string.Equals(path, "word/document.xml", StringComparison.OrdinalIgnoreCase));

        if (!entries.TryGetValue("word/document.xml", out var docBytes))
        {
            throw new InvalidDataException("DOCX 缺少 word/document.xml。");
        }

        var (text, tables) = ParseXmlTextAndTables(docBytes, paragraphLocalName: "p", textLocalName: "t", tableRowLocalName: "tr");
        var mediaCount = CountMediaFiles(entries.Keys, "word/media/");

        return [new ExtractedOfficePage(1, text, null, tables, mediaCount)];
    }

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

                // 对于无需解析内容的媒体文件仅记录路径用于计数，避免将大体积内嵌视频/图片全部解压到内存。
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
        if (normalized.Split('/').Any(seg => seg == ".."))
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

    private static (string Text, IReadOnlyList<string> TableRows) ParseXmlTextAndTables(
        byte[] xmlBytes,
        string paragraphLocalName,
        string textLocalName,
        string tableRowLocalName)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            MaxCharactersInDocument = 8 * 1024 * 1024
        };

        var paragraphs = new List<string>();
        var currentParagraph = new StringBuilder();
        var tableRows = new List<string>();
        var currentRow = new List<string>();
        var inText = false;
        var inTableRow = false;

        using var ms = new MemoryStream(xmlBytes, writable: false);
        using var reader = XmlReader.Create(ms, settings);

        while (reader.Read())
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Element:
                    if (reader.LocalName == textLocalName)
                    {
                        inText = true;
                    }
                    else if (reader.LocalName == tableRowLocalName)
                    {
                        inTableRow = true;
                        currentRow.Clear();
                    }
                    break;
                case XmlNodeType.Text:
                case XmlNodeType.CDATA:
                    if (inText)
                    {
                        currentParagraph.Append(reader.Value);
                    }
                    break;
                case XmlNodeType.EndElement:
                    if (reader.LocalName == textLocalName)
                    {
                        inText = false;
                    }
                    else if (reader.LocalName == paragraphLocalName)
                    {
                        var line = currentParagraph.ToString().Trim();
                        currentParagraph.Clear();
                        if (line.Length > 0)
                        {
                            paragraphs.Add(line);
                            if (inTableRow)
                            {
                                currentRow.Add(line);
                            }
                        }
                    }
                    else if (reader.LocalName == tableRowLocalName)
                    {
                        inTableRow = false;
                        if (currentRow.Count > 0)
                        {
                            tableRows.Add(string.Join(" | ", currentRow));
                        }
                    }
                    break;
            }
        }

        return (string.Join('\n', paragraphs), tableRows);
    }

    private static int CountMediaFiles(IEnumerable<string> keys, string prefix) =>
        keys.Count(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && !k.EndsWith('/'));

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
