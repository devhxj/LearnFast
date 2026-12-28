using System.Text;
using LearnFast.Core.Abstractions;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>将用户选择的导出文件写到课程库和配置目录之外。所有格式共享目录校验、取消和原子替换。</summary>
/// <remarks>始终对同目录新文件写入，失败、取消或进程中止不会截断先前选定的文件。显式选择的符号链接文件不替换。</remarks>
public sealed class ExportFileStore(ICourseRepository repository, string? configDirectory = null)
{
    public Task WriteTextAsync(string destination, string text, CancellationToken ct = default) =>
        WriteBytesAsync(destination, Encoding.UTF8.GetBytes(text), ct);

    public Task WriteBytesAsync(string destination, ReadOnlyMemory<byte> data, CancellationToken ct = default) =>
        WriteAsync(destination, async (stream, token) =>
        {
            await stream.WriteAsync(data, token).ConfigureAwait(false);
            return data.Length;
        }, ct);

    internal async Task<T> WriteAsync<T>(string path, Func<FileStream, CancellationToken, Task<T>> write, CancellationToken ct,
        string? excludedDirectory = null)
    {
        ct.ThrowIfCancellationRequested();
        var destination = Resolve(path, excludedDirectory);
        var folder = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(folder);
        var temporary = Path.Combine(folder, $".learnfast-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            T result;
            await using (var output = StoragePaths.CreatePrivateFile(temporary))
            {
                created = true;
                result = await write(output, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }
            ct.ThrowIfCancellationRequested();
            if (Resolve(path, excludedDirectory) != destination) throw new IOException("导出目录已更改，请重新选择。");
            File.Move(temporary, destination, overwrite: true);
            return result;
        }
        catch
        {
            if (created)
            {
                try { File.Delete(temporary); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { /* 保留实际写入错误。 */ }
            }
            throw;
        }
    }

    private string Resolve(string path, string? excludedDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        if (string.IsNullOrWhiteSpace(Path.GetFileName(full)) || Directory.Exists(full) || new FileInfo(full).LinkTarget is not null)
            throw new InvalidOperationException("请选择普通文件作为导出位置。");
        var folder = StoragePaths.PhysicalDirectory(Path.GetDirectoryName(full)!);
        var destination = Path.Combine(folder, Path.GetFileName(full));
        if (Inside(repository.CoursesDirectory) || configDirectory is not null && Inside(configDirectory)
            || excludedDirectory is not null && Inside(excludedDirectory))
            throw new InvalidOperationException("请将文件导出到课程库和配置目录之外。");
        return destination;

        bool Inside(string root) => StoragePaths.Contains(StoragePaths.PhysicalDirectory(root), destination);
    }
}

/// <summary>数据迁移、学习备份和单文件导出共用的物理路径边界。新文件默认仅当前账户可读写。</summary>
internal static class StoragePaths
{
    public static FileStream CreatePrivateFile(string path)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None,
            BufferSize = 65536, Options = FileOptions.Asynchronous
        };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(path, options);
    }

    public static void CreatePrivateDirectory(string path)
    {
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(path);
        else Directory.CreateDirectory(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public static bool Contains(string root, string candidate)
    {
        var relative = Path.GetRelativePath(root, candidate);
        return !Path.IsPathRooted(relative) && relative != ".." &&
            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    // 逐层展开已存在的目录链接。仅对最终目录调用 ResolveLinkTarget 会漏掉祖先目录上的链接。
    public static string PhysicalDirectory(string directory, int links = 0)
    {
        if (links > 40) throw new IOException("导出目录的链接嵌套过深。");
        var full = Path.GetFullPath(directory);
        var result = Path.GetPathRoot(full)!;
        foreach (var part in full[result.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(result, part);
            result = new DirectoryInfo(next).LinkTarget is { } target
                ? PhysicalDirectory(Path.GetFullPath(target, result), links + 1) : next;
        }
        return result;
    }
}
