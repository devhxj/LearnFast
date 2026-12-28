using System.Text;

namespace LearnFast.IntegrationTests;

/// <summary>脚本和集成测试共用一份自制 PDF 1.4。每页的三位编号用于核对文本、页序与检索定位。</summary>
internal static class PdfFixture
{
    public const int PageCount = 200;
    public static string Text(int number) => $"Reference angles exercise {number:D3}";

    public static byte[] Build(int pages = PageCount, Func<int, string>? contents = null)
    {
        var text = new StringBuilder("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        void Object(string body)
        {
            offsets.Add(text.Length);
            text.Append($"{offsets.Count - 1} 0 obj\n{body}\nendobj\n");
        }
        Object("<< /Type /Catalog /Pages 2 0 R >>");
        var kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{4 + i * 2} 0 R"));
        Object($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>");
        Object("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>");
        for (var i = 0; i < pages; i++)
        {
            Object($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents {5 + i * 2} 0 R >>");
            var line = (contents ?? Text)(i + 1);
            if (line.Any(c => c is < ' ' or > '~' or '(' or ')' or '\\'))
                throw new ArgumentException("测试夹具只支持无转义的 ASCII 正文。", nameof(contents));
            var content = $"BT /F1 18 Tf 72 620 Td ({line}) Tj ET";
            Object($"<< /Length {content.Length} >>\nstream\n{content}\nendstream");
        }
        var xref = text.Length;
        text.Append($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) text.Append($"{offset:D10} 00000 n \n");
        text.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(text.ToString());
    }
}
