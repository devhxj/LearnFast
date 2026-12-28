using LearnFast.Contracts.Editing;
using LearnFast.Core.Cook;

namespace LearnFast.Core.Abstractions;

/// <summary>增量改课撤销执行结果（区分无冲突撤销与保留用户修改的冲突提示）。</summary>
public sealed record CourseUndoResult(
    bool Succeeded,
    string Status,
    string Message,
    IReadOnlyList<MergeConflictPayload> Conflicts,
    string? UndoCommitSha = null);

/// <summary>增量改课服务契约（计划模式下生成差异草案 → 用户审批逐项落盘 → 支持三方合并撤销与崩溃恢复）。</summary>
public interface ICourseEditService
{
    /// <summary>只为尚有争议的题目生成手动审批计划。重新复核仍未解决分歧时返回空。</summary>
    Task<CourseEditPlanPayload?> CreateReviewPlanAsync(string courseId, ExerciseResolution request, string instruction,
        CancellationToken cancellationToken = default);

    Task<CourseEditPlanPayload> CreatePlanAsync(
        string courseId,
        string userInstruction,
        string? activeTopicId = null,
        string approvalMode = "manual",
        string? requestedOperation = null,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default,
        CourseEditOptions? options = null);

    Task<CourseEditPlanPayload> ApplyPlanAsync(
        string courseId,
        string planId,
        IReadOnlySet<string> approvedItemIds,
        bool doubleConfirmedForOverwriteOrUntrusted = false,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default,
        CourseEditPlanPayload? preview = null);

    Task<CourseEditPlanPayload> AbandonPlanAsync(
        string courseId,
        string planId,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<CourseUndoResult> UndoPlanAsync(
        string courseId,
        string planId,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<int> RecoverIncompleteUndosAsync(string courseId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CourseEditPlanPayload>> ListPlansAsync(string courseId, CancellationToken cancellationToken = default);
}
