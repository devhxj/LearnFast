using System.Collections.Concurrent;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>同一课程的组装、改课、撤销与恢复共用进程内写入权。浏览和独立的进度文件仍可并行。</summary>
/// <remarks>外部写入由每个目标文件的基线哈希复核。不可持有原子文件锁等待此处，以免嵌套获取同一条带。</remarks>
internal sealed class CourseMutation : IDisposable
{
    private static readonly ConcurrentDictionary<string, CourseMutation> Active = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private readonly string _directory;

    private CourseMutation(string directory) => _directory = directory;

    public static CourseMutation Enter(string directory)
    {
        var mutation = new CourseMutation(Path.GetFullPath(directory));
        if (!Active.TryAdd(mutation._directory, mutation))
            throw new InvalidOperationException("正在生成或修改课程，请等待当前写入结束。");
        return mutation;
    }

    public void Dispose() => Active.TryRemove(new KeyValuePair<string, CourseMutation>(_directory, this));
}
