using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Svg;
using AwAUI.UI;

namespace LearnFast.App.UI.Illustrations;

public sealed partial class WatercolorAtmosphereBackdrop
{
    // 纸面只有低频色带。长边采样 512 点，最多占 1 MiB，避免在每帧对全屏做双线性过滤。
    // 文字、插画和课件单独绘制，不随纸面缩放。
    private const int PaperSamples = 512;
    private const int MaxPaperBands = 128;
    private readonly Dictionary<Func<string>, BitmapRenderTarget> _illustrations = [];
    private SoftwareRenderBackend? _renderer;
    private BitmapRenderTarget? _paper;

    private BitmapRenderTarget CreateTarget(PixelSize size)
    {
        _renderer ??= new SoftwareRenderBackend();
        return (BitmapRenderTarget)_renderer.CreateOffscreenTarget(size, 1);
    }

    /// <summary>把会旋转的细枝和复合渐变预绘到透明图层，之后只改变图层的位置、角度和透明度。</summary>
    private DrawingSurface CachedIllustration(Func<string> factory, SvgDocument document) => new()
    {
        Width = document.ViewBox.Width,
        Height = document.ViewBox.Height,
        ClipToBounds = false,
        Draw = context =>
        {
            var box = context.ContentBox;
            // 内置背景插画固定逻辑尺寸。只在跨屏缩放时重采样，2× 封顶，防止装饰占用随 DPI 无界增长。
            var scale = Math.Min(2, context.Scale);
            var size = new PixelSize(Math.Max(1, (int)MathF.Round(box.Width * scale)),
                Math.Max(1, (int)MathF.Round(box.Height * scale)));
            if (!_illustrations.TryGetValue(factory, out var target) || target.PixelSize != size)
            {
                if (target is null) _illustrations[factory] = target = CreateTarget(size);
                else target.Resize(size, 1);
                var area = new Rect(0, 0, size.Width, size.Height);
                target.Render(document.ToDisplayList(area, new SvgRenderOptions()), new RenderOptions(Color.Transparent));
            }
            context.DrawingContext.DrawImage(target.Bitmap, box, ImageSampling.Linear, 1);
        }
    };

    private Div BuildPaper() => new()
    {
        Style = "position:absolute; top:0; left:0; right:0; bottom:0; pointer-events:none; overflow:hidden; z-index:0;",
        Children =
        {
            new DrawingSurface
            {
                Style = "position:absolute; top:0; left:0; width:100%; height:100%; pointer-events:none;",
                Draw = DrawPaper,
                PaintVersion = Palette.IsDark ? 1 : 0
            }
        }
    };

    protected override void OnUnmount()
    {
        // 显示列表持有离屏目标的位图。必须保留到本组件卸载，不能在 Draw 返回时释放。
        _paper?.Dispose();
        _paper = null;
        foreach (var target in _illustrations.Values) target.Dispose();
        _illustrations.Clear();
        _renderer?.Dispose();
        _renderer = null;
        base.OnUnmount();
    }

    private void DrawPaper(DrawingSurfacePaintContext context)
    {
        var box = context.ContentBox;
        if (box.Width <= 0 || box.Height <= 0) return;
        var scale = PaperSamples / MathF.Max(box.Width, box.Height);
        var size = new PixelSize(Math.Max(1, (int)MathF.Round(box.Width * scale)),
            Math.Max(1, (int)MathF.Round(box.Height * scale)));
        // Palette 为 init 属性，换主题会重新挂载。滚动或按同一比例缩放时复用已有纹理。
        if (_paper?.PixelSize != size)
        {
            if (_paper is null) _paper = CreateTarget(size);
            else _paper.Resize(size, 1);
            _paper.Render(PaintWash(size, Palette.IsDark), new RenderOptions(Color.Parse(Palette.Paper)));
        }
        if (SoftwareMode) DrawPaperBands(context, _paper.Bitmap);
        else context.DrawingContext.DrawImage(_paper.Bitmap, box, ImageSampling.Nearest, 1);
    }

    /// <summary>软件模式下按行填色，免去滚动时对整张高分屏逐像素缩放。插画仍以独立图层绘制。</summary>
    private static void DrawPaperBands(DrawingSurfacePaintContext context, Bitmap paper)
    {
        var box = context.ContentBox;
        var count = Math.Min(MaxPaperBands, paper.Height);
        var top = box.Top;
        for (var i = 0; i < count; i++)
        {
            // 两个半幅各取中心色。色带共用对齐到物理像素的边界，防止分数缩放下透出背景。
            var row = (2 * i + 1) * paper.Height / (2 * count);
            var color = Color.Lerp(paper.GetPixel(paper.Width / 4, row), paper.GetPixel(3 * paper.Width / 4, row), .5f);
            var bottom = i == count - 1 ? box.Bottom
                : box.Top + MathF.Round(box.Height * (i + 1) * context.Scale / count) / context.Scale;
            if (bottom > top) context.DrawingContext.FillRect(new Rect(box.Left, top, box.Width, bottom - top), color);
            top = bottom;
        }
    }

    /// <summary>先画纵向底色，再从远到近叠加径向水彩。圆形渐变的百分比按圆心至最远角的距离换算。</summary>
    private static DisplayList PaintWash(PixelSize size, bool dark)
    {
        using var dc = new DrawingContext();
        var area = new Rect(0, 0, size.Width, size.Height);
        GradientStop[] stops = dark
            ? [new(0, Color.Parse("#0F1A2C")), new(.36f, Color.Parse("#162438")),
               new(.70f, Color.Parse("#142032")), new(1, Color.Parse("#111A27"))]
            : [new(0, Color.Parse("#DCF1F0")), new(.17f, Color.Parse("#F2F6F1")),
               new(.46f, Color.Parse("#FAF7EE")), new(.78f, Color.Parse("#F5F2E7")), new(1, Color.Parse("#EAEFE9"))];
        dc.FillRect(area, new Paint(new LinearGradientBrush(new(0, 0), new(0, area.Height), stops.AsSpan())));
        if (dark)
        {
            Wash(.22f, .16f, .52f, Color.FromRgb(62, 114, 162), .30f);
            Wash(.76f, .74f, .36f, Color.FromRgb(244, 198, 98), .14f);
        }
        else
        {
            Wash(.46f, .92f, .50f, Color.FromRgb(78, 152, 184), .20f);
            Wash(.78f, .12f, .46f, Color.FromRgb(124, 196, 224), .24f);
            Wash(.22f, .10f, .44f, Color.FromRgb(92, 198, 206), .26f);
        }
        return dc.Finish();

        void Wash(float x, float y, float extent, Color color, float opacity)
        {
            var center = new Point(x * area.Width, y * area.Height);
            var dx = Math.Max(center.X, area.Width - center.X);
            var dy = Math.Max(center.Y, area.Height - center.Y);
            var radius = MathF.Sqrt(dx * dx + dy * dy) * extent;
            ReadOnlySpan<GradientStop> colors = [new(0, color.WithAlpha(opacity)), new(1, color.WithAlpha(0))];
            dc.FillRect(area, new Paint(new RadialGradientBrush(center, radius, colors)));
        }
    }
}
