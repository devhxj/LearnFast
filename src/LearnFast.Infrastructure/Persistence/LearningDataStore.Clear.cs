using System.Text.Json;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Serialization;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>清理日志只保存于本地配置目录。Pending 原位恢复，Committed 只清理已隔离的旧数据。</summary>
public sealed record LearningDataRemoval(int SchemaVersion, string DataDirectory, Guid Id, IReadOnlyList<LearningDataFile> Files);

/// <summary>确认和实际清理分开。文件全部移入同卷隔离目录并复核成功后才开始不可逆的删除。</summary>
public sealed partial class LearningDataStore
{
    private string Pending => PathSandbox.ResolveSafePath(_config, "pending-removal.json");
    private string Committed => PathSandbox.ResolveSafePath(_config, "committed-removal.json");
    private string Quarantine(Guid id) => PathSandbox.ResolveSafePath(_root, ".learnfast-removal-" + id.ToString("N"));

    /// <summary>只读取文件并生成本次确认所需的快照，不改变课程或磁盘上的任何内容。</summary>
    public Task<LearningDataDeletion> PreviewDeletionAsync(CancellationToken ct = default) =>
        ExclusiveAsync(async () =>
        {
            var entries = Inventory(LearningDataOperation.Clear, ct);
            var files = new List<LearningDataFile>(entries.Length);
            foreach (var entry in entries)
                files.Add(await CopyAndHashAsync(entry, Stream.Null, ct).ConfigureAwait(false));
            CheckUnchanged(entries, LearningDataOperation.Clear, ct);
            return new LearningDataDeletion(this, entries, new(ManifestVersion, files));
        }, ct);

    /// <summary>清空预览中的个人数据，保留配置、模型和用户自行存入的其他文件。返回未能清理的隔离目录或空值。</summary>
    /// <remarks>确认后若数据变化则中止。配置目录内的原子改名是提交点，提交后的中断只能清理隔离区，不能撤销已确认的删除。</remarks>
    public Task<string?> ClearAsync(LearningDataDeletion confirmed, CancellationToken ct = default) =>
        ExclusiveAsync<string?>(async () =>
        {
            if (confirmed.Owner != this || confirmed.FileCount == 0) throw new ArgumentException(nameof(confirmed));
            CheckUnchanged(confirmed.Entries, LearningDataOperation.Clear, ct);
            var record = new LearningDataRemoval(ManifestVersion, _root, Guid.NewGuid(), confirmed.Snapshot.Files);
            var quarantine = Quarantine(record.Id);
            await WriteIntentAsync(record, ct).ConfigureAwait(false);
            try
            {
                StoragePaths.CreatePrivateDirectory(quarantine);
                foreach (var file in record.Files)
                {
                    ct.ThrowIfCancellationRequested();
                    var source = PathSandbox.ResolveSafePath(_root, file.Path);
                    var target = PathSandbox.ResolveSafePath(quarantine, file.Path);
                    StoragePaths.CreatePrivateDirectory(Path.GetDirectoryName(target)!);
                    File.Move(source, target);
                    await VerifyLocalFileAsync(target, file, ct).ConfigureAwait(false);
                }
                if (Inventory(LearningDataOperation.Clear, ct).Length != 0)
                    throw new IOException("清理前数据已变化。");
                ct.ThrowIfCancellationRequested();
                File.Move(Pending, Committed);
            }
            catch
            {
                // 取消也要完整恢复。若外部写入阻止回滚，原件和日志均保留，禁止旧工作区继续写入。
                await RestoreAsync(record).ConfigureAwait(false);
                throw;
            }

            _retired = true;
            return await RemoveCommittedAsync(record).ConfigureAwait(false);
        }, ct);

    private async Task WriteIntentAsync(LearningDataRemoval record, CancellationToken ct)
    {
        if (File.Exists(Committed)) throw new IOException("存在待清理的学习数据。");
        await AtomicJsonStore.CreateAsync(Pending, record, InfrastructureJsonContext.Default.LearningDataRemoval, ct).ConfigureAwait(false);
    }

    /// <summary>桌面宿主持有配置和数据写锁后、首次读课程前调用。未提交的操作可重复回滚，冲突时不覆盖任何文件。</summary>
    public Task<string?> RecoverRemovalAsync(CancellationToken ct = default) =>
        ExclusiveAsync<string?>(async () =>
        {
            var pending = File.Exists(Pending);
            var committed = File.Exists(Committed);
            if (!pending && !committed) return null;
            if (pending && committed) throw new InvalidDataException("清理日志冲突。");
            LearningDataRemoval? record;
            await using (var stream = LocalFile.OpenRead(pending ? Pending : Committed))
                record = await JsonSerializer.DeserializeAsync(stream, InfrastructureJsonContext.Default.LearningDataRemoval, ct).ConfigureAwait(false);
            if (record is not { SchemaVersion: ManifestVersion, Files.Count: > 0 } ||
                record.Id == Guid.Empty || record.DataDirectory != _root)
                throw new InvalidDataException("清理日志与数据目录不匹配。");

            // 在移动任何文件之前验证整份日志，禁止导入的课包或孤立的隔离目录发起恢复。
            var names = new HashSet<string>(StringComparer.Ordinal);
            var quarantine = Quarantine(record.Id);
            foreach (var file in record.Files)
            {
                if (file is not { Bytes: >= 0, Sha256.Length: 64 } || string.IsNullOrWhiteSpace(file.Path) ||
                    file.Path.Contains('\\') || file.Path.Any(char.IsControl) || !names.Add(file.Path) ||
                    !LearningDataInventory.IsLearningPath(file.Path))
                    throw new InvalidDataException("清理日志中的文件无效。");
                PathSandbox.ResolveSafePath(quarantine, file.Path);
                if (pending) PathSandbox.ResolveSafePath(_root, file.Path);
            }
            if (committed) return await RemoveCommittedAsync(record).ConfigureAwait(false);
            await RestoreAsync(record).ConfigureAwait(false);
            return null;
        }, ct);

    private async Task RestoreAsync(LearningDataRemoval record)
    {
        var quarantine = Quarantine(record.Id);
        Exception? failure = null;
        foreach (var file in record.Files.Reverse())
        {
            try
            {
                var saved = PathSandbox.ResolveSafePath(quarantine, file.Path);
                var original = PathSandbox.ResolveSafePath(_root, file.Path);
                if (!File.Exists(saved))
                {
                    // 尚未移动或前次恢复已经成功。保留任何新写入，不按旧预览覆盖。
                    if (!LocalFile.IsRegular(original)) throw new IOException("未找到待恢复文件。");
                    continue;
                }
                await VerifyLocalFileAsync(saved, file, CancellationToken.None).ConfigureAwait(false);
                StoragePaths.CreatePrivateDirectory(Path.GetDirectoryName(original)!);
                File.Move(saved, original);
            }
            catch (Exception error) when (IsRecoveryError(error)) { failure ??= error; }
        }
        if (failure is null)
        {
            try { File.Delete(Pending); }
            catch (Exception error) when (IsRecoveryError(error)) { failure = error; }
        }
        if (failure is not null)
        {
            _retired = true;
            throw new LearningDataRecoveryException(quarantine, failure);
        }
        RemoveEmptyTree(quarantine);
    }

    private async Task<string?> RemoveCommittedAsync(LearningDataRemoval record)
    {
        var quarantine = Quarantine(record.Id);
        var remaining = false;
        foreach (var file in record.Files)
        {
            try
            {
                var path = PathSandbox.ResolveSafePath(quarantine, file.Path);
                if (!File.Exists(path)) continue;
                await VerifyLocalFileAsync(path, file, CancellationToken.None).ConfigureAwait(false);
                File.Delete(path);
            }
            catch (Exception error) when (IsRecoveryError(error)) { remaining = true; }
        }
        if (remaining) return quarantine;
        try { File.Delete(Committed); }
        catch (Exception error) when (IsRecoveryError(error)) { return quarantine; }
        RemoveEmptyTree(quarantine);
        return Directory.Exists(quarantine) ? quarantine : null;
    }

    private static bool IsRecoveryError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException;

    private static async Task VerifyLocalFileAsync(string path, LearningDataFile file, CancellationToken ct)
    {
        await using var input = LocalFile.OpenRead(path);
        if (input.Length != file.Bytes) throw new InvalidDataException("文件长度已变化。");
        await VerifyFileAsync(input, file, ct).ConfigureAwait(false);
    }

    private static void RemoveEmptyTree(string folder, int depth = 0)
    {
        try
        {
            if (depth > 70 || new DirectoryInfo(folder).LinkTarget is not null) return;
            foreach (var child in Directory.EnumerateDirectories(folder)) RemoveEmptyTree(child, depth + 1);
            Directory.Delete(folder, recursive: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 文件被占用或目录中出现意外文件时不递归强删。
        }
    }
}

/// <summary>并发外部写入阻止了原位回滚。向用户展示保留的原件位置，避免误以为操作已经全部撤销。</summary>
public sealed class LearningDataRecoveryException(string directory, Exception cause) : IOException("学习数据需要手动恢复。", cause)
{
    public string DirectoryPath { get; } = directory;
}
