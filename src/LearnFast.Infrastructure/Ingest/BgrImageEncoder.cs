using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>纯托管 SIMD 图像编码辅助（与 PDFium 解耦，桌面与 Android 共用）。</summary>
public static class BgrImageEncoder
{
    /// <summary>将 BGR24 页面位图编码为 PNG 字节写入暂存目录。</summary>
    public static void SaveBgr24AsPng(byte[] bgr24, int width, int height, int stride, string outputPath)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var fs = new FileStream(outputPath, FileMode.Create, FileAccess.Write, FileShare.None);
        ImageCodecs.Encode(bgr24, width, height, PixelFormat.Bgr24, ImageFormat.Png, fs, stride: stride);
    }
}
