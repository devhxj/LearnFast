using System.Globalization;
using System.Text;
using System.Xml;

namespace LearnFast.Infrastructure.Ingest;

public static partial class OfficeDocumentReader
{
    /// <summary>流式解析段落、样式和内嵌关系。DOCX 按显式分页符分段，不从字体大小或章节名称猜测分页和标题。</summary>
    private sealed class OfficeContent(Dictionary<string, byte[]> entries, ZipSafetyLimits limits)
    {
        private readonly Dictionary<string, (int? Level, string? Parent)> _styles = ReadStyles(entries);
        private long _remaining = limits.MaxTotalUncompressedBytes;
        private int _pictures = limits.MaxEntries;

        // 同一个部件可能由多份备注或图片关系反复引用。另按展开次数计费，不能只检查 ZIP 里的单份大小。
        private void Consume(long length)
        {
            if ((_remaining -= length) < 0) throw new InvalidDataException("Office 内容引用总量超出上限。");
        }

        public List<ExtractedOfficePage> Read(string part, Dictionary<string, string> links, bool isSlide)
        {
            var data = entries[part];
            Consume(data.Length);
            using var xml = OpenXml(data);
            var pages = new List<ExtractedOfficePage>();
            var lines = new List<string>();
            var tables = new List<string>();
            var pictures = new List<OfficePicture>();
            var paragraph = new StringBuilder();
            var cell = new List<string>();
            var row = new List<string>();
            string? style = null, description = null;
            int? level = null;
            var rowDepth = -1;
            var textDepth = -1;
            var drawingDepth = -1;
            void EndParagraph()
            {
                var text = paragraph.ToString().Trim();
                paragraph.Clear();
                if (text.Length == 0) return;
                if (rowDepth >= 0) cell.Add(text);
                else
                {
                    var heading = level ?? StyleLevel(style);
                    lines.Add(heading is >= 0 and < 9 ? new string('#', heading.Value + 1) + " " + text : text);
                }
            }

            void EndPage()
            {
                EndParagraph();
                pages.Add(new(pages.Count + 1, string.Join('\n', lines), null, tables.ToArray(), pictures.ToArray()));
                lines.Clear();
                tables.Clear();
                pictures.Clear();
            }

            while (xml.Read())
            {
                if (xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace)
                {
                    if (textDepth >= 0) paragraph.Append(xml.Value);
                    continue;
                }
                if (xml.NodeType == XmlNodeType.Element)
                {
                    switch (xml.LocalName)
                    {
                        case "p":
                            style = null;
                            level = null;
                            break;
                        case "t" when !xml.IsEmptyElement: textDepth = xml.Depth; break;
                        case "tab": paragraph.Append('\t'); break;
                        case "br" when !isSlide && rowDepth < 0 && Attribute(xml, "type") == "page":
                            EndPage();
                            break;
                        case "br" or "cr": paragraph.Append('\n'); break;
                        case "pStyle": style = Attribute(xml, "val"); break;
                        case "outlineLvl": level = ReadLevel(xml); break;
                        case "tr" when rowDepth < 0:
                            rowDepth = xml.Depth;
                            row.Clear();
                            cell.Clear();
                            break;
                        case "drawing" or "pic" when drawingDepth < 0:
                            drawingDepth = xml.Depth;
                            description = null;
                            break;
                        case "docPr" or "cNvPr" when drawingDepth >= 0:
                            description ??= Attribute(xml, "descr") ?? Attribute(xml, "title");
                            break;
                        case "blip" or "imagedata":
                            var key = Attribute(xml, xml.LocalName == "blip" ? "embed" : "id");
                            if (key is null || !links.TryGetValue(key, out var name) ||
                                !IsPicture(name, isSlide ? "ppt/" : "word/")) break;
                            if (--_pictures < 0) throw new InvalidDataException("Office 图片引用数量超出上限。");
                            var image = entries[name];
                            Consume(image.Length + (description?.Length ?? 0));
                            pictures.Add(new(name, image, description));
                            break;
                    }
                    if (!xml.IsEmptyElement) continue;
                }
                else if (xml.NodeType != XmlNodeType.EndElement) continue;
                switch (xml.LocalName)
                {
                    case "t" when textDepth == xml.Depth: textDepth = -1; break;
                    case "p": EndParagraph(); break;
                    case "drawing" or "pic" when drawingDepth == xml.Depth:
                        drawingDepth = -1;
                        description = null;
                        break;
                    case "tc" when rowDepth >= 0:
                        row.Add(string.Join(' ', cell));
                        cell.Clear();
                        break;
                    case "tr" when rowDepth == xml.Depth:
                        if (row.Count == 0) row.AddRange(cell);
                        if (row.Any(value => !string.IsNullOrWhiteSpace(value)))
                        {
                            var line = string.Join(" | ", row);
                            lines.Add(line);
                            tables.Add(line);
                        }
                        rowDepth = -1;
                        break;
                }
            }
            if (pages.Count == 0 || lines.Count > 0 || pictures.Count > 0 || paragraph.Length > 0) EndPage();
            return pages;
        }

        private static int? ReadLevel(XmlReader xml) =>
            int.TryParse(Attribute(xml, "val"), NumberStyles.None, CultureInfo.InvariantCulture, out var depth)
                && depth is >= 0 and <= 9 ? depth : null;

        private int? StyleLevel(string? style)
        {
            // 遇到循环继承时回退到正文。显式的 9 表示正文，会覆盖继承自父样式的标题级别。
            var depth = 0;
            while (style is not null && depth++ < 64 && _styles.TryGetValue(style, out var current))
            {
                if (current.Level is { } level) return level;
                style = current.Parent;
            }
            return null;
        }

        private static Dictionary<string, (int? Level, string? Parent)> ReadStyles(Dictionary<string, byte[]> entries)
        {
            var styles = new Dictionary<string, (int?, string?)>(StringComparer.Ordinal);
            if (!entries.TryGetValue("word/styles.xml", out var bytes) || bytes.Length == 0) return styles;
            using var xml = OpenXml(bytes);
            string? id = null, parent = null;
            int? level = null;
            while (xml.Read())
            {
                if (xml.NodeType == XmlNodeType.Element)
                {
                    if (xml.LocalName == "style")
                    {
                        id = Attribute(xml, "styleId");
                        parent = null;
                        level = null;
                    }
                    else if (xml.LocalName == "basedOn") parent = Attribute(xml, "val");
                    else if (xml.LocalName == "outlineLvl") level = ReadLevel(xml);
                }
                if (xml.NodeType == XmlNodeType.EndElement && xml.LocalName == "style" && id is not null)
                {
                    styles[id] = (level, parent);
                    id = null;
                }
            }
            return styles;
        }
    }
}
