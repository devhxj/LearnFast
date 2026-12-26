using LearnFast.Contracts.Ingest;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Small;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>
/// 独占串行化 OCR 推理工作队列（<c>Sdcb.SimdPaddleOCR 3.0.0</c> + <c>ChineseV6Small</c>）。
/// </summary>
/// <remarks>
/// 遵循线程约定：OCR 是计算密集任务，通过 <see cref="SemaphoreSlim"/> 串行执行在独占工作队列上，
/// 不与 UI 线程及嵌入推理抢核；图片解码采用纯托管 <c>Sdcb.SimdCodecs</c> 并自动应用手机 EXIF 方向。
/// 模型采用懒加载，未触发 OCR 的资料导入不会产生模型加载开销。
/// </remarks>
public sealed class OcrEngineQueue : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PaddleOcrAll? _engine;
    private bool _disposed;

    public async Task<(IReadOnlyList<OcrLinePayload> Lines, int Width, int Height)> RecognizeImageBytesAsync(
        byte[] encodedImageBytes,
        double[]? normalizedCropBox = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var decoded = ImageCodecs.Decode(
            encodedImageBytes,
            PixelFormat.Bgr24,
            new DecodeOptions { ApplyOrientation = true });

        var (pixels, w, h, stride, offX, offY, srcW, srcH) = PrepareCrop(decoded.Pixels, decoded.Width, decoded.Height, decoded.Stride, normalizedCropBox);
        var lines = await RecognizeBgr24Async(pixels, w, h, stride, offX, offY, srcW, srcH, cancellationToken).ConfigureAwait(false);
        return (lines, decoded.Width, decoded.Height);
    }

    public async Task<IReadOnlyList<OcrLinePayload>> RecognizeBgr24Async(
        byte[] bgr24,
        int width,
        int height,
        int stride,
        int offsetX = 0,
        int offsetY = 0,
        int fullWidth = 0,
        int fullHeight = 0,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (width <= 0 || height <= 0 || bgr24.Length == 0)
        {
            return [];
        }

        var normW = Math.Max(1, fullWidth > 0 ? fullWidth : width);
        var normH = Math.Max(1, fullHeight > 0 ? fullHeight : height);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_engine is null)
            {
                var options = new PaddleOcrOptions
                {
                    // 补回中英文/数字间常见空格，减少 OCR 粘连。
                    SpaceGapRatio = 0.3f
                };
                _engine = await PaddleOcrAll.LoadAsync(ChineseV6SmallModels.Default, options).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var result = _engine.Run(bgr24, width, height, stride);
            if (result.Lines is not { Length: > 0 } detectedLines)
            {
                return [];
            }

            var output = new List<OcrLinePayload>(detectedLines.Length);
            foreach (var line in detectedLines)
            {
                if (string.IsNullOrWhiteSpace(line.Text))
                {
                    continue;
                }

                var box = NormalizeLineBox(line.Box, offsetX, offsetY, normW, normH);
                output.Add(new OcrLinePayload(line.Text.Trim(), box, Math.Clamp(line.RecognitionScore, 0.0, 1.0)));
            }

            return output;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>将解码后的 BGR24 像素保存为 PNG（用于把手机照片转为稳定中间页图）。</summary>
    public static void TranscodeToPng(byte[] encodedImageBytes, string outputPath)
    {
        using var decoded = ImageCodecs.Decode(
            encodedImageBytes,
            PixelFormat.Bgr24,
            new DecodeOptions { ApplyOrientation = true });
        BgrImageEncoder.SaveBgr24AsPng(decoded.Pixels.ToArray(), decoded.Width, decoded.Height, decoded.Stride, outputPath);
    }

    private static (byte[] Pixels, int Width, int Height, int Stride, int OffsetX, int OffsetY, int FullW, int FullH) PrepareCrop(
        ReadOnlySpan<byte> src,
        int srcW,
        int srcH,
        int srcStride,
        double[]? normalizedBox)
    {
        if (normalizedBox is not { Length: 4 })
        {
            return (src.ToArray(), srcW, srcH, srcStride, 0, 0, srcW, srcH);
        }

        var x0 = Math.Clamp((int)Math.Floor(normalizedBox[0] * srcW), 0, Math.Max(0, srcW - 1));
        var y0 = Math.Clamp((int)Math.Floor(normalizedBox[1] * srcH), 0, Math.Max(0, srcH - 1));
        var cw = Math.Clamp((int)Math.Ceiling(normalizedBox[2] * srcW), 1, srcW - x0);
        var ch = Math.Clamp((int)Math.Ceiling(normalizedBox[3] * srcH), 1, srcH - y0);

        var dstStride = cw * 3;
        var dst = new byte[dstStride * ch];
        for (var y = 0; y < ch; y++)
        {
            var srcRowOff = (y0 + y) * srcStride + x0 * 3;
            src.Slice(srcRowOff, dstStride).CopyTo(dst.AsSpan(y * dstStride, dstStride));
        }

        return (dst, cw, ch, dstStride, x0, y0, srcW, srcH);
    }

    private static double[] NormalizeLineBox(PaddleOcrDetectionBox quad, int offX, int offY, int normW, int normH)
    {
        var minX = Math.Min(Math.Min(quad.X1, quad.X2), Math.Min(quad.X3, quad.X4)) + offX;
        var minY = Math.Min(Math.Min(quad.Y1, quad.Y2), Math.Min(quad.Y3, quad.Y4)) + offY;
        var maxX = Math.Max(Math.Max(quad.X1, quad.X2), Math.Max(quad.X3, quad.X4)) + offX;
        var maxY = Math.Max(Math.Max(quad.Y1, quad.Y2), Math.Max(quad.Y3, quad.Y4)) + offY;

        var x = Math.Clamp((double)minX / normW, 0.0, 1.0);
        var y = Math.Clamp((double)minY / normH, 0.0, 1.0);
        var w = Math.Clamp((double)(maxX - minX) / normW, 0.0, 1.0 - x);
        var h = Math.Clamp((double)(maxY - minY) / normH, 0.0, 1.0 - y);
        return [x, y, w, h];
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        // 先获取推理信号量再释放底层原生 OCR 引擎，避免与进行中的 RecognizeBgr24Async 发生竞态释放。
        _gate.Wait();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _engine?.Dispose();
            _engine = null;
        }
        finally
        {
            _gate.Release();
            _gate.Dispose();
        }
    }
}
