using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Cook;
using LearnFast.Core.Security;
using End = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>一份待继续的运行记录及其磁盘版本。摘要只用于本机并发控制，不写回运行文件。</summary>
public sealed record CookRunSnapshot(CookRunRecordPayload Record, string ContentHash)
{
    /// <summary>在本机结束已接管的生成任务。只改运行记录，保留已发布的课程、用量和进度。</summary>
    /// <remarks>原件可能已丢失，模型和预算也未必可用。结束不需要重新进入规划。主文件提交后即不可续跑，
    /// 日志损坏时保留原日志并向调用方报告，不让用户再次确认已经完成的操作。</remarks>
    public async Task<CookCancellation> CancelAsync(FileSystemCourseRepository repository, IBridgeEventSink? sink = null,
        CancellationToken ct = default)
    {
        using var mutation = CourseMutation.Enter(repository.GetCourseDirectory(Record.CourseId));
        var path = RecordPath(repository, Record);
        var json = ContractsJsonContext.Default.CookRunRecordPayload;
        var read = await AtomicJsonStore.ReadAsync(path, json, ct).ConfigureAwait(false);
        AssertCurrent(read, Record.CourseId, Record.RunId, ContentHash);
        var run = read.Value!;
        if (run.SourceReview is not null || !SourceReviewStore.IsConsistent(run)) throw new CookRunChangedException();
        var cancelled = run with
        {
            EndReason = End.Cancelled, CompletedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
            PauseReason = null, OutlineEdits = null, SourceEdits = null
        };
        await AtomicJsonStore.WriteAsync(path, cancelled, json, LearnFastDomainConstants.CurrentCourseSchemaVersion,
            run.SchemaVersion, ContentHash, ct).ConfigureAwait(false);
        try
        {
            using var events = new CookEventLog(Path.GetDirectoryName(path)!, run.RunId, sink);
            await events.ReportStopAsync(cancelled).ConfigureAwait(false);
            return new(cancelled, EventRecorded: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException
            or InvalidOperationException or System.Text.Json.JsonException)
        {
            return new(cancelled, EventRecorded: false);
        }
    }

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
            End.IsTerminal(run.EndReason))
            throw new CookRunChangedException();
    }
}

/// <summary>终态已保存。事件记录失败时，界面仍须移除恢复入口并告知用户。</summary>
public sealed record CookCancellation(CookRunRecordPayload Record, bool EventRecorded);

/// <summary>正在编辑的本机记录已被替换、定稿或删除。必须重读，不能自动合并或再次批准。</summary>
public sealed class CookRunChangedException() : InvalidOperationException("课程生成记录已变更。");
