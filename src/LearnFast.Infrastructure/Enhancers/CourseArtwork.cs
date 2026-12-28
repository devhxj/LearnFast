using System.Security.Cryptography;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Persistence;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;

namespace LearnFast.Infrastructure.Enhancers;

/// <summary>受限的本地装饰图。用户选择后才能保存到课包，不能作为资料、引用或教学图形。</summary>
/// <remarks>在线图片先按像素重编码，去除原始元数据。打开课包时限制文件与像素大小，并核对清单中的摘要。</remarks>
public sealed class CourseArtwork
{
    private const string Prefix = "lf-cover-";
    private const string Suffix = ".png";
    private const int MaxSide = 2048;
    private const int PreviewSide = 512;
    private const int MaxPngBytes = MaxSide * MaxSide * 4 + 1024 * 1024;

    private CourseArtwork(byte[] png, PagePreviewPixels pixels, string digest) => (Png, Preview, Sha256) = (png, pixels, digest);

    public string Sha256 { get; }
    public PagePreviewPixels Preview { get; }
    public ReadOnlyMemory<byte> Png { get; }

    private static string Hash(byte[] png) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(png))}";

    // 与首版同用 assets 下的扁平文件名。只有这个保留命名空间内的图片由 cover_sha256 决定是否分享。
    internal static bool IsCoverFile(string name) => name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) &&
        name.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase) && name.Length == Prefix.Length + 64 + Suffix.Length &&
        !name.AsSpan(Prefix.Length, 64).ContainsAnyExcept("0123456789abcdefABCDEF");

    internal static string RelativePath(string digest)
    {
        if (!CourseValidator.IsCoverDigest(digest)) throw new InvalidDataException("封面摘要无效。");
        return $"assets/{Prefix}{digest[7..]}{Suffix}";
    }

    internal static CourseArtwork Prepare(byte[] encoded, CancellationToken ct)
    {
        var pixels = Decode(encoded, imported: false, preview: false, ct);
        using var output = new MemoryStream();
        ImageCodecs.Encode(pixels.Rgba, pixels.Width, pixels.Height, PixelFormat.Rgba32, ImageFormat.Png, output, stride: pixels.Width * 4);
        ct.ThrowIfCancellationRequested();
        if (output.Length > MaxPngBytes) throw new InvalidDataException("封面过大。");
        var png = output.ToArray();
        if (Math.Max(pixels.Width, pixels.Height) > PreviewSide) pixels = Decode(png, imported: true, preview: true, ct);
        return new(png, pixels, Hash(png));
    }

    private static PagePreviewPixels Decode(byte[] data, bool imported, bool preview, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!ImageCodecs.TryReadInfo(data, out var info) ||
            info.Width is <= 0 or > MaxSide || info.Height is <= 0 or > MaxSide ||
            (imported ? info.Format != ImageFormat.Png : info.Format is not (ImageFormat.Png or ImageFormat.Jpeg or ImageFormat.Webp)))
            throw new InvalidDataException("图片格式或尺寸无效。");
        var scale = 1;
        if (preview) while (Math.Max(info.Width, info.Height) > PreviewSide * scale) scale *= 2;
        var options = new DecodeOptions { ScaleDenominator = scale, ApplyOrientation = !imported };
        var (width, height) = options.GetOutputSize(info);
        var rgba = new byte[checked(width * height * 4)];
        if (!ImageCodecs.TryDecodeInto(data, rgba, width * 4, PixelFormat.Rgba32, options, ct))
            throw new InvalidDataException("无法解码图片。");
        return new(width, height, rgba);
    }

    internal async Task SaveAsync(string courseDirectory, CancellationToken ct)
    {
        var path = PathSandbox.ResolveSafePath(courseDirectory, RelativePath(Sha256));
        if (File.Exists(path) && new FileInfo(path).Length == Png.Length)
        {
            await using var file = File.OpenRead(path);
            var hash = await SHA256.HashDataAsync(file, ct).ConfigureAwait(false);
            if (Sha256 == $"sha256:{Convert.ToHexStringLower(hash)}") return;
        }
        await AtomicJsonStore.WriteBytesAtomicAsync(path, Png, cancellationToken: ct).ConfigureAwait(false);
    }

    internal static async Task<CourseArtwork> ReadAsync(FileStream input, string digest, CancellationToken ct)
    {
        if (input.Length is < 24 or > MaxPngBytes) throw new InvalidDataException("封面文件大小无效。");
        var bytes = new byte[checked((int)input.Length)];
        await input.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        if (Hash(bytes) != digest) throw new InvalidDataException("封面摘要不匹配。");
        return new(bytes, Decode(bytes, imported: true, preview: true, ct), digest);
    }

    /// <summary>本地课程即使封面损坏仍能打开。分享包的严格入口则直接调用 ReadAsync，不能绕过校验。</summary>
    public static async Task<CourseArtwork?> TryLoadAsync(string courseDirectory, string? digest, CancellationToken ct = default)
    {
        if (digest is null) return null;
        try
        {
            var path = PathSandbox.ResolveSafePath(courseDirectory, RelativePath(digest));
            await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            return await ReadAsync(file, digest, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
            or UnauthorizedAccessException or ArgumentException or NotSupportedException or OverflowException)
        {
            return null;
        }
    }
}
