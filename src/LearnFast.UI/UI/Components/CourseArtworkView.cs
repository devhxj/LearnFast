using AwAUI;
using AwAUI.Graphics;
using AwAUI.UI;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Abstractions;

namespace LearnFast.App.UI.Components;

/// <summary>课程装饰图只持有预先缩小的像素。由像素标识挂载周期，翻页和影片逐帧更新不重建位图。</summary>
public sealed partial class CourseArtworkView : Component
{
    public required PagePreviewPixels Pixels { get; init; }
    public required int Width { get; set; }
    public required int Height { get; set; }
    public float Opacity { get; set; } = 1;
    private Bitmap? _bitmap;

    public static Node Cover(ThemePalette palette, PagePreviewPixels? pixels, int size) =>
        pixels is null ? WatercolorIllustrations.CourseCoverArt(palette, size) :
            new CourseArtworkView { Key = pixels, Pixels = pixels, Width = size, Height = size };

    protected override void OnMount()
    {
        base.OnMount();
        _bitmap = Bitmap.FromRgbaUnpremultiplied(Pixels.Rgba, new PixelSize(Pixels.Width, Pixels.Height));
    }

    protected override void OnUnmount()
    {
        _bitmap?.Dispose();
        _bitmap = null;
        base.OnUnmount();
    }

    protected override Node Build()
    {
        var bitmap = _bitmap;
        var opacity = Opacity;
        return new DrawingSurface
        {
            AriaLabel = AppStrings.Get("cover.title"),
            Height = Height,
            Style = $"width:{Width}px; max-width:100%; flex-shrink:0;",
            PaintVersion = HashCode.Combine(bitmap, Width, Height, opacity),
            Draw = context =>
            {
                if (bitmap is null) return;
                var page = PageImageView.Fit(context.ContentBox, bitmap.Width, bitmap.Height);
                if (page.Width > 0 && page.Height > 0)
                    context.DrawingContext.DrawImage(bitmap, page, ImageSampling.Linear, opacity);
            }
        };
    }
}
