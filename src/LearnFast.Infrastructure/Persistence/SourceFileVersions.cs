using System.Text.Json;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>同一编辑会话中每份资料的已知主文件版本。首次检查、返回校对和规划共用，不能按写前重读的内容重置版本。</summary>
/// <remarks>由单个草稿保存队列持有。多份清单依次替换，每成功一份立即更新该份的版本，便于后续重试。</remarks>
public sealed class SourceFileVersions
{
    private readonly Dictionary<string, string> _hashes = new(StringComparer.Ordinal);
    private readonly HashSet<string> _revoked = new(StringComparer.Ordinal);
    /// <summary>重开时原件状态已撤销的确认。界面保存队列须写入这些变更，不能在原件恢复后自动复活旧批准。</summary>
    public IReadOnlySet<string> Revoked => _revoked;
    private SourceFileVersions() { }

    /// <summary>新课的读取器刚刚通过相同的序列化契约落盘。直接从所写快照建立基线，不额外采用外部修改。</summary>
    public static SourceFileVersions Created(IReadOnlyList<SourceManifestPayload> sources)
    {
        var versions = new SourceFileVersions();
        foreach (var source in sources) versions._hashes.Add(source.SourceId, Fingerprint(source));
        return versions;
    }

    /// <summary>重开时保留实际读取的文件摘要，即使文件有额外空格、旧字段或内存中已经撤销了确认。</summary>
    public static async Task<(SourceFileVersions Versions, IReadOnlyList<SourceManifestPayload> Sources)> OpenAsync(
        FileSystemCourseRepository repository, CookRunRecordPayload run, CancellationToken ct = default)
    {
        var versions = new SourceFileVersions();
        var sources = new List<SourceManifestPayload>();
        foreach (var id in run.SourceIds)
        {
            var (read, revoked) = await repository.ReadSourceVersionAsync(run.CourseId, id, ct).ConfigureAwait(false);
            if (revoked) versions._revoked.Add(id);
            sources.Add(read.Value ?? throw new InvalidDataException(id));
            // 从备份恢复可以查看，备份摘要不能授权覆盖以后重新出现的主文件。
            if (!read.RecoveredFromBackup && read.ContentHash is { } hash) versions._hashes.Add(id, hash);
        }
        return (versions, sources);
    }

    internal void AssertCurrent(string id, string hash)
    {
        if (_hashes.GetValueOrDefault(id) != hash) throw new CookRunChangedException();
    }

    internal void Record(string id, string hash)
    {
        _hashes[id] = hash;
        _revoked.Remove(id);
    }
    internal Dictionary<string, string> Snapshot() => new(_hashes, StringComparer.Ordinal);

    private static string Fingerprint(SourceManifestPayload source) => AtomicJsonStore.ComputeNormalizedSha256(
        JsonSerializer.SerializeToUtf8Bytes(source, ContractsJsonContext.Default.SourceManifestPayload));

    /// <summary>生成接管运行记录前再次验证实际资料。调用方已持有课程写锁，此处绝不写回请求附带的旧副本。</summary>
    internal static async Task VerifyForPlanningAsync(ICourseRepository repository, string courseId, IReadOnlyList<SourceManifestPayload> sources,
        SourceFileVersions? expected)
    {
        var directory = repository.GetCourseDirectory(courseId);
        foreach (var source in sources)
        {
            await repository.VerifyOriginalAsync(courseId, source, CancellationToken.None).ConfigureAwait(false);
            var (stored, hash) = await SourceReviewStore.CheckSourceAsync(directory, source.SourceId, false, CancellationToken.None)
                .ConfigureAwait(false);
            expected?.AssertCurrent(source.SourceId, hash);
            if (Fingerprint(source) != Fingerprint(stored)) throw new CookRunChangedException();
        }
    }
}
