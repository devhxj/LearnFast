using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Contracts.Editing;
using LearnFast.Infrastructure.Editing;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;
using LearnFast.Core.Tutor;
using LearnFast.Core.Calendar;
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
    private readonly CourseEditService _edits;
    private readonly Dictionary<string, CourseEditPlanPayload> _pendingChanges = new(StringComparer.Ordinal);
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
        TimeSpan? approvalTimeout = null,
        CourseEditService? edits = null)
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
        _edits = edits ?? new CourseEditService(courseRepository, gradingEngine, gitService);
        _capabilityProvider = capabilityProvider;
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
        var web = TutorWebSources.CanAttach(request.IsSideQuestion, request.RequestExercise, request.ActiveExercisePrompt)
            && TutorWebSources.IsValid(request.WebSource) ? request.WebSource : null;

        var roleRequest = new TutorRoleRequest
        {
            ConversationId = request.ConversationId,
            CourseId = request.CourseId,
            CourseOrigin = manifest.Origin,
            UserPrompt = request.UserPrompt,
            RequestExercise = request.RequestExercise,
            WebSource = web,
            Capabilities = _capabilityProvider(),
            History = history,
            OnTextDelta = onTextDelta,
            SelectedMemories = memoryPreview.IncludedEntries,
            SideQuestionExcerpt = existingConv?.AnchorExcerpt,
            ActiveTopicId = request.ActiveTopicId ?? manifest.Topics.FirstOrDefault()?.Id,
            ActiveExerciseId = request.ActiveExerciseId,
            ActiveExercisePrompt = request.ActiveExercisePrompt,
            StudentAttempt = request.StudentAttempt,
            IsSideQuestion = false,
            AllowMemoryWriteProposal = request.AllowMemoryWriteProposal,
            UtcNow = now
        };

        var execResult = await _roleRunner.RunTurnAsync(roleRequest, callbacks, cancellationToken).ConfigureAwait(false);
        var untrusted = web is not null || execResult.TurnHasUntrustedExternalInput;
        var approvals = await MaterializeApprovalsAsync(manifest, execResult.Proposals, execResult.VerifiedCitations,
            untrusted, now, cancellationToken).ConfigureAwait(false);
        var proposedExercise = approvals.LastOrDefault(a => a.Exercise is not null)?.Exercise;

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
            WebSource = web,
            Citations = execResult.VerifiedCitations,
            ProposedExercise = proposedExercise,
            // 审批令牌只在当前进程有效，历史文件保存可回看的题目，不写入审批令牌或候选记忆。
            PendingApprovals = [],
            HasUntrustedExternalInput = untrusted,
            CreatedAtUtc = now
        };

        var updatedConv = new TutorConversationPayload
        {
            ConversationId = request.ConversationId,
            CourseId = request.CourseId,
            Mode = LearnFastDomainConstants.TutorSessionModes.Main,
            Title = existingConv?.Title ?? (request.UserPrompt.Length > 24 ? request.UserPrompt[..24] : request.UserPrompt),
            AnchorExcerpt = existingConv?.AnchorExcerpt,
            ExtraFields = existingConv?.ExtraFields,
            Messages = [.. history, userMsg, assistantMsg],
            UpdatedAtUtc = now
        };
        await _conversationRepository.SaveAsync(updatedConv, cancellationToken).ConfigureAwait(false);

        return new TutorTurnResultPayload
        {
            ConversationId = request.ConversationId,
            Mode = LearnFastDomainConstants.TutorSessionModes.Main,
            ReplyText = execResult.ReplyText,
            WebSource = web,
            Citations = execResult.VerifiedCitations,
            ProposedExercise = proposedExercise,
            PendingApprovals = approvals,
            MemoryPreview = memoryPreview,
            TurnHasUntrustedExternalInput = untrusted,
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
            History = request.SideHistory.TakeLast(6).ToArray(),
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
            Messages = messages.Select(m => m with { HasUntrustedExternalInput = true, PendingApprovals = [] }).ToArray(),
            UpdatedAtUtc = now
        };
        await _conversationRepository.SaveAsync(conv, cancellationToken).ConfigureAwait(false);
        return conv;
    }

    public async Task<TutorApprovalRequestPayload?> RequestChangeAsync(string courseId, TutorChangeRequest request,
        bool untrusted, DateTimeOffset? utcNow = null, CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? DateTimeOffset.UtcNow;
        var manifest = await _courseRepository.LoadManifestAsync(courseId, cancellationToken).ConfigureAwait(false);
        if (manifest?.Id != courseId) throw new InvalidDataException("课程不存在或编号不匹配。");
        var draft = request switch
        {
            TutorChangeRequest.Exam exam => new TutorProposalDraft(LearnFastDomainConstants.TutorApprovalKinds.UpdateGoal,
                "修改考试日期", StudyDate.Write(exam.Date), GoalExamDate: StudyDate.Write(exam.Date)),
            TutorChangeRequest.Memory m when MemorySelectionPolicy.IsKnownLayer(m.Layer) && !string.IsNullOrWhiteSpace(m.Content)
                && (m.TopicId is null || manifest.Topics.Any(t => t.Id == m.TopicId)) && !(m.ExpiresAtUtc <= now) =>
                new TutorProposalDraft(LearnFastDomainConstants.TutorApprovalKinds.WriteMemory, "保存学习记忆", m.Content.Trim(),
                    TopicId: m.Layer == LearnFastDomainConstants.MemoryLayers.Preference ? null : m.TopicId,
                    MemoryLayer: m.Layer, MemoryContent: m.Content.Trim(), MemorySensitive: MemorySelectionPolicy.LooksSensitive(m.Content),
                    MemoryExpiresAtUtc: m.ExpiresAtUtc),
            _ => throw new ArgumentException(nameof(request))
        };
        var approvals = await MaterializeApprovalsAsync(manifest, [draft], [], untrusted ||
            manifest.Origin == LearnFastDomainConstants.CourseOrigins.External, now, cancellationToken).ConfigureAwait(false);
        return approvals.FirstOrDefault();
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
            PruneApprovalsLocked(now);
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
        CourseEditPlanPayload? change;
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

            if (now >= found.ExpiresAtUtc)
            {
                _pendingChanges.Remove(approvalId);
                _pendingApprovals[approvalId] = found with { Status = LearnFastDomainConstants.ApprovalStatuses.Expired };
                return new TutorApprovalResolution(false, LearnFastDomainConstants.ApprovalStatuses.Expired, "审批已超时，默认拒绝。");
            }

            if (!approved)
            {
                _pendingChanges.Remove(approvalId);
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
            _pendingChanges.Remove(approvalId, out change);
        }

        try
        {
            return approval.Kind switch
            {
                LearnFastDomainConstants.TutorApprovalKinds.WriteMemory => await ApplyWriteMemoryAsync(approval, now, cancellationToken).ConfigureAwait(false),
                LearnFastDomainConstants.TutorApprovalKinds.BulkClearMemory => await ApplyBulkClearMemoryAsync(approval, cancellationToken).ConfigureAwait(false),
                LearnFastDomainConstants.TutorApprovalKinds.SaveExercise or LearnFastDomainConstants.TutorApprovalKinds.UpdateGoal
                    when change is not null => await _edits.ApplyTutorChangeAsync(change, doubleConfirmed, now, cancellationToken).ConfigureAwait(false),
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

    private async Task<List<TutorApprovalRequestPayload>> MaterializeApprovalsAsync(
        CourseManifestPayload manifest,
        IReadOnlyList<TutorProposalDraft> drafts,
        IReadOnlyList<TutorCitationPayload> citations,
        bool turnWasUntrusted,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var results = new List<TutorApprovalRequestPayload>(drafts.Count);

        foreach (var draft in drafts)
        {
            var reasonCodes = new List<string>();
            var doubleConfirm = turnWasUntrusted
                || draft.Kind == LearnFastDomainConstants.TutorApprovalKinds.UpdateGoal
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

            CourseEditPlanPayload? change = null;
            if (draft.Kind is LearnFastDomainConstants.TutorApprovalKinds.SaveExercise or LearnFastDomainConstants.TutorApprovalKinds.UpdateGoal)
            {
                try
                {
                    change = await _edits.PreviewTutorChangeAsync(manifest, draft, citations, turnWasUntrusted, now, cancellationToken).ConfigureAwait(false);
                    if (change is null) continue;
                }
                catch (Exception ex) when (ex is InvalidDataException or FileNotFoundException or ArgumentException)
                {
                    // 主题失效、编号冲突或答案和引用未通过校验时，普通回复仍可展示，不能把草稿写入对话。
                    continue;
                }
            }
            else if (draft.Kind != LearnFastDomainConstants.TutorApprovalKinds.WriteMemory) continue;

            var approval = new TutorApprovalRequestPayload
            {
                ApprovalId = $"apr-{Guid.NewGuid():N}",
                Kind = draft.Kind,
                Title = change?.UserInstruction ?? draft.Title,
                Summary = change?.Items[0].Summary ?? draft.MemoryContent ?? draft.Summary,
                TargetCourseId = manifest.Id,
                TopicId = draft.TopicId,
                MemoryLayer = draft.MemoryLayer,
                MemoryContent = draft.MemoryContent,
                MemorySensitive = draft.MemorySensitive,
                MemoryExpiresAtUtc = draft.MemoryExpiresAtUtc,
                Exercise = draft.Kind == LearnFastDomainConstants.TutorApprovalKinds.SaveExercise ? draft.Exercise : null,
                GoalExamDate = draft.GoalExamDate,
                RequiresDoubleConfirm = doubleConfirm,
                TurnWasUntrusted = turnWasUntrusted,
                BaselineHash = change?.Items[0].BaselineHash,
                CreatedAtUtc = now,
                ExpiresAtUtc = now.Add(_approvalTimeout),
                Status = LearnFastDomainConstants.ApprovalStatuses.Pending,
                ReasonCodes = reasonCodes
            };

            lock (_approvalLock)
            {
                PruneApprovalsLocked(now);
                _pendingApprovals[approval.ApprovalId] = approval;
                if (change is not null) _pendingChanges[approval.ApprovalId] = change;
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
            _pendingChanges.Remove(k);
        }

        if (_pendingApprovals.Count >= MaxPendingApprovals)
        {
            foreach (var oldKey in _pendingApprovals.OrderBy(kv => kv.Value.CreatedAtUtc).Take(_pendingApprovals.Count - MaxPendingApprovals + 16).Select(kv => kv.Key).ToList())
            {
                _pendingApprovals.Remove(oldKey);
                _pendingChanges.Remove(oldKey);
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
                var usedHybrid = false;
                var sb = new StringBuilder();

                for (var i = 0; i < hits.Count; i++)
                {
                    var hit = hits[i];
                    var src = await GetSourceAsync(hit.SourceId, ct).ConfigureAwait(false);
                    if (src is null || SourceEvidence.Resolve(src, hit.Locator, hit.PageOrSegment, hit.Text, ct) is not { } evidence)
                        continue;
                    usedHybrid |= hit.UsedVector;
                    var isTopicSeed = string.Equals(src?.SourceKind, LearnFastDomainConstants.SourceKinds.TopicSeed, StringComparison.OrdinalIgnoreCase);
                    if (string.Equals(src?.TrustLevel, LearnFastDomainConstants.TrustLevels.ExternalUntrusted, StringComparison.OrdinalIgnoreCase))
                    {
                        sawUntrusted = true;
                    }

                    var matchedKey = manifest.Citations.FirstOrDefault(kv =>
                        string.Equals(kv.Value.SourceId, hit.SourceId, StringComparison.Ordinal)
                        && SourceEvidence.SameLocation(kv.Value.Locator, evidence.Locator)).Key;
                    var citId = !string.IsNullOrWhiteSpace(matchedKey) ? matchedKey : evidence.CitationId;
                    var quote = evidence.Cite(hit.Text).Quote;

                    var citation = new TutorCitationPayload(citId, hit.SourceId, evidence.Locator, quote, FromCourseContent: false, IsTopicSeed: isTopicSeed);
                    citations.Add(citation);
                    var metadata = JsonSerializer.Serialize(citation, ContractsJsonContext.Default.TutorCitationPayload);
                    sb.AppendLine(PromptFenceBuilder.WrapUntrustedData($"{metadata}\n{hit.Text}", "source"));
                }

                // 索引为空时回退读取课程内既有课文本，守住基线可用（不变量 1）。
                if (citations.Count == 0)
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
        var references = new List<string>();

        foreach (var t in targetTopics)
        {
            var loaded = await _courseRepository.LoadTopicAsync(courseId, t.Id, cancellationToken).ConfigureAwait(false);
            if (loaded is null)
            {
                continue;
            }

            sb.AppendLine($"主题 {t.Id}：{t.Title}");
            sb.AppendLine($"exercise_count={loaded.Exercises.Count}");
            foreach (var lesson in loaded.Lessons.Take(2))
            {
                foreach (var block in lesson.Steps.SelectMany(s => s).Take(8))
                {
                    if (!LearnFastDomainConstants.BlockTypes.IsKnown(block.Type)) continue;
                    references.AddRange(block.Refs);
                    if (!string.IsNullOrWhiteSpace(block.Text))
                    {
                        sb.AppendLine(block.Text);
                    }
                    else if (!string.IsNullOrWhiteSpace(block.Markdown))
                    {
                        sb.AppendLine(block.Markdown);
                    }
                    else if (block.Latex is { } latex) sb.AppendLine(latex);
                }
            }
            foreach (var card in loaded.Cards.Take(4))
            {
                sb.AppendLine(LearnFast.Core.Scheduling.FlashcardContent.Text(card, false));
                references.AddRange(card.Refs);
            }
        }

        // 只能授权本次返回内容实际使用的引用。即使原件没有随精简包迁移，也要把对应摘录交给模型。
        var isExternal = string.Equals(manifest.Origin, LearnFastDomainConstants.CourseOrigins.External, StringComparison.OrdinalIgnoreCase);
        foreach (var cid in references.Distinct(StringComparer.Ordinal).Take(10))
        {
            if (!manifest.Citations.TryGetValue(cid, out var payload) || string.IsNullOrWhiteSpace(payload.Quote)) continue;
            var source = await _courseRepository.LoadSourceAsync(courseId, payload.SourceId, cancellationToken).ConfigureAwait(false);
            isExternal |= source?.TrustLevel == LearnFastDomainConstants.TrustLevels.ExternalUntrusted;
            var citation = new TutorCitationPayload(cid, payload.SourceId, payload.Locator, payload.Quote, FromCourseContent: true,
                IsTopicSeed: (source?.SourceKind ?? payload.SourceKind) == LearnFastDomainConstants.SourceKinds.TopicSeed);
            citations.Add(citation);
            sb.AppendLine(JsonSerializer.Serialize(citation, ContractsJsonContext.Default.TutorCitationPayload));
        }

        return (PromptFenceBuilder.WrapUntrustedData(sb.ToString(), $"course:{courseId}"), citations, isExternal);
    }


}
