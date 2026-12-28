using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using Sdcb.SimdPaddleOCR;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Tiny;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Small;
using Sdcb.SimdPaddleOCR.Models.ChineseV6Medium;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>
/// 独占串行化的本地 OCR 推理队列，每次只保留一套文字模型和按需加载的文档模型。
/// </summary>
/// <remarks>
/// 遵循线程约定：OCR 是计算密集任务，通过 <see cref="SemaphoreSlim"/> 串行执行在独占工作队列上，
/// 不与 UI 线程及嵌入推理抢核；图片解码采用纯托管 <c>Sdcb.SimdCodecs</c> 并自动应用手机 EXIF 方向。
/// 模型采用懒加载，未触发 OCR 的资料导入不会产生模型加载开销。
/// </remarks>
public sealed partial class OcrEngineQueue : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PaddleOcrAll? _engine;
    private OcrEngineProfile _profile = new();
    private OcrBackend Backend => _profile.AllowGpu ? OcrBackend.Auto : OcrBackend.Cpu;
    private bool _disposed;

    public async Task<(IReadOnlyList<OcrLinePayload> Lines, int Width, int Height)> RecognizeImageBytesAsync(
        byte[] encodedImageBytes,
        double[]? normalizedCropBox = null,
        CancellationToken cancellationToken = default,
        OcrEngineProfile? profile = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ValidateImage(encodedImageBytes);
        using var decoded = ImageCodecs.Decode(
            encodedImageBytes,
            PixelFormat.Bgr24,
            new DecodeOptions { ApplyOrientation = true });

        var crop = normalizedCropBox is null
            ? new PageImageCrop(decoded.Pixels.ToArray(), decoded.Width, decoded.Height, decoded.Stride, 0, 0)
            : PageImageCrop.FromBgr24(decoded.Pixels, decoded.Width, decoded.Height, decoded.Stride,
                PageBox.From(normalizedCropBox) ?? throw new InvalidDataException("识别框无效。"));
        var lines = await RecognizeBgr24Async(crop.Pixels, crop.Width, crop.Height, crop.Stride, crop.X, crop.Y,
            decoded.Width, decoded.Height, cancellationToken, profile).ConfigureAwait(false);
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
        CancellationToken cancellationToken = default,
        OcrEngineProfile? profile = null)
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
            SelectProfile(profile);
            var engine = await GetEngineAsync(cancellationToken).ConfigureAwait(false);
            var result = engine.Run(bgr24, width, height, stride);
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

    // 只在持有 _gate 时切换。进程内运行器会复用本队列，不允许其他请求看到半套新旧模型。
    private void SelectProfile(OcrEngineProfile? profile)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var next = OcrEngineProfile.Resolve(profile);
        if (_profile == next) return;
        if (_profile.AllowGpu != next.AllowGpu) DisposeDocumentModels();
        _engine?.Dispose();
        _engine = null;
        _profile = next;
    }

    // 调用方已经持有 _gate。初次导入和用户对原图局部重识别共享一次模型加载。
    private async Task<PaddleOcrAll> GetEngineAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_engine is not null) return _engine;
        var bundle = _profile.Model switch
        {
            OcrEngineProfile.Tiny => ChineseV6TinyModels.Default,
            OcrEngineProfile.Medium => ChineseV6MediumModels.Default,
            _ => ChineseV6SmallModels.Default
        };
        _engine = await PaddleOcrAll.LoadAsync(bundle, new PaddleOcrOptions
        {
            SpaceGapRatio = 0.3f,
            Detector = new() { Backend = Backend },
            Classifier = new() { Backend = Backend },
            Recognizer = new() { Backend = Backend }
        }, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return _engine;
    }

    /// <summary>将解码后的 BGR24 像素保存为 PNG（用于把手机照片转为稳定中间页图）。</summary>
    public static void TranscodeToPng(byte[] encodedImageBytes, string outputPath)
    {
        ValidateImage(encodedImageBytes);
        using var decoded = ImageCodecs.Decode(
            encodedImageBytes,
            PixelFormat.Bgr24,
            new DecodeOptions { ApplyOrientation = true });
        BgrImageEncoder.SaveBgr24AsPng(decoded.Pixels.ToArray(), decoded.Width, decoded.Height, decoded.Stride, outputPath);
    }

    internal static void ValidateImage(ReadOnlySpan<byte> bytes)
    {
        if (!ImageCodecs.TryReadInfo(bytes, out var info)) throw new InvalidDataException("无法识别资料图片。");
        FileSystemIngestService.ValidatePageSize(info.Width, info.Height);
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
            DisposeDocumentModels();
            _engine?.Dispose();
            _engine = null;
        }
        finally
        {
            // 等待队列中可能仍有调用方。保留轻量信号量，让其拿到锁并观察已释放状态。
            _gate.Release();
        }
    }
}
