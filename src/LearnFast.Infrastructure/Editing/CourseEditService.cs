using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Editing;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using Microsoft.Extensions.AI;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Editing;

/// <summary>
/// 二期 M2.2 增量改课服务：计划草案（差异预览）→ 审批逐项落盘（基线哈希 + Git 快照）→ 三方合并安全撤销与崩溃恢复。
/// </summary>
/// <remarks>
/// 1) 路径严格限定在课程包 <c>topics/</c> 与 <c>course.json</c> 白名单内，拒绝越界与覆盖用户学习进度/运行态文件；
/// 2) 自动审批模式下仅允许新增项（<c>add_exercise</c>/<c>add_card</c>）免二次确认，覆盖、删除及来自外部不可信课程包的修改一律强制确认；
/// 3) 撤销前先将目标合并内容写入 <c>edits/undo-*.json</c>（<c>in_progress</c>），若途中中断，下次调用 <see cref="RecoverIncompleteUndosAsync"/> 可回滚到底。
/// </remarks>
public sealed partial class CourseEditService : ICourseEditService
{
    private readonly ICourseRepository _courseRepository;
    private readonly CourseValidator _validator;
    private readonly IGradingEngine _grading;
    private readonly Func<string, ExercisePayload, CancellationToken, Task<ExercisePayload?>>? _recheck;
    private readonly Func<IChatClient?>? _clientFactory;
    private readonly ICourseGitService? _gitService;

    public CourseEditService(
        ICourseRepository courseRepository,
        IGradingEngine gradingEngine,
        ICourseGitService? gitService = null,
        Func<IChatClient?>? clientFactory = null,
        CourseValidator? validator = null,
        Func<string, ExercisePayload, CancellationToken, Task<ExercisePayload?>>? recheck = null)
    {
        ArgumentNullException.ThrowIfNull(courseRepository);
        ArgumentNullException.ThrowIfNull(gradingEngine);
        _courseRepository = courseRepository;
        _grading = gradingEngine;
        _recheck = recheck;
        _validator = validator?.ForExistingCourses() ?? new(gradingEngine, CourseScaleLimits.Existing);
        _clientFactory = clientFactory;
        _gitService = gitService;
    }

    public async Task<CourseEditPlanPayload> ApplyPlanAsync(
        string courseId,
        string planId,
        IReadOnlySet<string> approvedItemIds,
        bool doubleConfirmedForOverwriteOrUntrusted = false,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default,
        CourseEditPlanPayload? preview = null)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        using var mutation = CourseMutation.Enter(_courseRepository.GetCourseDirectory(courseId));
        var plan = await LoadPlanAsync(courseId, planId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"改课计划 {planId} 不存在。");

        // 审批授权的是屏幕上那一份内容。即使编号未变，替换计划文件也须重新预览。
        if (preview is not null && JsonSerializer.Serialize(plan, ContractsJsonContext.Default.CourseEditPlanPayload)
            != JsonSerializer.Serialize(preview, ContractsJsonContext.Default.CourseEditPlanPayload))
            throw new InvalidDataException("计划在预览后已更改，请重新查看差异。");
        return await ApplyAsync(courseId, plan, approvedItemIds, doubleConfirmedForOverwriteOrUntrusted, now, cancellationToken).ConfigureAwait(false);
    }

    private async Task<CourseEditPlanPayload> ApplyAsync(string courseId, CourseEditPlanPayload plan,
        IReadOnlySet<string> approvedItemIds, bool doubleConfirmedForOverwriteOrUntrusted, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (plan.Status is not (LearnFastDomainConstants.CourseEditPlanStatuses.AwaitingApproval
            or LearnFastDomainConstants.CourseEditPlanStatuses.Partial))
        {
            return plan;
        }

        var courseDir = _courseRepository.GetCourseDirectory(courseId);
        if (plan.Items.Any(i => i.RelativePath != "course.json"))
            await EnsureTopicsEditableAsync(courseId, cancellationToken).ConfigureAwait(false);
        var manifest = await GetManifestAsync(courseId, cancellationToken).ConfigureAwait(false);
        var untrusted = plan.HasUntrustedInput;
        if (!untrusted)
        {
            var evidence = plan.Items.Where(i => i.RelativePath != "course.json" && i.BeforeText is not null)
                .SelectMany(i => TopicRevision.Evidence(manifest, ReadTopic(i.BeforeText!, i.TopicId)).Values);
            untrusted = await HasUntrustedInputAsync(manifest, evidence, cancellationToken).ConfigureAwait(false);
        }
        var updatedItems = new List<CourseEditItemPayload>(plan.Items.Count);
        var anyAppliedNow = false;
        var anyPending = false;
        var anyConflicted = false;

        foreach (var item in plan.Items)
        {
            if (item.Status == "applied")
            {
                updatedItems.Add(item);
                continue;
            }

            var isAddOp = TopicRevision.IsAddition(item.Operation);
            var autoAllowed = string.Equals(plan.ApprovalMode, "auto", StringComparison.OrdinalIgnoreCase)
                && isAddOp
                && !untrusted;

            if (!autoAllowed && !approvedItemIds.Contains(item.ItemId))
            {
                updatedItems.Add(item with { Status = "skipped" });
                continue;
            }

            var requiresDoubleConfirm = TopicRevision.RequiresSecondConfirmation(item.Operation, untrusted);
            if (requiresDoubleConfirm && !doubleConfirmedForOverwriteOrUntrusted)
            {
                updatedItems.Add(item with { Status = "awaiting_confirm", ErrorMessage = "覆盖、删除或外部来源改课须完成二次确认。" });
                anyPending = true;
                continue;
            }

            try
            {
                var absPath = ResolveAllowedCourseTarget(courseDir, item.RelativePath);
                ValidateOperation(manifest, item);
                if (!File.Exists(absPath) || Hash(await File.ReadAllTextAsync(absPath, cancellationToken).ConfigureAwait(false)) != item.BaselineHash)
                    throw new BaselineHashMismatchException(item.RelativePath, item.BaselineHash!, "<changed>");
                await SaveTargetAsync(courseId, item.RelativePath, item.ProposedText!, item.BaselineHash!, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is InvalidDataException or JsonException or ArgumentException)
            {
                updatedItems.Add(item with { Status = "failed", ErrorMessage = ex.Message });
                anyPending = true;
                continue;
            }
            catch (BaselineHashMismatchException)
            {
                // 处理 TOCTOU 并发冲突：持久化 conflicted 状态而非中断整个计划。
                updatedItems.Add(item with { Status = "conflicted", ErrorMessage = "保存期间文件已被外部修改（基线哈希冲突），已拒绝覆盖。" });
                anyConflicted = true;
                continue;
            }

            updatedItems.Add(item with { Status = "applied", ErrorMessage = null });
            anyAppliedNow = true;
        }

        var commitSha = plan.AppliedCommitSha;
        if (anyAppliedNow)
        {
            commitSha = _gitService?.CommitCourseSnapshot(courseDir, $"edit: {plan.PlanId}");
        }

        var nextStatus = anyPending || anyConflicted
            ? LearnFastDomainConstants.CourseEditPlanStatuses.Partial
            : LearnFastDomainConstants.CourseEditPlanStatuses.Completed;

        var updatedPlan = plan with
        {
            HasUntrustedInput = untrusted, Items = updatedItems,
            Status = nextStatus,
            AppliedCommitSha = commitSha,
            UpdatedAtUtc = now
        };
        await SavePlanAsync(courseId, updatedPlan, cancellationToken).ConfigureAwait(false);
        return updatedPlan;
    }

    public async Task<CourseEditPlanPayload> AbandonPlanAsync(
        string courseId,
        string planId,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        using var mutation = CourseMutation.Enter(_courseRepository.GetCourseDirectory(courseId));
        var plan = await LoadPlanAsync(courseId, planId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"改课计划 {planId} 不存在。");

        if (plan.Status is not (LearnFastDomainConstants.CourseEditPlanStatuses.AwaitingApproval
            or LearnFastDomainConstants.CourseEditPlanStatuses.Partial)) return plan;
        var updated = plan with
        {
            Status = LearnFastDomainConstants.CourseEditPlanStatuses.Abandoned,
            UpdatedAtUtc = utcNow ?? DateTimeOffset.UtcNow
        };
        await SavePlanAsync(courseId, updated, cancellationToken).ConfigureAwait(false);
        return updated;
    }

    public async Task<CourseUndoResult> UndoPlanAsync(
        string courseId,
        string planId,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        using var mutation = CourseMutation.Enter(_courseRepository.GetCourseDirectory(courseId));
        var plan = await LoadPlanAsync(courseId, planId, cancellationToken).ConfigureAwait(false);
        if (plan is null)
        {
            return new CourseUndoResult(false, "not_found", $"改课计划 {planId} 不存在。", []);
        }

        if (plan.Status == LearnFastDomainConstants.CourseEditPlanStatuses.Undone)
            return new(false, "already_undone", "该计划已撤销。", []);
        var appliedItems = plan.Items.Where(i => i.Status == "applied" && i.BeforeText is not null && i.ProposedText is not null).ToList();
        if (appliedItems.Any(i => i.RelativePath != "course.json"))
            await EnsureTopicsEditableAsync(courseId, cancellationToken).ConfigureAwait(false);
        if (appliedItems.Count == 0)
        {
            return new CourseUndoResult(false, "nothing_to_undo", "该计划没有可撤销的已应用更改。", []);
        }

        var courseDir = _courseRepository.GetCourseDirectory(courseId);
        var fileEntries = new List<CourseUndoFileEntryPayload>();
        var conflicts = new List<MergeConflictPayload>();

        var manifest = await GetManifestAsync(courseId, cancellationToken).ConfigureAwait(false);
        foreach (var group in appliedItems.GroupBy(i => i.RelativePath, StringComparer.Ordinal))
        {
            var absPath = ResolveAllowedCourseTarget(courseDir, group.Key);
            if (!File.Exists(absPath)) return new(false, "missing_target", "目标文件已被删除，撤销不会将其重新创建。", []);
            var currentText = await ReadBeforeAsync(courseId, group.Key, cancellationToken).ConfigureAwait(false);
            var merged = ReverseChanges(manifest, currentText, group, conflicts);
            fileEntries.Add(new CourseUndoFileEntryPayload(group.Key, merged, BaselineHash: Hash(currentText)));
        }

        // 先落盘 in_progress 事务记录，再写课程文件：中途崩溃时下次启动可回滚到底。
        var undoId = $"undo-{Guid.NewGuid():N}";
        var tx = new CourseEditUndoRecordPayload
        {
            UndoId = undoId,
            PlanId = plan.PlanId,
            CourseId = courseId,
            Status = LearnFastDomainConstants.UndoTransactionStatuses.InProgress,
            Files = fileEntries,
            Conflicts = conflicts,
            StartedAtUtc = now
        };
        await SaveUndoRecordAsync(courseId, tx, cancellationToken).ConfigureAwait(false);

        return await FinalizeUndoTransactionAsync(courseId, tx, plan, now, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> RecoverIncompleteUndosAsync(string courseId, CancellationToken cancellationToken = default)
    {
        var editsDir = PathSandbox.ResolveSafePath(_courseRepository.GetCourseDirectory(courseId), "edits");
        if (!Directory.Exists(editsDir))
        {
            return 0;
        }

        var recovered = 0;
        foreach (var file in EnumerateRecords(editsDir, "undo-*.json"))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                if (await RecoverUndoAsync(courseId, file, cancellationToken).ConfigureAwait(false)) recovered++;
            }
            catch (Exception ex) when (UnreadableRecord(ex))
            {
                // 保留未能恢复的日志，允许用户继续查看其他历史和上课。下次打开仍可重试。
            }
        }
        return recovered;
    }

    private static bool UnreadableRecord(Exception ex) => ex is InvalidDataException or JsonException or ArgumentException
        or InvalidOperationException or IOException or UnauthorizedAccessException;

    private async Task<bool> RecoverUndoAsync(string courseId, string file, CancellationToken cancellationToken)
    {
        var res = await AtomicJsonStore.ReadAsync(
            file,
            ContractsJsonContext.Default.CourseEditUndoRecordPayload,
            cancellationToken).ConfigureAwait(false);
        var tx = res.Value;
        if (tx is null || tx.Status != LearnFastDomainConstants.UndoTransactionStatuses.InProgress ||
            tx.CourseId != courseId || tx.UndoId != Path.GetFileNameWithoutExtension(file) || res.RecoveredFromBackup ||
            tx.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion || tx.Files is not { Count: > 0 } ||
            tx.Conflicts is null || tx.Conflicts.Any(c => c is null) || tx.Files.Any(f => f is null || string.IsNullOrEmpty(f.RelativePath))
            || tx.Files.Select(f => f.RelativePath).Distinct(StringComparer.Ordinal).Count() != tx.Files.Count)
        {
            return false;
        }

        using var mutation = CourseMutation.Enter(_courseRepository.GetCourseDirectory(courseId));
        var plan = await LoadPlanAsync(courseId, tx.PlanId, cancellationToken).ConfigureAwait(false);
        if (plan is null || !tx.Files.Select(f => f.RelativePath).ToHashSet(StringComparer.Ordinal).SetEquals(
            plan.Items.Where(i => i.Status == "applied").Select(i => i.RelativePath))) return false;
        if (plan.Status == LearnFastDomainConstants.CourseEditPlanStatuses.Undone)
        {
            await SaveUndoRecordAsync(courseId, tx with { Status = LearnFastDomainConstants.UndoTransactionStatuses.Completed,
                CompletedAtUtc = DateTimeOffset.UtcNow }, cancellationToken).ConfigureAwait(false);
            return false;
        }
        await FinalizeUndoTransactionAsync(courseId, tx, plan, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
        return true;
    }

    public async Task<IReadOnlyList<CourseEditPlanPayload>> ListPlansAsync(string courseId, CancellationToken cancellationToken = default)
    {
        var editsDir = PathSandbox.ResolveSafePath(_courseRepository.GetCourseDirectory(courseId), "edits");
        if (!Directory.Exists(editsDir))
        {
            return [];
        }

        var plans = new List<CourseEditPlanPayload>();
        foreach (var file in EnumerateRecords(editsDir, "edit-*.json"))
        {
            try
            {
                if (await LoadPlanAsync(courseId, Path.GetFileNameWithoutExtension(file), cancellationToken).ConfigureAwait(false) is { } plan)
                    plans.Add(plan);
            }
            catch (Exception ex) when (UnreadableRecord(ex))
            {
                // 损坏或新版计划保留原件，不能因此阻止阅读其他历史。
            }
        }

        return plans.OrderByDescending(p => p.UpdatedAtUtc).ToList();
    }

    private static IEnumerable<string> EnumerateRecords(string directory, string pattern) =>
        Directory.EnumerateFiles(directory, pattern, new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint })
            .OrderBy(file => file, StringComparer.Ordinal);

    private string ReverseChanges(CourseManifestPayload manifest, string current, IEnumerable<CourseEditItemPayload> items,
        List<MergeConflictPayload> conflicts)
    {
        // 整份主题通常保存为一行。先分行再合并，避免改动无关标题时吞掉对练习的撤销。
        var merged = FormatForReview(current);
        foreach (var item in items.Reverse())
        {
            ValidateOperation(manifest, item);
            var step = ThreeWayMergeEngine.MergeUndo(item.RelativePath, FormatForReview(item.BeforeText!),
                FormatForReview(item.ProposedText!), merged);
            conflicts.AddRange(step.Conflicts);
            merged = step.MergedText;
        }
        return merged;
    }

    private async Task<CourseUndoResult> FinalizeUndoTransactionAsync(
        string courseId,
        CourseEditUndoRecordPayload tx,
        CourseEditPlanPayload plan,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var courseDir = _courseRepository.GetCourseDirectory(courseId);
        var updatedFiles = new List<CourseUndoFileEntryPayload>(tx.Files.Count);

        foreach (var f in tx.Files)
        {
            if (f.Applied)
            {
                updatedFiles.Add(f);
                continue;
            }

            // 不能直接回放日志中的文本。崩溃后用户可能又改了文件，也可能上次已写入但还没记下进度。
            var current = await ReadBeforeAsync(courseId, f.RelativePath, cancellationToken).ConfigureAwait(false);
            var manifest = await GetManifestAsync(courseId, cancellationToken).ConfigureAwait(false);
            var conflicts = new List<MergeConflictPayload>();
            var changes = plan.Items.Where(i => i.Status == "applied" && i.RelativePath == f.RelativePath);
            var target = ReverseChanges(manifest, current, changes, conflicts);
            var baseline = Hash(current);
            if (target != FormatForReview(current))
            {
                try
                {
                    await SaveTargetAsync(courseId, f.RelativePath, target, baseline, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is JsonException or InvalidDataException)
                {
                    // 逐行合并若不再构成合法的课、题、卡，整份文件保持用户版本。
                    target = current;
                    conflicts.Add(new(f.RelativePath, 1, [], [], "合并后的内容未通过校验，已保留原文件。"));
                }
            }
            var applied = f with { Applied = true, TargetMergedText = target, BaselineHash = baseline };
            updatedFiles.Add(applied);
            // 逐文件回写事务进度，确保任意时刻中断都可幂等恢复。
            tx = tx with { Files = [.. updatedFiles, .. tx.Files.Skip(updatedFiles.Count)],
                Conflicts = [.. tx.Conflicts.Where(c => c.RelativePath != f.RelativePath), .. conflicts] };
            await SaveUndoRecordAsync(courseId, tx, cancellationToken).ConfigureAwait(false);
        }

        var undoSha = _gitService?.CommitCourseSnapshot(courseDir, $"undo: revert edit plan {tx.PlanId}");
        var status = tx.Conflicts.Count > 0
            ? LearnFastDomainConstants.UndoTransactionStatuses.CompletedWithConflicts
            : LearnFastDomainConstants.UndoTransactionStatuses.Completed;

        var doneTx = tx with
        {
            Files = updatedFiles,
            Status = status,
            UndoCommitSha = undoSha,
            CompletedAtUtc = now
        };
        // 先关闭计划，避免事务结束后崩溃又允许重放同一撤销。
        await SavePlanAsync(courseId, plan with { Status = LearnFastDomainConstants.CourseEditPlanStatuses.Undone,
            UpdatedAtUtc = now }, cancellationToken).ConfigureAwait(false);
        await SaveUndoRecordAsync(courseId, doneTx, cancellationToken).ConfigureAwait(false);

        var msg = tx.Conflicts.Count > 0
            ? $"已完成撤销，但有 {tx.Conflicts.Count} 处与您的后续修改冲突，已保留您的版本。"
            : "已安全撤销本次增量改课，并生成新版本提交。";
        return new CourseUndoResult(true, status, msg, tx.Conflicts, undoSha);
    }

    private async Task<CourseEditPlanPayload?> LoadPlanAsync(string courseId, string planId, CancellationToken ct)
    {
        PathSandbox.ValidateSafeIdentifier(planId, nameof(planId));
        var path = PathSandbox.ResolveSafePath(_courseRepository.GetCourseDirectory(courseId), $"edits/{planId}.json");
        var res = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.CourseEditPlanPayload, ct).ConfigureAwait(false);
        if (res.Value is not { } plan) return null;
        if (res.RecoveredFromBackup || plan.PlanId != planId || plan.CourseId != courseId ||
            plan.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion ||
            string.IsNullOrEmpty(plan.UserInstruction) || plan.Items is not { Count: > 0 }
            || plan.Items.Any(i => i is null || string.IsNullOrEmpty(i.ItemId) || string.IsNullOrEmpty(i.RelativePath)
                || i.BeforeText is null || i.ProposedText is null || i.DiffLines is null || i.DiffLines.Any(line => line is null))
            || plan.Items.Select(i => i.ItemId).Distinct(StringComparer.Ordinal).Count() != plan.Items.Count)
            throw new InvalidDataException("改课计划与文件身份或版本不符。");
        try
        {
            // 在任何项目落盘前先检查所有前像。避免损坏的后续项目导致本次计划只写入一部分。
            foreach (var item in plan.Items)
            {
                if (item.BaselineHash != Hash(item.BeforeText!)) throw new InvalidDataException("计划文件的基线无效。");
                if (item.RelativePath != "course.json") _ = ReadTopic(item.BeforeText!, item.TopicId);
            }
            // 仅展示由真实前后像重算的差异。旧计划的截断预览也能在新版本中完整查阅。
            return plan with { Items = plan.Items.Select(item => item with
            {
                DiffLines = ThreeWayMergeEngine.BuildLineDiff(FormatForReview(item.BeforeText!), FormatForReview(item.ProposedText!), int.MaxValue)
            }).ToArray() };
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("改课计划中的课程内容已损坏。", ex);
        }
    }

    private async Task SavePlanAsync(string courseId, CourseEditPlanPayload plan, CancellationToken ct)
    {
        PathSandbox.ValidateSafeIdentifier(plan.PlanId, nameof(plan.PlanId));
        var path = PathSandbox.ResolveSafePath(_courseRepository.GetCourseDirectory(courseId), $"edits/{plan.PlanId}.json");
        await AtomicJsonStore.WriteAsync(
            path,
            plan,
            ContractsJsonContext.Default.CourseEditPlanPayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion,
            plan.SchemaVersion,
            expectedBaselineHash: null,
            ct).ConfigureAwait(false);
    }

    private async Task SaveUndoRecordAsync(string courseId, CourseEditUndoRecordPayload record, CancellationToken ct)
    {
        PathSandbox.ValidateSafeIdentifier(record.UndoId, nameof(record.UndoId));
        var path = PathSandbox.ResolveSafePath(_courseRepository.GetCourseDirectory(courseId), $"edits/{record.UndoId}.json");
        await AtomicJsonStore.WriteAsync(
            path,
            record,
            ContractsJsonContext.Default.CourseEditUndoRecordPayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion,
            record.SchemaVersion,
            expectedBaselineHash: null,
            ct).ConfigureAwait(false);
    }
}
