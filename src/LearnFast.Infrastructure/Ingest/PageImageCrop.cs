using LearnFast.Core.Chunking;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>位置以归档页图为准。OCR、图示存档和用户主动发送的视觉选区共用同一裁剪。</summary>
internal readonly record struct PageImageCrop(byte[] Pixels, int Width, int Height, int Stride, int X, int Y)
{
    public static PageImageCrop FromBgr24(ReadOnlySpan<byte> source, int width, int height, int stride, PageBox box)
    {
        var x = (int)Math.Floor(Snap(box.X * width));
        var y = (int)Math.Floor(Snap(box.Y * height));
        var right = (int)Math.Ceiling(Snap((box.X + box.Width) * width));
        var bottom = (int)Math.Ceiling(Snap((box.Y + box.Height) * height));
        if (right <= x || bottom <= y || right > width || bottom > height) throw new InvalidDataException();
        // 行尾必须紧贴下一行，保留原始 stride 或直接传切片会夹带框外像素。
        var rowBytes = checked((right - x) * 3);
        var pixels = new byte[checked(rowBytes * (bottom - y))];
        for (var row = y; row < bottom; row++)
            source.Slice(row * stride + x * 3, rowBytes).CopyTo(pixels.AsSpan((row - y) * rowBytes));
        return new(pixels, right - x, bottom - y, rowBytes, x, y);
    }

    // 归一化、端点相加和缩放都可能产生浮点误差。例如 (0.1 + 0.2) × 10 略大于 3。
    // 仅吸附相差几个浮点刻度的整数边界，以免向外取整多发送一行或一列相邻文字。
    private static double Snap(double coordinate)
    {
        var nearest = Math.Round(coordinate);
        return Math.Abs(coordinate - nearest) <= 4 * (Math.BitIncrement(coordinate) - coordinate) ? nearest : coordinate;
    }
}
