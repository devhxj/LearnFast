using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>迁移到用户选择的空目录。只认领本次成功发布且内容未再变化的文件，不接管后来写入的同名文件。</summary>
internal sealed class LearningDataDestination(string root)
{
    private readonly Dictionary<string, LocalFile.Identity> _created = new(StringComparer.Ordinal);
    private readonly HashSet<string> _parents = new(StringComparer.Ordinal);

    /// <summary>回读校验使用同一个文件句柄。校验成功后再发布，避免中断时留下一个可被识别的残缺课程。</summary>
    internal async Task WriteAsync(string name, Func<FileStream, Task> writeAndVerify, CancellationToken ct)
    {
        var path = PathSandbox.ResolveSafePath(root, name);
        var directory = Path.GetDirectoryName(path)!;
        StoragePaths.CreatePrivateDirectory(directory);
        for (var parent = directory; parent != root && parent is not null; parent = Path.GetDirectoryName(parent))
            _parents.Add(parent);
        var temporary = Path.Combine(directory, ".learnfast-" + Guid.NewGuid().ToString("N") + ".tmp");
        var owned = false;
        try
        {
            await using (var output = StoragePaths.CreatePrivateFile(temporary))
            {
                owned = true;
                await writeAndVerify(output).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            if (!LocalFile.TryIdentify(temporary, out var before) || PathSandbox.ResolveSafePath(root, name) != path)
                throw new IOException("迁移临时文件已变化。");
            File.Move(temporary, path);
            owned = false;
            // Linux 的改名会更新 ctime，校验设备与 inode 后记录发布时的新时间。
            if (!LocalFile.TryIdentify(path, out var after) || before.Major != after.Major ||
                before.Minor != after.Minor || before.Inode != after.Inode)
                throw new IOException("迁移目标已变化。");
            _created.Add(path, after);
        }
        finally
        {
            if (owned && StoragePaths.PhysicalDirectory(directory) == directory) File.Delete(temporary);
        }
    }

    /// <summary>不仅检查刚复制的文件，也拒绝目标中途多出的文件或目录，以免合并两个课程库。</summary>
    internal void Verify(CancellationToken ct)
    {
        var count = 0;
        foreach (var directory in _parents.Append(root))
        {
            ct.ThrowIfCancellationRequested();
            if (StoragePaths.PhysicalDirectory(directory) != directory) throw new IOException("迁移目录已变化。");
            foreach (var path in Directory.EnumerateFileSystemEntries(directory))
            {
                if (_parents.Contains(path)) continue;
                if (!_created.TryGetValue(path, out var expected) || !LocalFile.TryIdentify(path, out var current) ||
                    current != expected) throw new IOException("迁移目标已变化。");
                count++;
            }
        }
        if (count != _created.Count) throw new IOException("迁移文件缺失。");
    }

    internal void Rollback()
    {
        foreach (var (path, expected) in _created)
        {
            try
            {
                var resolved = PathSandbox.ResolveSafePath(root, Path.GetRelativePath(root, path));
                if (LocalFile.TryIdentify(resolved, out var current) && current == expected) File.Delete(resolved);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                // 外部占用或新链接会使清理失效，仍保留上层错误与原始数据。
            }
        }
        foreach (var directory in _parents.OrderByDescending(x => x.Length))
        {
            try
            {
                if (StoragePaths.PhysicalDirectory(directory) == directory) Directory.Delete(directory, recursive: false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 目录非空则保留。 */ }
        }
    }
}
