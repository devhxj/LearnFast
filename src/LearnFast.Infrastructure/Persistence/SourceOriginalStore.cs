using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>确认时原件已不可用，调用方应保留校对结果并返回读取检查。</summary>
public sealed class SourceOriginalChangedException(string sourceId) : IOException("资料原件已变化或不可用。")
{
    public string SourceId { get; } = sourceId;
}

/// <summary>在课程沙箱内按内容保存原件。解码器和识别器读取刚复制的快照，避免哈希和实际读取的文件不同。</summary>
/// <remarks>文件名完全由已验证的类型和摘要构造，不使用导入时的原始路径。
/// 保存时先提交不可变的原件，再原子更新 source.json，旧清单及备份仍能解析之前的原件。</remarks>
internal sealed class SourceOriginalStore
{
    private const int BlockSize = 128 * 1024;
    private readonly record struct FileStamp(long Length, DateTime LastWrite, DateTime Creation);
    private readonly ConcurrentDictionary<string, FileStamp> _verified = new(StringComparer.Ordinal);

    internal sealed class StagedFile(string temporaryPath, string destination, SourceOriginalPayload reference) : IDisposable
    {
        public string FilePath => temporaryPath;
        public SourceOriginalPayload Reference => reference;

        public void Commit() => File.Move(temporaryPath, destination, overwrite: true);

        public void Dispose()
        {
            try { File.Delete(temporaryPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 未提交文件没有清单引用，后续导出和读取都不会使用它。
            }
        }
    }

    public static string RelativePath(string sourceId, SourceOriginalPayload file, string kind)
    {
        PathSandbox.ValidateSafeIdentifier(sourceId, nameof(sourceId));
        if (!SourceFileFormats.Matches(file.Extension, kind) || file.Sha256 is not { Length: 71 } digest ||
            !digest.StartsWith("sha256:", StringComparison.Ordinal) || digest.AsSpan(7).ContainsAnyExcept("0123456789abcdef"))
            throw new InvalidDataException("原件格式或摘要无效。");
        return $"sources/{sourceId}/raw/{digest[7..]}.{file.Extension}";
    }

    public static IEnumerable<(string RelativePath, SourceOriginalPayload File)> Files(SourceManifestPayload source)
    {
        if (source.Original is { } raw)
        {
            if (source.RawSha256 != raw.Sha256) throw new InvalidDataException("原件与资料摘要不一致。");
            yield return (RelativePath(source.SourceId, raw, source.SourceKind), raw);
        }
        if (source.CompanionSubtitle is { } subtitle)
        {
            if (source.SourceKind != Kinds.Audio || source.Original is null)
                throw new InvalidDataException("伴随字幕缺少对应的媒体原件。");
            yield return (RelativePath(source.SourceId, subtitle, Kinds.Subtitle), subtitle);
        }
    }

    public static async Task<StagedFile> StageAsync(string courseDir, string sourceId, string inputPath, string kind,
        CancellationToken cancellationToken)
    {
        PathSandbox.ValidateSafeIdentifier(sourceId, nameof(sourceId));
        var extension = SourceFileFormats.Extension(inputPath);
        if (!SourceFileFormats.Matches(extension, kind)) throw new InvalidDataException("资料类型与文件格式不符。");
        var temp = PathSandbox.ResolveSafePath(courseDir, $"sources/{sourceId}/raw/{Guid.NewGuid():N}.tmp.{extension}");
        Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
        await using var input = new FileStream(inputPath, FileMode.Open, FileAccess.Read, FileShare.Read,
            BlockSize, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var rented = ArrayPool<byte>.Shared.Rent(BlockSize);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, BlockSize, true))
            {
                int count;
                while ((count = await input.ReadAsync(rented.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
                {
                    hash.AppendData(rented.AsSpan(0, count));
                    await output.WriteAsync(rented.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                }
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            var file = new SourceOriginalPayload(extension, $"sha256:{Convert.ToHexStringLower(hash.GetHashAndReset())}");
            return new(temp, PathSandbox.ResolveSafePath(courseDir, RelativePath(sourceId, file, kind)), file);
        }
        catch
        {
            try { File.Delete(temp); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 保留复制失败或取消的原始异常。 */ }
            throw;
        }
        finally { ArrayPool<byte>.Shared.Return(rented, clearArray: true); }
    }

    /// <summary>大文件在同一仓储会话中按路径、长度和时间戳缓存。批准、导出、播放时须重新校验字节。</summary>
    public async Task<bool> MatchesAsync(string courseDir, SourceManifestPayload source, bool force, CancellationToken ct)
    {
        try
        {
            foreach (var (relative, file) in Files(source))
            {
                ct.ThrowIfCancellationRequested();
                var path = PathSandbox.ResolveSafePath(courseDir, relative);
                var info = new FileInfo(path);
                if (!info.Exists) return false;
                var before = Stamp(info);
                var large = before.Length >= 2 * 1024 * 1024;
                if (!force && large && _verified.TryGetValue(path, out var known) && known == before) continue;
                await using var stream = File.OpenRead(path);
                var digest = await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false);
                info.Refresh();
                if (!info.Exists || Stamp(info) != before || file.Sha256 != $"sha256:{Convert.ToHexStringLower(digest)}")
                {
                    _verified.TryRemove(path, out _);
                    return false;
                }
                if (large)
                {
                    if (_verified.Count >= 256) _verified.Clear();
                    _verified[path] = before;
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or InvalidDataException or InvalidOperationException)
        {
            // 已确认文字仍可供人工恢复，但不能从缺失、损坏或越界的原件自动恢复确认。
            return false;
        }

        static FileStamp Stamp(FileInfo info) => new(info.Length, info.LastWriteTimeUtc, info.CreationTimeUtc);
    }
}
