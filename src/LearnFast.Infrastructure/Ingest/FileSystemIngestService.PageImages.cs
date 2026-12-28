using System.Buffers.Binary;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>读取已落盘的页图和引用。外部课程包中的路径与图片头也必须重新校验。</summary>
public sealed partial class FileSystemIngestService
{
    // 连同长边和总像素一起限制，防止压缩后很小的 PNG 在解码或构造行缓冲时耗尽内存。
    private const int MaxPageSide = 16_384;
    private const long MaxPagePixels = 64L * 1024 * 1024;
    private const int MaxPreviewSide = 2048;

    private string ResolvePageImage(SourcePageImage image) =>
        PathSandbox.ResolveSafePath(_repository.GetCourseDirectory(image.CourseId),
            RelativePageImage(image.SourceId, image.ImagePath, image.IsCrop));

    /// <summary>课包交换和清理读取草稿只处理清单引用的页图与裁剪图。同一图可供多个标注使用。</summary>
    internal static IEnumerable<string> ReferencedImages(SourceManifestPayload source)
    {
        var images = new HashSet<string>(StringComparer.Ordinal);
        foreach (var page in source.Pages)
        {
            if (page.ImagePath is { } image) images.Add(RelativePageImage(source.SourceId, image));
            foreach (var figure in page.FigureRegions)
                if (figure.CropPath is { } crop) images.Add(RelativePageImage(source.SourceId, crop, crop: true));
        }
        return images.Order(StringComparer.Ordinal);
    }

    /// <summary>预览、区域识别和课包交换共用同一组受支持的图像路径。</summary>
    internal static string RelativePageImage(string sourceId, string path, bool crop = false)
    {
        PathSandbox.ValidateSafeIdentifier(sourceId, nameof(sourceId));
        if (path.Split('/') is not [var folder, var name] || folder != (crop ? "crops" : "pages") ||
            !name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("仅支持资料页目录内的 PNG 图像。");
        PathSandbox.ValidateSafeIdentifier(name, nameof(path));
        return $"sources/{sourceId}/{folder}/{name}";
    }

    internal static void ValidatePageHeader(FileStream stream)
    {
        if (stream.Length is < 24 or > MaxStagedImageBytes)
            throw new InvalidDataException("资料页图大小超出允许范围。");
        Span<byte> header = stackalloc byte[24];
        stream.ReadExactly(header);
        if (!header[..8].SequenceEqual(PngSignature) || BinaryPrimitives.ReadInt32BigEndian(header[8..]) != 13 ||
            !header[12..16].SequenceEqual("IHDR"u8))
            throw new InvalidDataException("资料页图 PNG 文件头无效。");
        ValidatePageSize(BinaryPrimitives.ReadInt32BigEndian(header[16..]), BinaryPrimitives.ReadInt32BigEndian(header[20..]));
        stream.Position = 0;
    }

    internal static void ValidatePageSize(int width, int height)
    {
        if (width is <= 0 or > MaxPageSide || height is <= 0 or > MaxPageSide || (long)width * height > MaxPagePixels)
            throw new InvalidDataException("资料页图像素超出允许范围。");
    }

    /// <summary>读取经大小和文件头校验的课程包页图，供本地预览或用户明确选择的视觉识别使用。</summary>
    public async Task<byte[]> ReadPagePngAsync(SourcePageImage image, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var stream = new FileStream(ResolvePageImage(image), FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        ValidatePageHeader(stream);
        var data = new byte[checked((int)stream.Length)];
        await stream.ReadExactlyAsync(data, cancellationToken).ConfigureAwait(false);
        return data;
    }

    /// <summary>视觉模型只能收到选区像素。无整页图的 Office 图示使用单独的位图，任何裁剪失败都中止请求。</summary>
    public Task<byte[]> ReadAnnotationPngAsync(string courseId, string sourceId, SourceAnnotation annotation,
        CancellationToken cancellationToken = default) => Task.Run(async () =>
    {
        var image = annotation.Page.ImagePath is { Length: > 0 } path
            ? new SourcePageImage(courseId, sourceId, path)
            : new SourcePageImage(courseId, sourceId, annotation.CropPath ?? throw new InvalidDataException(), IsCrop: true);
        var png = await ReadPagePngAsync(image, cancellationToken).ConfigureAwait(false);
        using var decoded = ImageCodecs.Decode(png, PixelFormat.Bgr24, new DecodeOptions { ApplyOrientation = false }, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        var crop = PageImageCrop.FromBgr24(decoded.Pixels, decoded.Width, decoded.Height, decoded.Stride, annotation.Box);
        // 每次重新编码，原图的文本块、元数据及尾部数据不能进入出站请求。
        using var output = new MemoryStream();
        ImageCodecs.Encode(crop.Pixels, crop.Width, crop.Height, PixelFormat.Bgr24, ImageFormat.Png, output, stride: crop.Stride);
        cancellationToken.ThrowIfCancellationRequested();
        if (output.Length > MaxStagedImageBytes) throw new InvalidDataException("图像太大。");
        return output.ToArray();
    }, cancellationToken);

    /// <inheritdoc />
    public Task<PagePreviewPixels> LoadPreviewAsync(SourcePageImage image, CancellationToken cancellationToken = default) =>
        Task.Run(async () =>
        {
            var bytes = await ReadPagePngAsync(image, cancellationToken).ConfigureAwait(false);
            if (!ImageCodecs.TryReadInfo(bytes, out var info))
                throw new InvalidDataException("无法识别资料页图。");
            ValidatePageSize(info.Width, info.Height);
            var denominator = 1;
            while (Math.Max(info.Width, info.Height) > MaxPreviewSide * denominator) denominator *= 2;
            // 存档页图在导入时已应用 EXIF 方向。再次旋转会导致文字框与图像位置不一致。
            var options = new DecodeOptions { ScaleDenominator = denominator, ApplyOrientation = false };
            var (width, height) = options.GetOutputSize(info);
            var pixels = new byte[checked(width * height * 4)];
            if (!ImageCodecs.TryDecodeInto(bytes, pixels, width * 4, PixelFormat.Rgba32, options, cancellationToken))
                throw new InvalidDataException("资料页图解码失败。");
            return new PagePreviewPixels(width, height, pixels);
        }, cancellationToken);

    /// <inheritdoc />
    public async Task<SourceEvidence?> ResolveCitationAsync(string courseId, CitationPayload citation,
        CancellationToken cancellationToken = default)
    {
        var source = await _repository.LoadSourceAsync(courseId, citation.SourceId, cancellationToken).ConfigureAwait(false);
        if (source is null || source.SourceId != citation.SourceId) return null;
        var match = SourceEvidence.Resolve(source, citation.Locator, excerpt: citation.Quote, cancellationToken: cancellationToken);
        if (match is not null || citation.Locator.Kind != "page" || citation.Locator.Page is not { } page ||
            string.IsNullOrWhiteSpace(citation.Quote)) return match;

        // v0.1.0 的预打包路径可能把时间片和幻灯片保存为普通页。只有原页号与摘录都符合才打开旧引用。
        return SourceEvidence.ConfirmedPages(source, cancellationToken).FirstOrDefault(e => e.Page.PageNumber == page &&
            e.Locator.Kind != "page" && e.Text.Contains(citation.Quote, StringComparison.Ordinal));
    }
}
