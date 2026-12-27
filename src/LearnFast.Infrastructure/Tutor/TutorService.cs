using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Security;
using LearnFast.Core.Tutor;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Tutor;

/// <summary>
/// 二期 M2.1 导师服务实现：整合混合/词法检索、轻量记忆共用挑选、回合信任升级、临时旁问与一次性审批卡片。
/// </summary>
/// <remarks>
/// 1) 任何状态修改（保存题目、写入记忆、修改目标、批量清除记忆）都不会由模型直接执行，必须经用户审批；
/// 2) 当课程 <c>origin == "external"</c> 或回合内读取了 <c>trust_level == "external_untrusted"</c> 的资料时，
///    审批卡片自动置 <c>RequiresDoubleConfirm = true</c>；敏感记忆与批量清除同样强制二次确认；
/// 3) 旁问模式不传工具、不注入记忆、不写主对话历史；用户点击另存后才创建独立主对话文件。
/// </remarks>
public sealed class TutorService : ITutorService
{
    public static readonly TimeSpan DefaultApprovalTimeout = TimeSpan.FromMinutes(2);

    private readonly ICourseRepository _courseRepository;
    private readonly IRetrievalService _retrievalService;
    private readonly IMemoryStoreRepository _memoryRepository;
    private readonly ITutorConversationRepository _conversationRepository;
    private readonly ITutorRoleRunner _roleRunner;
    private readonly IGradingEngine _gradingEngine;
    private readonly ICourseGitService? _gitService;
    private readonly Func<CapabilityProfile> _capabilityProvider;
    private readonly TimeSpan _approvalTimeout;

    private const int MaxPendingApprovals = 256;
    private readonly Dictionary<string, TutorApprovalRequestPayload> _pendingApprovals = new(StringComparer.Ordinal);
    private readonly Lock _approvalLock = new();

    public TutorService(
        ICourseRepository courseRepository,
        IRetrievalService retrievalService,
        IMemoryStoreRepository memoryRepository,
        ITutorConversationRepository conversationRepository,
        ITutorRoleRunner roleRunner,
        IGradingEngine gradingEngine,
        Func<CapabilityProfile> capabilityProvider,
        ICourseGitService? gitService = null,
        TimeSpan? approvalTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(courseRepository);
        ArgumentNullException.ThrowIfNull(retrievalService);
        ArgumentNullException.ThrowIfNull(memoryRepository);
        ArgumentNullException.ThrowIfNull(conversationRepository);
        ArgumentNullException.ThrowIfNull(roleRunner);
        ArgumentNullException.ThrowIfNull(gradingEngine);
        ArgumentNullException.ThrowIfNull(capabilityProvider);

        _courseRepository = courseRepository;
        _retrievalService = retrievalService;
        _memoryRepository = memoryRepository;
        _conversationRepository = conversationRepository;
        _roleRunner = roleRunner;
        _gradingEngine = gradingEngine;
        _capabilityProvider = capabilityProvider;
        _gitService = gitService;
        _approvalTimeout = approvalTimeout ?? DefaultApprovalTimeout;
    }

    public async Task<MemorySelectionPreviewPayload> PreviewMemorySelectionAsync(
        string courseId,
        string? activeTopicId,
        DateTimeOffset utcNow,
        bool includeSensitiveWithConsent = false,
        int maxChars = MemorySelectionPolicy.DefaultMaxChars,
        CancellationToken cancellationToken = default)
    {
        var (store, _) = await _memoryRepository.LoadAsync(cancellationToken).ConfigureAwait(false);
        return MemorySelectionPolicy.Select(
            store.Entries,
            courseId,
            activeTopicId,
            utcNow,
            includeSensitiveWithConsent,
            maxChars);
    }

    public async Task<TutorTurnResultPayload> SendTurnAsync(
        TutorTurnRequestPayload request,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default,
        Action<string>? onTextDelta = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.IsSideQuestion)
        {
            return await AskSideQuestionAsync(request, utcNow, cancellationToken).ConfigureAwait(false);
        }

        var now = utcNow ?? DateTimeOffset.UtcNow;
        var manifest = await _courseRepository.LoadManifestAsync(request.CourseId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"课程 {request.CourseId} 不存在。");

        var memoryPreview = await PreviewMemorySelectionAsync(
            request.CourseId,
            request.ActiveTopicId,
            now,
            includeSensitiveWithConsent: false,
            MemorySelectionPolicy.DefaultMaxChars,
            cancellationToken).ConfigureAwait(false);

        var existingConv = await _conversationRepository.LoadAsync(request.CourseId, request.ConversationId, cancellationToken).ConfigureAwait(false);
        var history = existingConv?.Messages ?? [];
        var callbacks = await BuildReadCallbacksAsync(manifest, request.CourseId, cancellationToken).ConfigureAwait(false);

        var roleRequest = new TutorRoleRequest
        {
            ConversationId = request.ConversationId,
            CourseId = request.CourseId,
            CourseOrigin = manifest.Origin,
            UserPrompt = request.UserPrompt,
            Capabilities = _capabilityProvider(),
            History = history,
            OnTextDelta = onTextDelta,
            SelectedMemories = memoryPreview.IncludedEntries,
            ActiveTopicId = request.ActiveTopicId,
            ActiveExerciseId = request.ActiveExerciseId,
            ActiveExercisePrompt = request.ActiveExercisePrompt,
            StudentAttempt = request.StudentAttempt,
            IsSideQuestion = false,
            AllowMemoryWriteProposal = request.AllowMemoryWriteProposal,
            UtcNow = now
        };

        var execResult = await _roleRunner.RunTurnAsync(roleRequest, callbacks, cancellationToken).ConfigureAwait(false);
        var approvals = await MaterializeApprovalsAsync(manifest, execResult.Proposals, execResult.TurnHasUntrustedExternalInput, now, cancellationToken).ConfigureAwait(false);

        var userMsg = new TutorMessagePayload
        {
            MessageId = $"u-{Guid.NewGuid():N}",
            Role = "user",
            Text = request.UserPrompt,
            CreatedAtUtc = now
        };

        var assistantMsg = new TutorMessagePayload
        {
            MessageId = $"a-{Guid.NewGuid():N}",
            Role = "assistant",
            Text = execResult.ReplyText,
            Citations = execResult.VerifiedCitations,
            ProposedExercise = execResult.ProposedExercise,
            PendingApprovals = approvals,
            HasUntrustedExternalInput = execResult.TurnHasUntrustedExternalInput,
            CreatedAtUtc = now
        };

        var updatedConv = new TutorConversationPayload
        {
            ConversationId = request.ConversationId,
            CourseId = request.CourseId,
            Mode = LearnFastDomainConstants.TutorSessionModes.Main,
            Title = existingConv?.Title ?? (request.UserPrompt.Length > 24 ? request.UserPrompt[..24] : request.UserPrompt),
            Messages = [.. history, userMsg, assistantMsg],
            UpdatedAtUtc = now
        };
        await _conversationRepository.SaveAsync(updatedConv, cancellationToken).ConfigureAwait(false);

        return new TutorTurnResultPayload
        {
            ConversationId = request.ConversationId,
            Mode = LearnFastDomainConstants.TutorSessionModes.Main,
            ReplyText = execResult.ReplyText,
            Citations = execResult.VerifiedCitations,
            ProposedExercise = execResult.ProposedExercise,
            PendingApprovals = approvals,
            MemoryPreview = memoryPreview,
            TurnHasUntrustedExternalInput = execResult.TurnHasUntrustedExternalInput,
            UsedHybridRetrieval = execResult.UsedHybridRetrieval,
            EndReason = execResult.EndReason,
            ErrorMessage = execResult.ErrorMessage,
            RejectedCitationCount = execResult.RejectedCitationCount
        };
    }

    public async Task<TutorTurnResultPayload> AskSideQuestionAsync(
        TutorTurnRequestPayload request,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var manifest = await _courseRepository.LoadManifestAsync(request.CourseId, cancellationToken).ConfigureAwait(false);
        var emptyMemory = new MemorySelectionPreviewPayload([], [], 0, 0);
        var noToolsCallbacks = new TutorReadOnlyToolCallbacks(
            (_, _) => Task.FromResult((string.Empty, (IReadOnlyList<TutorCitationPayload>)[], false, false)),
            (_, _) => Task.FromResult((string.Empty, (IReadOnlyList<TutorCitationPayload>)[], false)));

        var roleRequest = new TutorRoleRequest
        {
            ConversationId = request.ConversationId,
            CourseId = request.CourseId,
            CourseOrigin = manifest?.Origin ?? LearnFastDomainConstants.CourseOrigins.Local,
            UserPrompt = request.UserPrompt,
            Capabilities = _capabilityProvider(),
            History = [],
            SelectedMemories = [],
            SideQuestionExcerpt = request.SideQuestionExcerpt,
            IsSideQuestion = true,
            AllowMemoryWriteProposal = false,
            UtcNow = now
        };

        // 旁问严禁落盘：不调用 _conversationRepository.SaveAsync，也不登记任何审批卡片。
        var execResult = await _roleRunner.RunTurnAsync(roleRequest, noToolsCallbacks, cancellationToken).ConfigureAwait(false);
        return new TutorTurnResultPayload
        {
            ConversationId = request.ConversationId,
            Mode = LearnFastDomainConstants.TutorSessionModes.SideQuestion,
            ReplyText = execResult.ReplyText,
            Citations = [],
            PendingApprovals = [],
            MemoryPreview = emptyMemory,
            TurnHasUntrustedExternalInput = execResult.TurnHasUntrustedExternalInput,
            UsedHybridRetrieval = false,
            EndReason = execResult.EndReason,
            ErrorMessage = execResult.ErrorMessage,
            RejectedCitationCount = execResult.RejectedCitationCount
        };
    }

    public async Task<TutorConversationPayload> PromoteSideQuestionAsync(
        string courseId,
        string title,
        string anchorExcerpt,
        IReadOnlyList<TutorMessagePayload> messages,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var conv = new TutorConversationPayload
        {
            ConversationId = $"conv-{Guid.NewGuid():N}",
            CourseId = courseId,
            Mode = LearnFastDomainConstants.TutorSessionModes.Main,
            Title = string.IsNullOrWhiteSpace(title) ? "由旁问另存的对话" : title.Trim(),
            AnchorExcerpt = anchorExcerpt,
            Messages = messages.ToList(),
            UpdatedAtUtc = now
        };
        await _conversationRepository.SaveAsync(conv, cancellationToken).ConfigureAwait(false);
        return conv;
    }

    public Task<TutorApprovalRequestPayload> RequestBulkClearMemoryAsync(
        string? layerFilter = null,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var approval = new TutorApprovalRequestPayload
        {
            ApprovalId = $"apr-{Guid.NewGuid():N}",
            Kind = LearnFastDomainConstants.TutorApprovalKinds.BulkClearMemory,
            Title = "批量清除学习记忆（需二次确认）",
            Summary = string.IsNullOrWhiteSpace(layerFilter) ? "清空全部三层学习记忆" : $"清空记忆层 {layerFilter}",
            ClearLayerFilter = layerFilter,
            RequiresDoubleConfirm = true,
            CreatedAtUtc = now,
            ExpiresAtUtc = now.Add(_approvalTimeout),
            Status = LearnFastDomainConstants.ApprovalStatuses.Pending
        };

        lock (_approvalLock)
        {
            _pendingApprovals[approval.ApprovalId] = approval;
        }

        return Task.FromResult(approval);
    }

    public async Task<TutorApprovalResolution> ResolveApprovalAsync(
        string approvalId,
        bool approved,
        bool doubleConfirmed = false,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        TutorApprovalRequestPayload approval;
        lock (_approvalLock)
        {
            if (!_pendingApprovals.TryGetValue(approvalId, out var found))
            {
                return new TutorApprovalResolution(false, "not_found", "审批请求不存在或已被处理。");
            }

            if (found.Status != LearnFastDomainConstants.ApprovalStatuses.Pending)
            {
                return new TutorApprovalResolution(false, found.Status, "审批令牌只能使用一次，不可重复执行。");
            }

            if (now > found.ExpiresAtUtc)
            {
                _pendingApprovals[approvalId] = found with { Status = LearnFastDomainConstants.ApprovalStatuses.Expired };
                return new TutorApprovalResolution(false, LearnFastDomainConstants.ApprovalStatuses.Expired, "审批已超时，默认拒绝。");
            }

            if (!approved)
            {
                _pendingApprovals[approvalId] = found with { Status = LearnFastDomainConstants.ApprovalStatuses.Rejected };
                return new TutorApprovalResolution(true, LearnFastDomainConstants.ApprovalStatuses.Rejected, "已拒绝此变更请求。");
            }

            if (found.RequiresDoubleConfirm && !doubleConfirmed)
            {
                // 保持 pending 状态等待用户明确二次确认，绝不以单次点击绕过升级审批。
                return new TutorApprovalResolution(false, "double_confirm_required", "该操作涉及敏感记忆、批量清除或外部不可信回合，请完成二次确认。");
            }

            approval = found with { Status = LearnFastDomainConstants.ApprovalStatuses.Approved };
            _pendingApprovals[approvalId] = approval;
        }

        try
        {
            return approval.Kind switch
            {
                LearnFastDomainConstants.TutorApprovalKinds.WriteMemory => await ApplyWriteMemoryAsync(approval, now, cancellationToken).ConfigureAwait(false),
                LearnFastDomainConstants.TutorApprovalKinds.BulkClearMemory => await ApplyBulkClearMemoryAsync(approval, cancellationToken).ConfigureAwait(false),
                LearnFastDomainConstants.TutorApprovalKinds.SaveExercise => await ApplySaveExerciseAsync(approval, cancellationToken).ConfigureAwait(false),
                LearnFastDomainConstants.TutorApprovalKinds.UpdateGoal => await ApplyUpdateGoalAsync(approval, cancellationToken).ConfigureAwait(false),
                _ => new TutorApprovalResolution(false, "unsupported_kind", $"未知审批类型：{approval.Kind}")
            };
        }
        catch (BaselineHashMismatchException ex)
        {
            return new TutorApprovalResolution(false, "baseline_conflict", ex.Message);
        }
        catch (SchemaVersionMismatchException ex)
        {
            return new TutorApprovalResolution(false, "schema_version_mismatch", ex.Message);
        }
    }

    private async Task<TutorApprovalResolution> ApplyWriteMemoryAsync(
        TutorApprovalRequestPayload approval,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var (store, baselineHash) = await _memoryRepository.LoadAsync(cancellationToken).ConfigureAwait(false);
        var entry = new MemoryEntryPayload
        {
            Id = $"mem-{Guid.NewGuid():N}",
            Layer = approval.MemoryLayer ?? LearnFastDomainConstants.MemoryLayers.CourseNote,
            CourseId = approval.MemoryLayer == LearnFastDomainConstants.MemoryLayers.Preference ? null : approval.TargetCourseId,
            TopicIds = string.IsNullOrWhiteSpace(approval.TopicId) ? [] : [approval.TopicId],
            Content = approval.MemoryContent ?? approval.Summary,
            Sensitive = approval.MemorySensitive,
            CreatedAtUtc = now,
            ExpiresAtUtc = approval.MemoryExpiresAtUtc
        };

        var updated = store with { Entries = [.. store.Entries, entry] };
        await _memoryRepository.SaveAsync(updated, baselineHash, cancellationToken).ConfigureAwait(false);
        return new TutorApprovalResolution(true, LearnFastDomainConstants.ApprovalStatuses.Approved, "已写入学习记忆。");
    }

    private async Task<TutorApprovalResolution> ApplyBulkClearMemoryAsync(
        TutorApprovalRequestPayload approval,
        CancellationToken cancellationToken)
    {
        var (store, baselineHash) = await _memoryRepository.LoadAsync(cancellationToken).ConfigureAwait(false);
        var remaining = string.IsNullOrWhiteSpace(approval.ClearLayerFilter)
            ? []
            : store.Entries.Where(e => !string.Equals(e.Layer, approval.ClearLayerFilter, StringComparison.Ordinal)).ToList();

        var updated = store with { Entries = remaining };
        await _memoryRepository.SaveAsync(updated, baselineHash, cancellationToken).ConfigureAwait(false);
        return new TutorApprovalResolution(true, LearnFastDomainConstants.ApprovalStatuses.Approved, "已按确认范围清除学习记忆。");
    }

    private async Task<TutorApprovalResolution> ApplySaveExerciseAsync(
        TutorApprovalRequestPayload approval,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(approval.TargetCourseId)
            || string.IsNullOrWhiteSpace(approval.TopicId)
            || approval.Exercise is null)
        {
            return new TutorApprovalResolution(false, "invalid_approval", "保存练习审批缺少课程、主题或题目数据。");
        }

        try
        {
            PathSandbox.ValidateSafeIdentifier(approval.TopicId, nameof(approval.TopicId));
        }
        catch (ArgumentException ex)
        {
            return new TutorApprovalResolution(false, "invalid_topic_id", ex.Message);
        }

        var selfCheck = _gradingEngine.SelfCheckAnswerKey(approval.Exercise);
        if (selfCheck.Outcome != LearnFastDomainConstants.GradingOutcomes.Correct)
        {
            return new TutorApprovalResolution(false, "answer_self_check_failed", $"答案自检失败：{selfCheck.Feedback}");
        }

        var courseDir = _courseRepository.GetCourseDirectory(approval.TargetCourseId);
        var topicPath = PathSandbox.ResolveSafePath(courseDir, $"topics/{approval.TopicId}.json");
        if (approval.BaselineHash is not null)
        {
            var actualHash = await ComputeFileHashIfExistsAsync(topicPath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(actualHash, approval.BaselineHash, StringComparison.OrdinalIgnoreCase))
            {
                return new TutorApprovalResolution(false, "baseline_conflict", $"主题文件 {approval.TopicId}.json 已被外部修改，已拒绝覆盖。");
            }
        }

        var topic = await _courseRepository.LoadTopicAsync(approval.TargetCourseId, approval.TopicId, cancellationToken).ConfigureAwait(false)
            ?? new TopicFilePayload { TopicId = approval.TopicId };

        if (topic.Exercises.Any(e => string.Equals(e.Id, approval.Exercise.Id, StringComparison.Ordinal)))
        {
            return new TutorApprovalResolution(false, "duplicate_exercise_id", $"主题 {approval.TopicId} 中已存在编号 {approval.Exercise.Id}。");
        }

        var updated = topic with { Exercises = [.. topic.Exercises, approval.Exercise] };
        await _courseRepository.SaveTopicAsync(approval.TargetCourseId, updated, approval.BaselineHash, cancellationToken).ConfigureAwait(false);

        var sha = _gitService?.CommitCourseSnapshot(courseDir, $"tutor: add exercise {approval.Exercise.Id} to {approval.TopicId}");
        return new TutorApprovalResolution(true, LearnFastDomainConstants.ApprovalStatuses.Approved, $"已保存练习 {approval.Exercise.Id}。", sha);
    }

    private async Task<TutorApprovalResolution> ApplyUpdateGoalAsync(
        TutorApprovalRequestPayload approval,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(approval.TargetCourseId) || string.IsNullOrWhiteSpace(approval.GoalExamDate))
        {
            return new TutorApprovalResolution(false, "invalid_approval", "目标更新审批缺少课程或日期。");
        }

        var manifest = await _courseRepository.LoadManifestAsync(approval.TargetCourseId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"课程 {approval.TargetCourseId} 不存在。");

        var updated = manifest with { ExamDate = approval.GoalExamDate };
        await _courseRepository.SaveManifestAsync(updated, approval.BaselineHash, cancellationToken).ConfigureAwait(false);

        var courseDir = _courseRepository.GetCourseDirectory(approval.TargetCourseId);
        var sha = _gitService?.CommitCourseSnapshot(courseDir, $"tutor: update exam_date to {approval.GoalExamDate}");
        return new TutorApprovalResolution(true, LearnFastDomainConstants.ApprovalStatuses.Approved, $"已将考试日期更新为 {approval.GoalExamDate}。", sha);
    }

    private async Task<List<TutorApprovalRequestPayload>> MaterializeApprovalsAsync(
        CourseManifestPayload manifest,
        IReadOnlyList<TutorProposalDraft> drafts,
        bool turnWasUntrusted,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var results = new List<TutorApprovalRequestPayload>(drafts.Count);
        var courseDir = _courseRepository.GetCourseDirectory(manifest.Id);

        foreach (var draft in drafts)
        {
            var reasonCodes = new List<string>();
            var doubleConfirm = turnWasUntrusted
                || draft.MemorySensitive
                || draft.Kind == LearnFastDomainConstants.TutorApprovalKinds.BulkClearMemory;

            if (turnWasUntrusted)
            {
                reasonCodes.Add(LearnFastDomainConstants.MemoryReasonCodes.UntrustedTurnDeferred);
            }

            if (draft.MemorySensitive)
            {
                reasonCodes.Add(LearnFastDomainConstants.MemoryReasonCodes.SensitivityBlocked);
            }

            string? baselineHash = null;
            if (draft.Kind == LearnFastDomainConstants.TutorApprovalKinds.SaveExercise && !string.IsNullOrWhiteSpace(draft.TopicId))
            {
                // 严格校验 TopicId 合法性并使用路径沙箱解析，杜绝模型输出 ../ 探测任意 JSON 文件哈希。
                try
                {
                    PathSandbox.ValidateSafeIdentifier(draft.TopicId, nameof(draft.TopicId));
                    var safeTopicPath = PathSandbox.ResolveSafePath(courseDir, $"topics/{draft.TopicId}.json");
                    baselineHash = await ComputeFileHashIfExistsAsync(safeTopicPath, cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    continue;
                }
            }
            else if (draft.Kind == LearnFastDomainConstants.TutorApprovalKinds.UpdateGoal)
            {
                var safeManifestPath = PathSandbox.ResolveSafePath(courseDir, "course.json");
                baselineHash = await ComputeFileHashIfExistsAsync(safeManifestPath, cancellationToken).ConfigureAwait(false);
            }

            var approval = new TutorApprovalRequestPayload
            {
                ApprovalId = $"apr-{Guid.NewGuid():N}",
                Kind = draft.Kind,
                Title = draft.Title,
                Summary = draft.Summary,
                TargetCourseId = manifest.Id,
                TopicId = draft.TopicId,
                MemoryLayer = draft.MemoryLayer,
                MemoryContent = draft.MemoryContent,
                MemorySensitive = draft.MemorySensitive,
                MemoryExpiresAtUtc = draft.MemoryExpiresAtUtc,
                Exercise = draft.Exercise,
                GoalExamDate = draft.GoalExamDate,
                RequiresDoubleConfirm = doubleConfirm,
                TurnWasUntrusted = turnWasUntrusted,
                BaselineHash = baselineHash,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.Add(_approvalTimeout),
                Status = LearnFastDomainConstants.ApprovalStatuses.Pending,
                ReasonCodes = reasonCodes
            };

            lock (_approvalLock)
            {
                PruneApprovalsLocked(now);
                _pendingApprovals[approval.ApprovalId] = approval;
            }

            results.Add(approval);
        }

        return results;
    }

    private void PruneApprovalsLocked(DateTimeOffset now)
    {
        if (_pendingApprovals.Count < MaxPendingApprovals)
        {
            return;
        }

        var removable = _pendingApprovals
            .Where(kv => kv.Value.Status != LearnFastDomainConstants.ApprovalStatuses.Pending || kv.Value.ExpiresAtUtc <= now)
            .Select(kv => kv.Key)
            .ToList();
        foreach (var k in removable)
        {
            _pendingApprovals.Remove(k);
        }

        if (_pendingApprovals.Count >= MaxPendingApprovals)
        {
            foreach (var oldKey in _pendingApprovals.OrderBy(kv => kv.Value.CreatedAtUtc).Take(_pendingApprovals.Count - MaxPendingApprovals + 16).Select(kv => kv.Key).ToList())
            {
                _pendingApprovals.Remove(oldKey);
            }
        }
    }

    private async Task<TutorReadOnlyToolCallbacks> BuildReadCallbacksAsync(
        CourseManifestPayload manifest,
        string courseId,
        CancellationToken cancellationToken)
    {
        var sourceCache = new ConcurrentDictionary<string, SourceManifestPayload?>(StringComparer.Ordinal);

        async Task<SourceManifestPayload?> GetSourceAsync(string sourceId, CancellationToken ct)
        {
            if (sourceCache.TryGetValue(sourceId, out var cached))
            {
                return cached;
            }

            var loaded = await _courseRepository.LoadSourceAsync(courseId, sourceId, ct).ConfigureAwait(false);
            sourceCache[sourceId] = loaded;
            return loaded;
        }

        var courseIsExternal = string.Equals(manifest.Origin, LearnFastDomainConstants.CourseOrigins.External, StringComparison.OrdinalIgnoreCase);

        return new TutorReadOnlyToolCallbacks(
            async (query, ct) =>
            {
                var hits = await _retrievalService.SearchAsync(courseId, query, topK: 5, cancellationToken: ct).ConfigureAwait(false);
                var citations = new List<TutorCitationPayload>();
                var sawUntrusted = courseIsExternal;
                var usedHybrid = hits.Any(h => h.UsedVector);
                var sb = new StringBuilder();

                for (var i = 0; i < hits.Count; i++)
                {
                    var hit = hits[i];
                    var src = await GetSourceAsync(hit.SourceId, ct).ConfigureAwait(false);
                    var isTopicSeed = string.Equals(src?.SourceKind, LearnFastDomainConstants.SourceKinds.TopicSeed, StringComparison.OrdinalIgnoreCase);
                    if (string.Equals(src?.TrustLevel, LearnFastDomainConstants.TrustLevels.ExternalUntrusted, StringComparison.OrdinalIgnoreCase))
                    {
                        sawUntrusted = true;
                    }

                    var matchedKey = manifest.Citations.FirstOrDefault(kv =>
                        string.Equals(kv.Value.SourceId, hit.SourceId, StringComparison.Ordinal)
                        && (hit.Locator.Page is null || kv.Value.Locator.Page == hit.Locator.Page)).Key;
                    var citId = !string.IsNullOrWhiteSpace(matchedKey) ? matchedKey : $"c{i + 1:00}";
                    var quote = hit.Text.Length > 100 ? hit.Text[..100] : hit.Text;

                    citations.Add(new TutorCitationPayload(citId, hit.SourceId, hit.Locator, quote, FromCourseContent: false, IsTopicSeed: isTopicSeed));
                    sb.AppendLine($"\"citation_id\":\"{citId}\" source=\"{hit.SourceId}\"");
                    sb.AppendLine(PromptFenceBuilder.WrapUntrustedData(hit.Text, $"{hit.SourceId}:{hit.PageOrSegment}"));
                }

                // 索引为空时回退读取课程内既有课文本，守住基线可用（不变量 1）。
                if (hits.Count == 0)
                {
                    var fallback = await ReadCourseSnapshotAsync(manifest, courseId, null, ct).ConfigureAwait(false);
                    return (fallback.FencedJson, fallback.Citations, false, sawUntrusted || fallback.SawUntrusted);
                }

                return (sb.ToString(), citations, usedHybrid, sawUntrusted);
            },
            async (topicId, ct) =>
            {
                var result = await ReadCourseSnapshotAsync(manifest, courseId, topicId, ct).ConfigureAwait(false);
                return (result.FencedJson, result.Citations, courseIsExternal || result.SawUntrusted);
            });
    }

    private async Task<(string FencedJson, IReadOnlyList<TutorCitationPayload> Citations, bool SawUntrusted)> ReadCourseSnapshotAsync(
        CourseManifestPayload manifest,
        string courseId,
        string? topicId,
        CancellationToken cancellationToken)
    {
        var sb = new StringBuilder();
        var citations = new List<TutorCitationPayload>();
        var targetTopics = string.IsNullOrWhiteSpace(topicId)
            ? manifest.Topics.Take(3).ToList()
            : manifest.Topics.Where(t => string.Equals(t.Id, topicId, StringComparison.Ordinal)).ToList();

        foreach (var t in targetTopics)
        {
            var loaded = await _courseRepository.LoadTopicAsync(courseId, t.Id, cancellationToken).ConfigureAwait(false);
            if (loaded is null)
            {
                continue;
            }

            sb.AppendLine($"主题 {t.Id}：{t.Title}");
            foreach (var lesson in loaded.Lessons.Take(2))
            {
                foreach (var block in lesson.Steps.SelectMany(s => s).Take(8))
                {
                    if (!string.IsNullOrWhiteSpace(block.Text))
                    {
                        sb.AppendLine(block.Text);
                    }
                    else if (!string.IsNullOrWhiteSpace(block.Markdown))
                    {
                        sb.AppendLine(block.Markdown);
                    }
                }
            }
        }

        foreach (var (cid, payload) in manifest.Citations.Take(10))
        {
            citations.Add(new TutorCitationPayload(cid, payload.SourceId, payload.Locator, payload.Quote, FromCourseContent: true, IsTopicSeed: false));
            sb.AppendLine($"\"citation_id\":\"{cid}\"");
        }

        var isExternal = string.Equals(manifest.Origin, LearnFastDomainConstants.CourseOrigins.External, StringComparison.OrdinalIgnoreCase);
        return (PromptFenceBuilder.WrapUntrustedData(sb.ToString(), $"course:{courseId}"), citations, isExternal);
    }

    private static async Task<string?> ComputeFileHashIfExistsAsync(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return AtomicJsonStore.ComputeNormalizedSha256(bytes);
    }
}
