using AwAUI.Graphics;
using LearnFast.Infrastructure.Ingest;

namespace LearnFast.IntegrationTests;

/// <summary>保留 G4 截图，动画使用与平台字体无关的纯图形帧做回归。</summary>
internal static class VisualEvidence
{
    private static string Root => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../.."));

    public static void Capture(Bitmap image, string name, bool compare = false)
    {
        var output = Path.Combine(Root, "artifacts", "screens", name + ".png");
        var rgba = image.ToRgbaUnpremultiplied();
        var bgr = new byte[image.Width * image.Height * 3];
        for (var i = 0; i < bgr.Length / 3; i++)
        {
            bgr[i * 3] = rgba[i * 4 + 2];
            bgr[i * 3 + 1] = rgba[i * 4 + 1];
            bgr[i * 3 + 2] = rgba[i * 4];
        }
        BgrImageEncoder.SaveBgr24AsPng(bgr, image.Width, image.Height, image.Width * 3, output);
        if (!compare) return;
        var reference = Path.Combine(Root, "tests", "Fixtures", name + ".png");
        using var decoded = Sdcb.SimdCodecs.ImageCodecs.Decode(File.ReadAllBytes(reference), Sdcb.SimdCodecs.Abstractions.PixelFormat.Bgr24);
        Xunit.Assert.Equal(image.Width, decoded.Width);
        Xunit.Assert.Equal(image.Height, decoded.Height);
        for (var y = 0; y < image.Height; y++)
            Xunit.Assert.True(decoded.Pixels.Slice(y * decoded.Stride, image.Width * 3).SequenceEqual(bgr.AsSpan(y * image.Width * 3, image.Width * 3)), $"{name}, y={y}");
    }
}
