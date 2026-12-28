using System.Security.Cryptography;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.Infrastructure.Ingest;

public sealed partial class FileSystemIngestService
{
    public bool SupportsAudioClips => LinuxMediaDecoder.Available;

    /// <inheritdoc />
    public async Task<byte[]> ReadAudioClipAsync(SourceAudioClip clip, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!SupportsAudioClips) throw new PlatformNotSupportedException();
        var source = await _repository.LoadSourceAsync(clip.CourseId, clip.SourceId, cancellationToken).ConfigureAwait(false);
        if (source?.Original is not { } file || source.Pages.FirstOrDefault(p => p.PageNumber == clip.PageNumber) is not { } page ||
            SourceAudioClip.FromPage(clip.CourseId, source, page) != clip)
            throw new InvalidDataException("原件或时间片已变化。");

        var path = PathSandbox.ResolveSafePath(_repository.GetCourseDirectory(clip.CourseId),
            SourceOriginalStore.RelativePath(clip.SourceId, file, source.SourceKind));
        // 同一文件句柄上复核原始字节并读取，避免哈希通过后路径被换成其他文件。
        await using var media = File.OpenRead(path);
        var bytes = await SHA256.HashDataAsync(media, cancellationToken).ConfigureAwait(false);
        if (file.Sha256 != $"sha256:{Convert.ToHexStringLower(bytes)}") throw new SourceOriginalChangedException(clip.SourceId);
        media.Position = 0;
        return await LinuxMediaDecoder.DecodeClipAsync(media, file.Extension, clip, cancellationToken).ConfigureAwait(false);
    }
}
