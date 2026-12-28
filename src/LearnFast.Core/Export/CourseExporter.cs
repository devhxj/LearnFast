using System.Text;
using System.Text.Json;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts.Course;
using LearnFast.Core.Scheduling;

namespace LearnFast.Core.Export;

/// <summary>
/// 三期 M3.2 封闭结构导出与闪卡 CSV/Anki 导入导出器（纯 Core 逻辑，不执行或清洗任意 XML/脚本）。
/// </summary>
public static partial class CourseExporter
{
    /// <summary>导出 RFC 4180 闪卡 CSV，并中和 Excel 公式注入前缀（= / + / - / @）。</summary>
    public static string ExportFlashcardsCsv(IReadOnlyList<CardPayload> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var sb = new StringBuilder();
        var rich = cards.Any(c => c.Cloze is not null || c.FrontMedia?.Latex is not null || c.BackMedia?.Latex is not null);
        sb.Append("front,back,topic_id,refs");
        if (rich) sb.Append(",cloze_json,front_latex,back_latex");
        sb.Append("\r\n");
        foreach (var card in cards)
        {
            sb.Append(EscapeCsvField(NeutralizeSpreadsheetFormula(card.Front)));
            sb.Append(',');
            sb.Append(EscapeCsvField(NeutralizeSpreadsheetFormula(card.Back)));
            sb.Append(',');
            sb.Append(EscapeCsvField(NeutralizeSpreadsheetFormula(card.TopicId)));
            sb.Append(',');
            sb.Append(EscapeCsvField(NeutralizeSpreadsheetFormula(string.Join(';', card.Refs))));
            if (rich)
            {
                var parts = card.Cloze is null ? "" : JsonSerializer.Serialize(card.Cloze, ContractsJsonContext.Default.IReadOnlyListClozePartPayload);
                sb.Append(',').Append(EscapeCsvField(parts));
                sb.Append(',').Append(EscapeCsvField(NeutralizeSpreadsheetFormula(card.FrontMedia?.Latex ?? "")));
                sb.Append(',').Append(EscapeCsvField(NeutralizeSpreadsheetFormula(card.BackMedia?.Latex ?? "")));
            }
            sb.Append("\r\n");
        }

        return sb.ToString();
    }

    /// <summary>导出 Anki 兼容 UTF-8 TSV（显式禁 HTML 执行，并避免正面首字符 # 被 Anki 当成注释指令）。</summary>
    public static string ExportFlashcardsAnkiTsv(IReadOnlyList<CardPayload> cards)
    {
        ArgumentNullException.ThrowIfNull(cards);
        var sb = new StringBuilder();
        sb.Append("#separator:tab\n#html:false\n#tags column:3\n");
        foreach (var card in cards)
        {
            var front = NeutralizeSpreadsheetFormula(SanitizeTsvField(FlashcardContent.Text(card, back: false)));
            if (front.StartsWith('#'))
            {
                front = "\\" + front;
            }

            var back = NeutralizeSpreadsheetFormula(SanitizeTsvField(FlashcardContent.Text(card, back: true)));
            var tag = NeutralizeSpreadsheetFormula(SanitizeTsvField(card.TopicId));
            sb.Append(front).Append('\t').Append(back).Append('\t').Append(tag).Append('\n');
        }

        return sb.ToString();
    }

    /// <summary>读取 Anki 的 UTF-8 纯文本制表符交换格式，忽略指令行。只把前两列作为文本，不加载媒体或解释 HTML。</summary>
    public static IReadOnlyList<CardPayload> ImportFlashcardsAnkiTsv(string text, string defaultTopicId = "t01")
    {
        var result = new List<CardPayload>();
        using var reader = new StringReader(text.TrimStart('\uFEFF'));
        while (reader.ReadLine() is { } line)
        {
            if (string.IsNullOrWhiteSpace(line) || line.StartsWith('#')) continue;
            var fields = line.Split('\t', 4);
            if (fields.Length < 2) throw new InvalidDataException("TSV · front, back");
            var front = fields[0].StartsWith("\\#", StringComparison.Ordinal) ? fields[0][1..] : fields[0];
            result.Add(new()
            {
                Id = $"imp_k_{result.Count + 1:0000}", Front = UnescapeSpreadsheetNeutralization(front),
                Back = UnescapeSpreadsheetNeutralization(fields[1]),
                TopicId = fields.Length > 2 && !string.IsNullOrWhiteSpace(fields[2])
                    ? UnescapeSpreadsheetNeutralization(fields[2].Trim()) : defaultTopicId
            });
        }
        return result;
    }

    /// <summary>解析导出的 RFC 4180 闪卡 CSV。扩展列需有对应表头，不能把其他软件的任意附加列当成协议数据。</summary>
    public static IReadOnlyList<CardPayload> ImportFlashcardsCsv(string csvText, string defaultTopicId = "t01")
    {
        if (string.IsNullOrWhiteSpace(csvText))
        {
            return [];
        }

        var rows = ParseCsvRows(csvText.TrimStart('\uFEFF'));
        var cards = new List<CardPayload>();
        var startRow = rows.Count > 0 && rows[0].Count >= 2 && string.Equals(rows[0][0], "front", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;
        var cloze = Column("cloze_json");
        var frontLatex = Column("front_latex");
        var backLatex = Column("back_latex");

        int Column(string name) => startRow == 0 ? -1 : rows[0].FindIndex(s => s.Equals(name, StringComparison.OrdinalIgnoreCase));

        for (var i = startRow; i < rows.Count; i++)
        {
            var row = rows[i];
            if (row.Count < 2 || string.IsNullOrWhiteSpace(row[0]))
            {
                continue;
            }

            var topicId = row.Count >= 3 && !string.IsNullOrWhiteSpace(row[2]) ? UnescapeSpreadsheetNeutralization(row[2].Trim()) : defaultTopicId;
            var refs = row.Count >= 4 && !string.IsNullOrWhiteSpace(row[3])
                ? UnescapeSpreadsheetNeutralization(row[3]).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                : [];
            string? Field(int index) => index >= 0 && index < row.Count && row[index].Length > 0 ? row[index] : null;
            CardMediaPayload? Formula(int index) => Field(index) is { } value ? new(UnescapeSpreadsheetNeutralization(value)) : null;
            var parts = Field(cloze) is { } json
                ? JsonSerializer.Deserialize(json, ContractsJsonContext.Default.IReadOnlyListClozePartPayload) : null;
            if (parts?.Any(p => p?.Text is null) == true) throw new InvalidDataException("CSV · cloze_json");
            cards.Add(new CardPayload
            {
                Id = $"imp_k_{i:0000}",
                Front = UnescapeSpreadsheetNeutralization(row[0]),
                Back = UnescapeSpreadsheetNeutralization(row[1]),
                Cloze = parts, FrontMedia = Formula(frontLatex), BackMedia = Formula(backLatex),
                TopicId = topicId,
                Refs = refs
            });
        }

        return cards;
    }

    private static string NeutralizeSpreadsheetFormula(string value)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var first = value[0];
        if (first is '=' or '+' or '-' or '@' or '\t' or '\r')
        {
            return "'" + value;
        }

        // 前导空白后紧跟公式触发符也需中和，防止部分表格软件忽略前导空格执行公式。
        var trimmed = value.AsSpan().TrimStart();
        if (!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@')
        {
            return "'" + value;
        }

        return value;
    }

    private static string UnescapeSpreadsheetNeutralization(string value)
    {
        if (value.Length < 2 || value[0] != '\'')
        {
            return value;
        }

        var rest = value.AsSpan(1);
        var trimmed = rest.TrimStart();
        if (rest[0] is '=' or '+' or '-' or '@' or '\t' or '\r'
            || (!trimmed.IsEmpty && trimmed[0] is '=' or '+' or '-' or '@'))
        {
            return value[1..];
        }

        return value;
    }

    private static string EscapeCsvField(string value)
    {
        var s = value ?? string.Empty;
        if (s.ContainsAny([',', '"', '\r', '\n']))
        {
            return $"\"{s.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return s;
    }

    private static string SanitizeTsvField(string value) =>
        (value ?? string.Empty)
            .Replace('\t', ' ')
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\r', ' ')
            .Replace('\n', ' ');

    private static List<List<string>> ParseCsvRows(string text)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(ch);
                }
            }
            else if (ch == '"' && field.Length == 0)
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch == '\r' || ch == '\n')
            {
                if (ch == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                row.Add(field.ToString());
                field.Clear();
                if (row.Any(c => c.Length > 0))
                {
                    rows.Add(row);
                }

                row = [];
            }
            else
            {
                field.Append(ch);
            }
        }

        if (inQuotes) throw new InvalidDataException("CSV · 缺少结束引号。");
        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            if (row.Any(c => c.Length > 0))
            {
                rows.Add(row);
            }
        }

        return rows;
    }
}
