using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Serialization;
using Entry = LearnFast.Infrastructure.Persistence.LearningDataInventory.Entry;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>校验清单使用原始字节的 SHA-256。路径都相对于备份或新数据根，不携带本机的绝对路径。</summary>
public sealed record LearningDataManifest(int SchemaVersion, IReadOnlyList<LearningDataFile> Files);

/// <summary>单个文件在未压缩状态下的校验信息。</summary>
public sealed record LearningDataFile(string Path, long Bytes, string Sha256);

/// <summary>仅统计已复制并回读校验成功的文件，全部复制完毕后仍需切换配置指针。</summary>
public readonly record struct MigrationProgress(int Completed, int Total);

/// <summary>一次删除确认对应一个运行时、一批文件和它们的内容。预览后再写入的数据不会被旧确认删除。</summary>
public sealed class LearningDataDeletion
{
    internal LearningDataDeletion(LearningDataStore owner, Entry[] entries, LearningDataManifest snapshot)
    {
        Owner = owner;
        Entries = entries;
        Snapshot = snapshot;
    }

    internal LearningDataStore Owner { get; }
    internal Entry[] Entries { get; }
    internal LearningDataManifest Snapshot { get; }
    public int FileCount => Entries.Length;
    public long Bytes => Entries.Sum(item => item.Size);
}

/// <summary>数据目录事务。宿主在操作期间暂停工作区写入，完成迁移或清空后重新创建工作区。</summary>
/// <remarks>备份和迁移逐文件流式处理并回读。迁移的提交点是配置指针原子替换，提交前取消始终继续使用旧目录。</remarks>
public sealed partial class LearningDataStore(string dataDirectory, string configDirectory, ExportFileStore exports)
{
    private const int ManifestVersion = 1;
    private readonly string _root = StoragePaths.PhysicalDirectory(dataDirectory);
    private readonly string _config = StoragePaths.PhysicalDirectory(configDirectory);
    private readonly SemaphoreSlim _operations = new(1, 1);
    private bool _retired;

    /// <summary>导出全部个人学习记录。压缩包没有加密，应由用户保管，不能当作分享包使用。</summary>
    public Task<LearningDataManifest> BackupAsync(string destination, CancellationToken ct = default) =>
        ExclusiveAsync(async () =>
        {
            var entries = Inventory(LearningDataOperation.Backup, ct);
            return await exports.WriteAsync(destination, async (stream, token) =>
            {
                var manifest = await WriteArchiveAsync(entries, stream, token).ConfigureAwait(false);
                stream.Position = 0;
                using var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
                await using (var metadata = archive.GetEntry("manifest.json")!.Open())
                    await VerifyManifestAsync(metadata, manifest, token).ConfigureAwait(false);
                foreach (var file in manifest.Files)
                {
                    await using var content = archive.GetEntry(file.Path)!.Open();
                    await VerifyFileAsync(content, file, token).ConfigureAwait(false);
                }
                CheckUnchanged(entries, LearningDataOperation.Backup, token);
                return manifest;
            }, ct, _root).ConfigureAwait(false);
        }, ct);

    private async Task<LearningDataManifest> WriteArchiveAsync(Entry[] entries, Stream stream, CancellationToken ct)
    {
        var files = new List<LearningDataFile>(entries.Length);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var entry in entries)
        {
            var member = archive.CreateEntry(entry.Name, CompressionLevel.Fastest);
            // 不泄露原件时间戳，同一份静止数据生成可复现的备份。
            member.LastWriteTime = ZipEpoch;
            await using var output = member.Open();
            files.Add(await CopyAndHashAsync(entry, output, ct).ConfigureAwait(false));
        }
        var manifest = new LearningDataManifest(ManifestVersion, files);
        var index = archive.CreateEntry("manifest.json", CompressionLevel.Fastest);
        index.LastWriteTime = ZipEpoch;
        await using var metadata = index.Open();
        await JsonSerializer.SerializeAsync(metadata, manifest, InfrastructureJsonContext.Default.LearningDataManifest, ct).ConfigureAwait(false);
        return manifest;
    }

    private static readonly DateTimeOffset ZipEpoch = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>选择空目录并复制，包括数据根下自动发现的本地模型。用户显式设置的外部目录和旧目录保持原状。</summary>
    public Task<LearningDataManifest> MigrateAsync(string destination, CancellationToken ct = default,
        Action<MigrationProgress>? progress = null) =>
        ExclusiveAsync(async () =>
        {
            var target = CheckTarget(destination);
            var pointer = Path.Combine(_config, "config.json");
            var type = ContractsJsonContext.Default.DataDirPointerPayload;
            var previous = await AtomicJsonStore.ReadAsync(pointer, type, ct).ConfigureAwait(false);
            if (previous.RecoveredFromBackup || previous.Value is { } current &&
                (current.SchemaVersion > LearnFastDomainConstants.CurrentConfigSchemaVersion ||
                 StoragePaths.PhysicalDirectory(current.DataDirectory) != _root))
                throw new InvalidDataException("数据目录配置已变更或需要恢复。");

            var entries = Inventory(LearningDataOperation.Move, ct);
            var copied = new List<LearningDataFile>(entries.Length);
            var files = new LearningDataDestination(target);
            StoragePaths.CreatePrivateDirectory(target);
            try
            {
                foreach (var entry in entries)
                {
                    ct.ThrowIfCancellationRequested();
                    await files.WriteAsync(entry.Name, async output =>
                    {
                        var file = await CopyAndHashAsync(entry, output, ct).ConfigureAwait(false);
                        output.Flush(flushToDisk: true);
                        output.Position = 0;
                        await VerifyFileAsync(output, file, ct).ConfigureAwait(false);
                        copied.Add(file);
                    }, ct).ConfigureAwait(false);
                    progress?.Invoke(new(copied.Count, entries.Length));
                }

                var manifest = new LearningDataManifest(ManifestVersion, copied);
                await files.WriteAsync(LearningDataInventory.ManifestName, async output =>
                {
                    await JsonSerializer.SerializeAsync(output, manifest, InfrastructureJsonContext.Default.LearningDataManifest, ct).ConfigureAwait(false);
                    output.Flush(flushToDisk: true);
                    output.Position = 0;
                    await VerifyManifestAsync(output, manifest, ct).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);

                CheckUnchanged(entries, LearningDataOperation.Move, ct);
                if (StoragePaths.PhysicalDirectory(destination) != target)
                    throw new IOException("数据目录已变更。");
                files.Verify(ct);
                var updated = new DataDirPointerPayload { DataDirectory = target, ExtraFields = previous.Value?.ExtraFields };
                if (previous.ContentHash is null)
                    await AtomicJsonStore.CreateAsync(pointer, updated, type, ct).ConfigureAwait(false);
                else
                    await AtomicJsonStore.WriteAsync(pointer, updated, type, LearnFastDomainConstants.CurrentConfigSchemaVersion,
                        updated.SchemaVersion, previous.ContentHash, ct).ConfigureAwait(false);
                _retired = true;
                return manifest;
            }
            catch
            {
                // 只能清理本次以 CreateNew 成功创建的文件。不能递归删除用户在弹窗中选取的目录。
                if (StoragePaths.PhysicalDirectory(destination) == target) files.Rollback();
                throw;
            }
        }, ct);

    private string CheckTarget(string destination)
    {
        if (!Path.IsPathFullyQualified(destination)) throw new ArgumentException(nameof(destination));
        var target = StoragePaths.PhysicalDirectory(destination);
        if (target != Path.TrimEndingDirectorySeparator(Path.GetFullPath(destination)) ||
            StoragePaths.Contains(_root, target) || StoragePaths.Contains(target, _root) ||
            StoragePaths.Contains(_config, target) || StoragePaths.Contains(target, _config) ||
            File.Exists(target) || Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new ArgumentException("需要一个独立、空白且不含链接的目录。", nameof(destination));
        return target;
    }

    private async Task<T> ExclusiveAsync<T>(Func<Task<T>> work, CancellationToken ct)
    {
        await _operations.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_retired || StoragePaths.PhysicalDirectory(_root) != _root || StoragePaths.PhysicalDirectory(_config) != _config)
                throw new InvalidOperationException("数据目录已变更，请重新打开应用。");
            return await work().ConfigureAwait(false);
        }
        finally { _operations.Release(); }
    }

    private Entry[] Inventory(LearningDataOperation operation, CancellationToken ct)
    {
        var entries = LearningDataInventory.Read(_root, operation, ct);
        if (entries.Any(item => StoragePaths.Contains(_config, Path.Combine(_root, item.Name))))
            throw new InvalidDataException("配置目录与学习数据重叠。");
        return entries;
    }

    private void CheckUnchanged(Entry[] entries, LearningDataOperation operation, CancellationToken ct)
    {
        if (!entries.SequenceEqual(Inventory(operation, ct)))
            throw new IOException("操作期间数据已变化，请重试。");
    }

    private async Task<LearningDataFile> CopyAndHashAsync(Entry entry, Stream output, CancellationToken ct)
    {
        var path = PathSandbox.ResolveSafePath(_root, entry.Name);
        await using var source = LocalFile.OpenRead(path);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int bytes;
            while ((bytes = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                digest.AppendData(buffer.AsSpan(0, bytes));
                await output.WriteAsync(buffer.AsMemory(0, bytes), ct).ConfigureAwait(false);
            }
            if (source.Position != entry.Size) throw new IOException("文件大小已变更。");
            return new(entry.Name, entry.Size, Convert.ToHexStringLower(digest.GetHashAndReset()));
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    private static async Task VerifyFileAsync(Stream input, LearningDataFile file, CancellationToken ct)
    {
        var digest = await SHA256.HashDataAsync(input, ct).ConfigureAwait(false);
        if (Convert.ToHexStringLower(digest) != file.Sha256) throw new InvalidDataException("数据校验不符。");
    }

    private static async Task VerifyManifestAsync(Stream input, LearningDataManifest manifest, CancellationToken ct)
    {
        var read = await JsonSerializer.DeserializeAsync(input, InfrastructureJsonContext.Default.LearningDataManifest, ct).ConfigureAwait(false);
        if (read?.SchemaVersion != manifest.SchemaVersion || !read.Files.SequenceEqual(manifest.Files))
            throw new InvalidDataException("数据清单校验不符。");
    }
}
