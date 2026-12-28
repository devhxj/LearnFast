using LearnFast.Contracts.Ingest;

namespace LearnFast.Core.Chunking;

/// <summary>读取检查的编辑目标。行号仅在同一轮识别内有效，标注由类型和稳定 ID 共同定位。</summary>
public enum ReviewRegionKind { Line, Formula, Figure, Page }

/// <summary>标识当前页内的选区。正文、文字行、公式和图注各自有独立的写回范围。</summary>
public readonly record struct ReviewRegionKey(ReviewRegionKind Kind, int LineIndex = -1, string? Id = null)
{
    public static ReviewRegionKey WholePage => new(ReviewRegionKind.Page);
}

/// <summary>以页图左上角为原点的非空归一化矩形。仅允许完整位于图内的框用于裁剪。</summary>
public sealed record PageBox
{
    private PageBox(double x, double y, double width, double height) =>
        (X, Y, Width, Height) = (x, y, width, height);

    public double X { get; }
    public double Y { get; }
    public double Width { get; }
    public double Height { get; }

    public static PageBox? From(double[]? box) =>
        box is [var x, var y, var width, var height] && x is >= 0 and < 1 && y is >= 0 and < 1 &&
        width > 0 && height > 0 && x + width <= 1 && y + height <= 1
            ? new(x, y, width, height) : null;
}

/// <summary>从当前页解析出的公式或图注，持有选区坐标的值快照。不能把失效的选区降级为整页请求。</summary>
public sealed class SourceAnnotation
{
    private SourceAnnotation(SourcePagePayload page, ReviewRegionKey key, PageBox box, string? text, string? cropPath)
    {
        Page = page;
        Key = key;
        Box = box;
        Text = text ?? "";
        CropPath = cropPath;
    }

    public SourcePagePayload Page { get; }
    public ReviewRegionKey Key { get; }
    public PageBox Box { get; }
    public string Text { get; }
    public string? CropPath { get; }
    public bool HasImage => !string.IsNullOrWhiteSpace(Page.ImagePath) || !string.IsNullOrWhiteSpace(CropPath);
    public bool HasContext => !string.IsNullOrWhiteSpace(Page.Text) || !string.IsNullOrWhiteSpace(Text);

    public static SourceAnnotation? Resolve(SourcePagePayload page, ReviewRegionKey key)
    {
        if (string.IsNullOrWhiteSpace(key.Id) || key.LineIndex != -1) return null;
        if (key.Kind == ReviewRegionKind.Formula &&
            page.FormulaRegions.FirstOrDefault(f => f.RegionId == key.Id) is { } formula &&
            PageBox.From(formula.Box) is { } formulaBox)
            return new(page, key, formulaBox, formula.Latex, null);
        if (key.Kind == ReviewRegionKind.Figure &&
            page.FigureRegions.FirstOrDefault(f => f.RegionId == key.Id) is { } figure &&
            PageBox.From(figure.Box) is { } figureBox)
            return new(page, key, figureBox, figure.Caption, figure.CropPath);
        return null;
    }
}
