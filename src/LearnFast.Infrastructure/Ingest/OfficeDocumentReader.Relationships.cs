using System.Xml;

namespace LearnFast.Infrastructure.Ingest;

public static partial class OfficeDocumentReader
{
    private static XmlReader OpenXml(byte[] data) => XmlReader.Create(new MemoryStream(data, writable: false),
        new XmlReaderSettings
        {
            CloseInput = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            IgnoreComments = true, IgnoreProcessingInstructions = true, MaxCharactersInDocument = 8 * 1024 * 1024
        });

    // 不假定 XML 的前缀。sldId 的无命名空间 id 是一个数字，带命名空间的 r:id 才是关系标识。
    private static string? Attribute(XmlReader reader, string name, bool qualified = false)
    {
        string? value = null;
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                if (reader.LocalName != name || (qualified && reader.NamespaceURI.Length == 0)) continue;
                value = reader.Value;
                break;
            } while (reader.MoveToNextAttribute());
            reader.MoveToElement();
        }
        return value;
    }

    private static string RelationshipPath(string part)
    {
        var split = part.LastIndexOf('/') + 1;
        return $"{part[..split]}_rels/{part[split..]}.rels";
    }

    /// <summary>关系只在已验证的 ZIP 条目表内解析。允许包内相对引用 ../media，禁止越过包根或访问外部资源。</summary>
    private static Dictionary<string, string> Relationships(Dictionary<string, byte[]> entries, string part)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!entries.TryGetValue(RelationshipPath(part), out var data)) return result;
        using var xml = OpenXml(data);
        while (xml.Read())
        {
            if (xml.NodeType != XmlNodeType.Element || xml.LocalName != "Relationship" ||
                xml.GetAttribute("TargetMode") is { } mode && !mode.Equals("Internal", StringComparison.OrdinalIgnoreCase) ||
                xml.GetAttribute("Id") is not { Length: > 0 } id || xml.GetAttribute("Target") is not { Length: > 0 } target) continue;
            var path = ResolvePart(part, target);
            if (path is not null && entries.ContainsKey(path) && !result.TryAdd(id, path))
                throw new InvalidDataException("Office 文档含有重复的内部关系标识。");
        }
        return result;
    }

    private static string? ResolvePart(string part, string target)
    {
        var decoded = Uri.UnescapeDataString(target);
        if (decoded.StartsWith("//", StringComparison.Ordinal) || decoded.IndexOfAny([':', '\\', '?', '#', '\0']) >= 0) return null;
        var segments = decoded.StartsWith('/') ? new List<string>() : part[..part.LastIndexOf('/')].Split('/').ToList();
        foreach (var segment in decoded.Split('/'))
        {
            if (segment is "" or ".") continue;
            if (segment == "..")
            {
                if (segments.Count == 0) throw new InvalidDataException("Office 内部关系越过包根目录。");
                segments.RemoveAt(segments.Count - 1);
            }
            else segments.Add(segment);
        }
        return string.Join('/', segments);
    }

    private static IEnumerable<string> SlideOrder(Dictionary<string, byte[]> entries)
    {
        const string presentation = "ppt/presentation.xml";
        static bool IsSlide(string path) => Under(path, "ppt/slides/slide") &&
            path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase) && ExtractTrailingNumber(path) > 0;
        if (!entries.TryGetValue(presentation, out var data))
        {
            // 一些转换器只输出按编号命名的幻灯片部件，缺少演示文稿清单时才能按编号推定顺序。
            return entries.Keys.Where(IsSlide).OrderBy(ExtractTrailingNumber).ThenBy(k => k, StringComparer.Ordinal);
        }

        var links = Relationships(entries, presentation);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var slides = new List<string>();
        using var reader = OpenXml(data);
        var listDepth = -1;
        while (reader.Read())
        {
            if (reader.LocalName == "sldIdLst")
                listDepth = reader.NodeType == XmlNodeType.Element && !reader.IsEmptyElement ? reader.Depth : -1;
            if (listDepth < 0 || reader.Depth != listDepth + 1 || reader.NodeType != XmlNodeType.Element || reader.LocalName != "sldId") continue;
            if (Attribute(reader, "id", qualified: true) is not { } id || !links.TryGetValue(id, out var path) ||
                !IsSlide(path) || !seen.Add(path))
                throw new InvalidDataException("幻灯片清单缺少对应部件或重复引用。");
            slides.Add(path);
        }
        return slides;
    }
}
