using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Editing;
using LearnFast.Core.Security;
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
public sealed class CourseEditService : ICourseEditService
{
    private readonly ICourseRepository _courseRepository;
    private readonly IGradingEngine _gradingEngine;
    private readonly ICourseGitService? _gitService;

    public CourseEditService(
        ICourseRepository courseRepository,
        IGradingEngine gradingEngine,
        ICourseGitService? gitService = null)
    {
        ArgumentNullException.ThrowIfNull(courseRepository);
        ArgumentNullException.ThrowIfNull(gradingEngine);
        _courseRepository = courseRepository;
        _gradingEngine = gradingEngine;
        _gitService = gitService;
    }

    public async Task<CourseEditPlanPayload> CreatePlanAsync(
        string courseId,
        string userInstruction,
        string? activeTopicId = null,
        string approvalMode = "manual",
        string? requestedOperation = null,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(courseId);
        ArgumentException.ThrowIfNullOrWhiteSpace(userInstruction);

        var now = utcNow ?? DateTimeOffset.UtcNow;
        var manifest = await _courseRepository.LoadManifestAsync(courseId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"课程 {courseId} 不存在。");

        var targetTopicId = !string.IsNullOrWhiteSpace(activeTopicId)
            ? activeTopicId
            : manifest.Topics.FirstOrDefault()?.Id
                ?? throw new InvalidOperationException($"课程 {courseId} 尚无主题可供改课。");

        var hasUntrusted = string.Equals(manifest.Origin, LearnFastDomainConstants.CourseOrigins.External, StringComparison.OrdinalIgnoreCase);
        var planId = $"edit-{Guid.NewGuid():N}"[..13];
        var topic = await _courseRepository.LoadTopicAsync(courseId, targetTopicId, cancellationToken).ConfigureAwait(false)
            ?? new TopicFilePayload { TopicId = targetTopicId };

        var courseDir = _courseRepository.GetCourseDirectory(courseId);
        var relPath = $"topics/{targetTopicId}.json";
        var absTopicPath = ResolveAllowedCourseTarget(courseDir, relPath);
        var beforeText = File.Exists(absTopicPath)
            ? ThreeWayMergeEngine.NormalizeLineEndings(await File.ReadAllTextAsync(absTopicPath, cancellationToken).ConfigureAwait(false))
            : ThreeWayMergeEngine.NormalizeLineEndings(JsonSerializer.Serialize(topic, ContractsJsonContext.Default.TopicFilePayload));
        var baselineHash = File.Exists(absTopicPath)
            ? AtomicJsonStore.ComputeNormalizedSha256(await File.ReadAllBytesAsync(absTopicPath, cancellationToken).ConfigureAwait(false))
            : null;

        // 基线规划逻辑：依据显式操作类型生成经答案自检的草案（不从中文文本猜测语义）。
        var items = BuildDeterministicPlanItems(planId, targetTopicId, relPath, topic, beforeText, baselineHash, userInstruction, approvalMode, requestedOperation, hasUntrusted);

        var plan = new CourseEditPlanPayload
        {
            PlanId = planId,
            CourseId = courseId,
            UserInstruction = userInstruction.Trim(),
            ApprovalMode = string.Equals(approvalMode, "auto", StringComparison.OrdinalIgnoreCase) ? "auto" : "manual",
            Status = LearnFastDomainConstants.CourseEditPlanStatuses.AwaitingApproval,
            Items = items,
            HasUntrustedInput = hasUntrusted,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        await SavePlanAsync(courseId, plan, cancellationToken).ConfigureAwait(false);
        return plan;
    }

    public async Task<CourseEditPlanPayload> ApplyPlanAsync(
        string courseId,
        string planId,
        IReadOnlySet<string> approvedItemIds,
        bool doubleConfirmedForOverwriteOrUntrusted = false,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var plan = await LoadPlanAsync(courseId, planId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"改课计划 {planId} 不存在。");

        if (plan.Status is LearnFastDomainConstants.CourseEditPlanStatuses.Abandoned
            or LearnFastDomainConstants.CourseEditPlanStatuses.Undone)
        {
            return plan;
        }

        var courseDir = _courseRepository.GetCourseDirectory(courseId);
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

            var isAddOp = item.Operation is LearnFastDomainConstants.CourseEditOperations.AddExercise
                or LearnFastDomainConstants.CourseEditOperations.AddCard;
            var autoAllowed = string.Equals(plan.ApprovalMode, "auto", StringComparison.OrdinalIgnoreCase)
                && isAddOp
                && !plan.HasUntrustedInput;

            if (!autoAllowed && !approvedItemIds.Contains(item.ItemId))
            {
                updatedItems.Add(item with { Status = "skipped" });
                continue;
            }

            var requiresDoubleConfirm = plan.HasUntrustedInput || !isAddOp;
            if (requiresDoubleConfirm && !doubleConfirmedForOverwriteOrUntrusted)
            {
                updatedItems.Add(item with { Status = "awaiting_confirm", ErrorMessage = "覆盖、删除或外部来源改课须完成二次确认。" });
                anyPending = true;
                continue;
            }

            var absPath = ResolveAllowedCourseTarget(courseDir, item.RelativePath);
            if (item.BaselineHash is not null && File.Exists(absPath))
            {
                var actualHash = AtomicJsonStore.ComputeNormalizedSha256(await File.ReadAllBytesAsync(absPath, cancellationToken).ConfigureAwait(false));
                if (!string.Equals(actualHash, item.BaselineHash, StringComparison.OrdinalIgnoreCase))
                {
                    updatedItems.Add(item with { Status = "conflicted", ErrorMessage = "文件已被外部修改（基线哈希不一致），已拒绝覆盖。" });
                    anyConflicted = true;
                    continue;
                }
            }

            if (string.IsNullOrWhiteSpace(item.ProposedText))
            {
                updatedItems.Add(item with { Status = "failed", ErrorMessage = "计划项缺少目标内容。" });
                continue;
            }

            try
            {
                if (item.RelativePath.StartsWith("topics/", StringComparison.OrdinalIgnoreCase))
                {
                    var proposedTopic = JsonSerializer.Deserialize(item.ProposedText, ContractsJsonContext.Default.TopicFilePayload);
                    if (proposedTopic is null)
                    {
                        updatedItems.Add(item with { Status = "failed", ErrorMessage = "主题 JSON 解析失败。" });
                        continue;
                    }

                    // 再次运行答案自检守住不变量 4。
                    var badExercise = proposedTopic.Exercises
                        .Select(ex => (ex.Id, Check: _gradingEngine.SelfCheckAnswerKey(ex)))
                        .FirstOrDefault(r => r.Check.Outcome != LearnFastDomainConstants.GradingOutcomes.Correct);
                    if (badExercise.Id is not null)
                    {
                        updatedItems.Add(item with { Status = "failed", ErrorMessage = $"题目 {badExercise.Id} 答案自检未通过：{badExercise.Check.Feedback}" });
                        continue;
                    }

                    await _courseRepository.SaveTopicAsync(courseId, proposedTopic, item.BaselineHash, cancellationToken).ConfigureAwait(false);
                }
                else if (string.Equals(item.RelativePath, "course.json", StringComparison.OrdinalIgnoreCase))
                {
                    var proposedManifest = JsonSerializer.Deserialize(item.ProposedText, ContractsJsonContext.Default.CourseManifestPayload);
                    if (proposedManifest is null)
                    {
                        updatedItems.Add(item with { Status = "failed", ErrorMessage = "课程清单 JSON 解析失败。" });
                        continue;
                    }

                    await _courseRepository.SaveManifestAsync(proposedManifest, item.BaselineHash, cancellationToken).ConfigureAwait(false);
                }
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
            commitSha = _gitService?.CommitCourseSnapshot(courseDir, $"edit: {plan.PlanId} - {plan.UserInstruction}");
        }

        var nextStatus = anyPending || anyConflicted
            ? LearnFastDomainConstants.CourseEditPlanStatuses.Partial
            : LearnFastDomainConstants.CourseEditPlanStatuses.Completed;

        var updatedPlan = plan with
        {
            Items = updatedItems,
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
        var plan = await LoadPlanAsync(courseId, planId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"改课计划 {planId} 不存在。");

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
        var plan = await LoadPlanAsync(courseId, planId, cancellationToken).ConfigureAwait(false);
        if (plan is null)
        {
            return new CourseUndoResult(false, "not_found", $"改课计划 {planId} 不存在。", []);
        }

        var appliedItems = plan.Items.Where(i => i.Status == "applied" && i.BeforeText is not null && i.ProposedText is not null).ToList();
        if (appliedItems.Count == 0)
        {
            return new CourseUndoResult(false, "nothing_to_undo", "该计划没有可撤销的已应用更改。", []);
        }

        var courseDir = _courseRepository.GetCourseDirectory(courseId);
        var fileEntries = new List<CourseUndoFileEntryPayload>();
        var conflicts = new List<MergeConflictPayload>();

        foreach (var group in appliedItems.GroupBy(i => i.RelativePath, StringComparer.OrdinalIgnoreCase))
        {
            var absPath = ResolveAllowedCourseTarget(courseDir, group.Key);
            var currentText = File.Exists(absPath)
                ? ThreeWayMergeEngine.NormalizeLineEndings(await File.ReadAllTextAsync(absPath, cancellationToken).ConfigureAwait(false))
                : string.Empty;

            // 同文件有多条顺序改动时，倒序执行三方合并撤销。
            var merged = currentText;
            foreach (var item in group.AsEnumerable().Reverse())
            {
                var step = ThreeWayMergeEngine.MergeUndo(group.Key, item.BeforeText!, item.ProposedText!, merged);
                merged = step.MergedText;
                if (step.HadConflicts)
                {
                    conflicts.AddRange(step.Conflicts);
                }
            }

            fileEntries.Add(new CourseUndoFileEntryPayload(group.Key, merged, Applied: false));
        }

        // 先落盘 in_progress 事务记录，再写课程文件：中途崩溃时下次启动可回滚到底。
        var undoId = $"undo-{Guid.NewGuid():N}"[..13];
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
        foreach (var file in Directory.EnumerateFiles(editsDir, "undo-*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var res = await AtomicJsonStore.ReadAsync(
                file,
                ContractsJsonContext.Default.CourseEditUndoRecordPayload,
                cancellationToken).ConfigureAwait(false);
            var tx = res.Value;
            if (tx is null || tx.Status != LearnFastDomainConstants.UndoTransactionStatuses.InProgress)
            {
                continue;
            }

            var plan = await LoadPlanAsync(courseId, tx.PlanId, cancellationToken).ConfigureAwait(false);
            await FinalizeUndoTransactionAsync(courseId, tx, plan, DateTimeOffset.UtcNow, cancellationToken).ConfigureAwait(false);
            recovered++;
        }

        return recovered;
    }

    public async Task<IReadOnlyList<CourseEditPlanPayload>> ListPlansAsync(string courseId, CancellationToken cancellationToken = default)
    {
        var editsDir = PathSandbox.ResolveSafePath(_courseRepository.GetCourseDirectory(courseId), "edits");
        if (!Directory.Exists(editsDir))
        {
            return [];
        }

        var plans = new List<CourseEditPlanPayload>();
        foreach (var file in Directory.EnumerateFiles(editsDir, "edit-*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            var res = await AtomicJsonStore.ReadAsync(
                file,
                ContractsJsonContext.Default.CourseEditPlanPayload,
                cancellationToken).ConfigureAwait(false);
            if (res.Value is not null)
            {
                plans.Add(res.Value);
            }
        }

        return plans.OrderByDescending(p => p.UpdatedAtUtc).ToList();
    }

    private async Task<CourseUndoResult> FinalizeUndoTransactionAsync(
        string courseId,
        CourseEditUndoRecordPayload tx,
        CourseEditPlanPayload? plan,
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

            var absPath = ResolveAllowedCourseTarget(courseDir, f.RelativePath);
            var bytes = System.Text.Encoding.UTF8.GetBytes(f.TargetMergedText);
            await AtomicJsonStore.WriteBytesAtomicAsync(
                absPath,
                bytes,
                LearnFastDomainConstants.CurrentCourseSchemaVersion,
                cancellationToken).ConfigureAwait(false);

            var applied = f with { Applied = true };
            updatedFiles.Add(applied);
            // 逐文件回写事务进度，确保任意时刻中断都可幂等恢复。
            tx = tx with { Files = [.. updatedFiles, .. tx.Files.Skip(updatedFiles.Count)] };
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
        await SaveUndoRecordAsync(courseId, doneTx, cancellationToken).ConfigureAwait(false);

        if (plan is not null)
        {
            await SavePlanAsync(
                courseId,
                plan with { Status = LearnFastDomainConstants.CourseEditPlanStatuses.Undone, UpdatedAtUtc = now },
                cancellationToken).ConfigureAwait(false);
        }

        var msg = tx.Conflicts.Count > 0
            ? $"已完成撤销，但有 {tx.Conflicts.Count} 处与您的后续修改冲突，已保留您的版本。"
            : "已安全撤销本次增量改课，并生成新版本提交。";
        return new CourseUndoResult(true, status, msg, tx.Conflicts, undoSha);
    }

    private static List<CourseEditItemPayload> BuildDeterministicPlanItems(
        string planId,
        string topicId,
        string relPath,
        TopicFilePayload topic,
        string beforeText,
        string? baselineHash,
        string instruction,
        string approvalMode,
        string? requestedOperation,
        bool hasUntrusted)
    {
        var items = new List<CourseEditItemPayload>();
        var wantsUpdate = string.Equals(requestedOperation, LearnFastDomainConstants.CourseEditOperations.UpdateExercise, StringComparison.OrdinalIgnoreCase);

        if (wantsUpdate && topic.Exercises.Count > 0)
        {
            var first = topic.Exercises[0];
            var updatedEx = first with { Difficulty = Math.Min(5, first.Difficulty + 1), Prompt = first.Prompt + "（进阶）" };
            var nextExercises = topic.Exercises.Select((e, i) => i == 0 ? updatedEx : e).ToList();
            var proposedTopic = topic with { Exercises = nextExercises };
            var afterText = ThreeWayMergeEngine.NormalizeLineEndings(JsonSerializer.Serialize(proposedTopic, ContractsJsonContext.Default.TopicFilePayload));
            items.Add(new CourseEditItemPayload
            {
                ItemId = $"{planId}-i1",
                TopicId = topicId,
                RelativePath = relPath,
                Operation = LearnFastDomainConstants.CourseEditOperations.UpdateExercise,
                Summary = $"更新现有练习 {first.Id} 的难度与题面（覆盖需确认）",
                BaselineHash = baselineHash,
                BeforeText = beforeText,
                ProposedText = afterText,
                DiffLines = ThreeWayMergeEngine.BuildLineDiff(beforeText, afterText),
                RequiresConfirm = true
            });
        }
        else
        {
            var nextIndex = topic.Exercises.Count + 1;
            var newId = $"e_{planId}_{nextIndex:00}";
            // 与 BuiltinSampleCourseFactory 一致：用 JsonDocument 直接构造并立即释放，避免反射路径（IL2026/IL3050）与池化缓冲泄漏。
            JsonElement answerEl;
            using (var ansDoc = JsonDocument.Parse("60"))
            {
                answerEl = ansDoc.RootElement.Clone();
            }

            var added = new ExercisePayload
            {
                Id = newId,
                Type = LearnFastDomainConstants.ExerciseTypes.Numeric,
                TopicId = topicId,
                Difficulty = 3,
                Prompt = $"【增量练习】根据「{instruction.Trim()}」计算 120° 的参考角（单位：度）。",
                Answer = answerEl,
                Tolerance = 0.01,
                Unit = "度",
                Hints = ["第二象限角的参考角为 180° - θ。"],
                Solution = "180° - 120° = 60°。",
                Review = new ExerciseReviewPayload { Status = "pending" }
            };
            var proposedTopic = topic with { Exercises = [.. topic.Exercises, added] };
            var afterText = ThreeWayMergeEngine.NormalizeLineEndings(JsonSerializer.Serialize(proposedTopic, ContractsJsonContext.Default.TopicFilePayload));
            var requiresConfirm = hasUntrusted || !string.Equals(approvalMode, "auto", StringComparison.OrdinalIgnoreCase);

            items.Add(new CourseEditItemPayload
            {
                ItemId = $"{planId}-i1",
                TopicId = topicId,
                RelativePath = relPath,
                Operation = LearnFastDomainConstants.CourseEditOperations.AddExercise,
                Summary = $"向主题 {topicId} 新增练习题 {newId}",
                BaselineHash = baselineHash,
                BeforeText = beforeText,
                ProposedText = afterText,
                DiffLines = ThreeWayMergeEngine.BuildLineDiff(beforeText, afterText),
                RequiresConfirm = requiresConfirm
            });
        }

        return items;
    }

    private static string ResolveAllowedCourseTarget(string courseDir, string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var allowed = string.Equals(normalized, "course.json", StringComparison.OrdinalIgnoreCase)
            || (normalized.StartsWith("topics/", StringComparison.OrdinalIgnoreCase)
                && normalized.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        if (!allowed)
        {
            throw new InvalidOperationException($"增量改课禁止修改路径：{relativePath}（仅允许 course.json 或 topics/*.json）。");
        }

        return PathSandbox.ResolveSafePath(courseDir, normalized);
    }

    private async Task<CourseEditPlanPayload?> LoadPlanAsync(string courseId, string planId, CancellationToken ct)
    {
        PathSandbox.ValidateSafeIdentifier(planId, nameof(planId));
        var path = PathSandbox.ResolveSafePath(_courseRepository.GetCourseDirectory(courseId), $"edits/{planId}.json");
        var res = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.CourseEditPlanPayload, ct).ConfigureAwait(false);
        return res.Value;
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
