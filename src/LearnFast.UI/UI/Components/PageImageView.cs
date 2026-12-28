using AwAUI;
using AwAUI.Graphics;
using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Abstractions;

namespace LearnFast.App.UI.Components;

/// <summary>原页上的一个框。Box 使用与 OCR 相同的左上角归一化坐标，依次是 x、y、宽、高。</summary>
public sealed record PageMark(double[] Box, string Color, bool Dashed = false, bool Selected = false)
{
    public Rect? Bounds(Rect page)
    {
        if (Box is not [var x, var y, var width, var height] ||
            !(x is >= 0 and < 1 && y is >= 0 and < 1 && width is > 0 and <= 1 && height is > 0 and <= 1))
            return null;
        return new Rect(page.X + (float)x * page.Width, page.Y + (float)y * page.Height,
            (float)Math.Min(width, 1 - x) * page.Width, (float)Math.Min(height, 1 - y) * page.Height);
    }
}

/// <summary>读取检查与学习引用的原页画布。图像身份固定到挂载周期内，文字及框选更新不重新解码。</summary>
public sealed partial class PageImageView : Component
{
    public required ISourcePageReader Reader { get; init; }
    public required SourcePageImage Image { get; init; }
    public required ThemePalette Palette { get; init; }
    public IReadOnlyList<PageMark> Marks { get; set; } = [];
    public float Height { get; set; } = 320;
    public Point? FirstCorner { get; set; }
    public Action<Point>? OnPick { get; set; }

    private CancellationTokenSource? _loading;
    private Bitmap? _bitmap;
    private bool _failed;

    protected override void OnMount()
    {
        base.OnMount();
        _loading = new CancellationTokenSource();
        _ = LoadAsync(_loading.Token);
    }

    private async Task LoadAsync(CancellationToken token)
    {
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        PagePreviewPixels? pixels = null;
        try { pixels = await Reader.LoadPreviewAsync(Image, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or ArgumentException or NotSupportedException or OverflowException)
        {
            // 外部课包允许省略原图。即使图片损坏也必须能继续核对正文或摘录。
        }

        if (token.IsCancellationRequested) return;
        dispatcher.Post(() =>
        {
            // 解码完成和派发之间仍可能切页。只在 UI 线程创建及释放位图。
            if (token.IsCancellationRequested || !IsMounted) return;
            _failed = pixels is null;
            if (pixels is not null)
                _bitmap = Bitmap.FromRgbaUnpremultiplied(pixels.Rgba, new PixelSize(pixels.Width, pixels.Height));
            Invalidate();
        });
    }

    protected override void OnUnmount()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        _bitmap?.Dispose();
        _bitmap = null;
        base.OnUnmount();
    }

    /// <summary>绘制和命中测试必须共用同一变换，留白不属于页图。</summary>
    public static Rect Fit(Rect box, int width, int height)
    {
        if (box.Width <= 0 || box.Height <= 0 || width <= 0 || height <= 0) return Rect.Empty;
        var scale = Math.Min(box.Width / width, box.Height / height);
        var w = width * scale;
        var h = height * scale;
        return new Rect(box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
    }

    protected override Node Build()
    {
        if (_bitmap is not { } bitmap)
            return new Text(AppStrings.Get(_failed ? "source.unavailable" : "source.loading"))
            {
                Style = $"font-size: 13px; color: {(_failed ? Palette.Cinnabar : Palette.MutedInk)};"
            };

        var marks = Marks;
        var corner = FirstCorner;
        var pick = OnPick;
        return new DrawingSurface
        {
            AriaLabel = AppStrings.Get("source.preview"),
            Height = Height,
            Style = $"width:100%; flex-shrink:0; background-color:{Palette.Paper}; cursor:{(pick is null ? "default" : "pointer")};",
            PaintVersion = HashCode.Combine(bitmap, marks, Height, corner),
            OnClick = pick is null ? null : ev =>
            {
                if (ev.CurrentTarget is not { } target) return;
                var page = Fit(target.GetBoundingClientRect(), bitmap.Width, bitmap.Height);
                if (!page.Contains(ev.Position) || page.Width <= 0 || page.Height <= 0) return;
                pick(new Point((ev.Position.X - page.X) / page.Width, (ev.Position.Y - page.Y) / page.Height));
            },
            Draw = context =>
            {
                var page = Fit(context.ContentBox, bitmap.Width, bitmap.Height);
                if (page.Width <= 0 || page.Height <= 0) return;
                var drawing = context.DrawingContext;
                drawing.DrawImage(bitmap, page, ImageSampling.Linear, 1);
                foreach (var mark in marks)
                {
                    if (mark.Bounds(page) is not { } rect) continue;
                    var stroke = new Stroke(mark.Selected ? 2.6f : 1.2f, dashes: mark.Dashed ? [5, 3] : null);
                    drawing.StrokeRect(rect, Color.Parse(mark.Color), stroke);
                }
                if (corner is { } start)
                    drawing.FillEllipse(new Rect(page.X + start.X * page.Width - 4, page.Y + start.Y * page.Height - 4, 8, 8),
                        Color.Parse(Palette.Cinnabar));
            }
        };
    }
}
