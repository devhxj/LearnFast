using LearnFast.Contracts.Ingest;

namespace LearnFast.Core.Chunking;

/// <summary>根据整页 OCR 的行框判断逐行读取是否容易串栏，供快速模式决定是否需要版面模型。</summary>
public static class OcrReadingOrder
{
    /// <summary>寻找多行并排正文共享的竖向间隙。只判定歧义，栏数、阅读顺序及跨栏标题由版面模型处理。</summary>
    /// <remarks>
    /// 两处偶然断开的标题或公式不足以证明存在多栏。至少三行有共同空隙才值得加载版面模型。
    /// 行宽用实际像素与行高比较，避免横拍和竖拍的归一化坐标比例不同。短编号、项目符号不独立成栏。
    /// 此判断不依赖语言、字面内容和文字置信度，高置信度只说明行内文字可靠。
    /// </remarks>
    public static bool HasParallelText(IReadOnlyList<OcrLinePayload> lines, int width, int height)
    {
        const int minimumRows = 3;
        if (lines.Count < minimumRows * 2 || width <= 0 || height <= 0) return false;
        var boxes = lines.Where(line => !line.IsTable).Select(line => PageBox.From(line.Box))
            .OfType<PageBox>()
            .Where(box => box.Width * width >= 3 * box.Height * height)
            .OrderBy(box => box.Y + box.Height / 2).ToArray();
        if (boxes.Length < minimumRows * 2) return false;

        // 同一行内合并重叠框后再投影空隙，使一行在同一条垂线上最多投一票。
        var edges = new List<(double Position, int Change)>();
        for (var start = 0; start < boxes.Length;)
        {
            var center = boxes[start].Y + boxes[start].Height / 2;
            var end = start + 1;
            while (end < boxes.Length && boxes[end].Y <= center) end++;
            if (end - start >= 2)
            {
                var row = boxes.AsSpan(start, end - start);
                row.Sort(static (a, b) => a.X.CompareTo(b.X));
                var right = row[0].X + row[0].Width;
                foreach (var box in row[1..])
                {
                    if (box.X > right)
                    {
                        edges.Add((right, 1));
                        edges.Add((box.X, -1));
                    }
                    right = Math.Max(right, box.X + box.Width);
                }
            }
            start = end;
        }
        // 元组排序使同一点先结束后开始，只有实际宽度大于零的公共空隙才算数。
        edges.Sort();
        var rows = 0;
        foreach (var edge in edges)
            if ((rows += edge.Change) >= minimumRows) return true;
        return false;
    }
}
