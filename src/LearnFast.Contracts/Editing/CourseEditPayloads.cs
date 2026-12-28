using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Contracts.Editing;

/// <summary>改课界面的明确约束。未指定数量时文本模型可按指令决定，离线生成器默认新增一项。</summary>
public sealed record CourseEditOptions(int? Count = null, int? Difficulty = null, string? ExerciseId = null, string? LessonId = null);

/// <summary>
/// 单条增量改课计划项（先展示差异预览，经审批后原子写入）。
/// </summary>
public sealed record CourseEditItemPayload
{
    public required string ItemId { get; init; }
    public required string TopicId { get; init; }
    public required string RelativePath { get; init; }
    public required string Operation { get; init; }
    public required string Summary { get; init; }
    public string? LessonId { get; init; }
    public string? ExerciseId { get; init; }
    public string? BaselineHash { get; init; }
    public string? BeforeText { get; init; }
    public string? ProposedText { get; init; }
    public IReadOnlyList<string> DiffLines { get; init; } = [];
    public bool RequiresConfirm { get; init; } = true;
    public string Status { get; init; } = LearnFastDomainConstants.ApprovalStatuses.Pending;
    public string? ErrorMessage { get; init; }
}

/// <summary>
/// 课程包增量改课计划（持久化于 <c>Courses/&lt;courseId&gt;/edits/&lt;planId&gt;.json</c>）。
/// </summary>
/// <remarks>
/// 计划确认但未执行完时保留在磁盘，支持继续执行或放弃；
/// 已执行完的计划保留 <see cref="BeforeText"/> / <see cref="ProposedText"/> 以便按三方合并安全撤销。
/// </remarks>
public sealed record CourseEditPlanPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string PlanId { get; init; }
    public required string CourseId { get; init; }
    public required string UserInstruction { get; init; }
    public required string ApprovalMode { get; init; }
    public string Status { get; init; } = LearnFastDomainConstants.CourseEditPlanStatuses.AwaitingApproval;
    public IReadOnlyList<CourseEditItemPayload> Items { get; init; } = [];
    public string? AppliedCommitSha { get; init; }
    public bool HasUntrustedInput { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset UpdatedAtUtc { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>单处三方合并冲突（撤销时以用户后续修改为准并向用户提示）。</summary>
public sealed record MergeConflictPayload(
    string RelativePath,
    int StartLine,
    IReadOnlyList<string> UserKeptLines,
    IReadOnlyList<string> UndoSkippedLines,
    string Reason);

/// <summary>撤销事务日志（落盘用于中断后下次启动回滚到底）。</summary>
public sealed record CourseEditUndoRecordPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string UndoId { get; init; }
    public required string PlanId { get; init; }
    public required string CourseId { get; init; }
    public string Status { get; init; } = LearnFastDomainConstants.UndoTransactionStatuses.InProgress;
    public IReadOnlyList<CourseUndoFileEntryPayload> Files { get; init; } = [];
    public IReadOnlyList<MergeConflictPayload> Conflicts { get; init; } = [];
    public string? UndoCommitSha { get; init; }
    public DateTimeOffset StartedAtUtc { get; init; }
    public DateTimeOffset? CompletedAtUtc { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>撤销事务内单个文件的目标还原快照。</summary>
public sealed record CourseUndoFileEntryPayload(
    string RelativePath,
    string TargetMergedText,
    bool Applied = false,
    string? BaselineHash = null);

/// <summary>只读版本历史提交条目。</summary>
public sealed record CourseCommitSummaryPayload(
    string Sha,
    string ShortSha,
    string Message,
    string AuthorName,
    DateTimeOffset TimestampUtc);

/// <summary>只读单次提交差异内容。</summary>
public sealed record CourseCommitDiffPayload(
    string Sha,
    string Message,
    IReadOnlyList<string> DiffLines);
