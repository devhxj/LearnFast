using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Cook;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>一份待继续的运行记录及其磁盘版本。摘要只用于本机并发控制，不写回运行文件。</summary>
public sealed record CookRunSnapshot(CookRunRecordPayload Record, string ContentHash)
{
    /// <summary>只替换编辑区。原规划、批准状态、用量、封面与检查点均由编排器维护。</summary>
    public async Task<CookRunSnapshot> SaveOutlineEditsAsync(FileSystemCourseRepository repository,
        OutlineEditsPayload? edits, CancellationToken ct = default)
    {
        var directory = repository.GetCourseDirectory(Record.CourseId);
        using var mutation = CourseMutation.Enter(directory);
        var path = RecordPath(repository, Record);
        var read = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.CookRunRecordPayload, ct).ConfigureAwait(false);
        AssertCurrent(read, Record.CourseId, Record.RunId, ContentHash);
        var run = read.Value!;
        if (run.ApprovedOutline is null || run.SourceReview is not null ||
            edits is not null && edits.Revision != OutlineApproval.RevisionOf(run.UnitReuseKeys.GetValueOrDefault("plan"), run.ApprovedOutline))
            throw new InvalidOperationException("原规划已变更，请重新打开大纲。");
        var next = run with { OutlineEdits = edits };
        var hash = await AtomicJsonStore.WriteAsync(path, next, ContractsJsonContext.Default.CookRunRecordPayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion, run.SchemaVersion, ContentHash, ct).ConfigureAwait(false);
        return new(next, hash);
    }

    internal static string RecordPath(FileSystemCourseRepository repository, CookRunRecordPayload run)
    {
        PathSandbox.ValidateSafeIdentifier(run.RunId, nameof(run.RunId));
        return PathSandbox.ResolveSafePath(repository.GetCourseDirectory(run.CourseId), $"runs/{run.RunId}/run.json");
    }

    internal static void AssertCurrent(AtomicReadResult<CookRunRecordPayload> read, string courseId, string runId, string expected)
    {
        if (read.RecoveredFromBackup || read.ContentHash != expected || read.Value is not { } run ||
            run.CourseId != courseId || run.RunId != runId || run.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion ||
            LearnFastDomainConstants.RunEndReasons.IsTerminal(run.EndReason))
            throw new CookRunChangedException();
    }
}

/// <summary>正在编辑的本机记录已被替换、定稿或删除。必须重读，不能自动合并或再次批准。</summary>
public sealed class CookRunChangedException() : InvalidOperationException("课程生成记录已变更。");
