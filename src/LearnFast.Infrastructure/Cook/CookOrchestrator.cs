using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Cook;
using LearnFast.Core.Grading;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Cook;

/// <summary>做熟流水线运行请求。</summary>
public sealed record CookPipelineRequest
{
    public required string CourseId { get; init; }
    public required string RunId { get; init; }
    public required IReadOnlyList<SourceManifestPayload> Sources { get; init; }
    public required Func<CapabilityProfile> CapabilitiesProvider { get; init; }
    public string ModelVersionDigest { get; init; } = "fake-baseline-v1";
    public string? ReasoningEffort { get; init; }
    public string ScaleTier { get; init; } = "compact";
    public bool OutlineApproved { get; init; }
    /// <summary>用户对本次规划的权重修订。只能覆盖已校验大纲内的主题。</summary>
    public IReadOnlyDictionary<string, int>? ApprovedWeights { get; init; }
    public Func<int>? ConcurrencyProvider { get; init; }
    public int MaxWriteConcurrency { get; init; } = 3;
    public int MaxRateLimitRetries { get; init; } = 2;
    public TimeSpan RateLimitBackoff { get; init; } = TimeSpan.FromMilliseconds(50);
    public BudgetLedger? Budget { get; init; }
}

/// <summary>做熟流水线执行结果汇总。</summary>
public sealed record CookPipelineResult(
    string RunId,
    string EndReason,
    int TopicsReady,
    int TotalTopics,
    int ReusedUnitsSkipped,
    int ExecutedUnits,
    string? GitCommitSha,
    CookOutlinePayload? Outline,
    string? PauseReason = null);

/// <summary>
/// 完整一期做熟运行编排器（M1.4）：读取确认门禁 → 建索引 → 规划 → 大纲确认暂停 →
/// 收尾优先并发调度（裁判 &gt; 审题 &gt; 写作）→ 渐进标 <c>ready</c>「可先学」→ 装配定稿与 Git 快照。
/// </summary>
/// <remarks>
/// 单门课同一时刻只允许一个做熟运行；每个单元按确定性 <see cref="ReuseKeyCalculator"/> 判定复用，
/// 中断续跑时命中未变更单元直接跳过（零重复模型调用）。模型调用期间不持有 SQLite 写事务。
/// </remarks>
public sealed class CookOrchestrator
{
    private static readonly ConcurrentDictionary<string, byte> ActiveCourses = new(StringComparer.Ordinal);

    private readonly ICourseRepository _repository;
    private readonly IRetrievalService _retrieval;
    private readonly ICookDraftExecutor _executor;
    private readonly IGradingEngine _grading;
    private readonly CourseValidator _validator;
    private readonly ICourseGitService? _git;
    private readonly IBridgeEventSink? _eventSink;

    public CookOrchestrator(
        ICourseRepository repository,
        IRetrievalService retrieval,
        ICookDraftExecutor executor,
        IGradingEngine grading,
        ICourseGitService? git = null,
        IBridgeEventSink? eventSink = null,
        CourseValidator? validator = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(retrieval);
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(grading);
        _repository = repository;
        _retrieval = retrieval;
        _executor = executor;
        _grading = grading;
        _validator = validator ?? new CourseValidator(grading);
        _git = git;
        _eventSink = eventSink;
    }

    public async Task<CookPipelineResult> RunAsync(CookPipelineRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        PathSandbox.ValidateSafeIdentifier(request.CourseId, nameof(request.CourseId));
        PathSandbox.ValidateSafeIdentifier(request.RunId, nameof(request.RunId));

        var courseDir = _repository.GetCourseDirectory(request.CourseId);
        var runDir = PathSandbox.ResolveSafePath(courseDir, $"runs/{request.RunId}");
        Directory.CreateDirectory(runDir);
        var runJsonPath = Path.Combine(runDir, "run.json");
        var usageJsonPath = Path.Combine(runDir, "usage.json");
        var eventsPath = Path.Combine(runDir, "events.jsonl");

        var initialCaps = request.CapabilitiesProvider();
        var budget = request.Budget ?? new BudgetLedger(ModelPricing.Unknown);
        var eventSeq = 0L;
        var executedUnits = 0;
        var reusedUnits = 0;
        var roleUsage = new ConcurrentDictionary<string, CookRoleUsagePayload>(StringComparer.Ordinal);
        var eventLock = new SemaphoreSlim(1, 1);
        var pendingEmits = new ConcurrentBag<Task>();
        var stateLock = new object();

        void ScheduleEmit<TPayload>(string channel, string kind, string? runKey, TPayload payload, System.Text.Json.Serialization.Metadata.JsonTypeInfo<TPayload> typeInfo) =>
            pendingEmits.Add(EmitWithSeqAsync(channel, kind, runKey, _ => payload, typeInfo));

        Task EmitAsync<TPayload>(string channel, string kind, string? runKey, TPayload payload, System.Text.Json.Serialization.Metadata.JsonTypeInfo<TPayload> typeInfo) =>
            EmitWithSeqAsync(channel, kind, runKey, _ => payload, typeInfo);

        async Task EmitWithSeqAsync<TPayload>(string channel, string kind, string? runKey, Func<long, TPayload> payloadFactory, System.Text.Json.Serialization.Metadata.JsonTypeInfo<TPayload> typeInfo)
        {
            TPayload payload;
            await eventLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                // 在同一串行锁内递增序号并落盘，确保 events.jsonl 序号严格单调且无跳号。
                var seq = Interlocked.Increment(ref eventSeq);
                payload = payloadFactory(seq);
                var json = JsonSerializer.Serialize(payload, typeInfo);
                var entry = new CookEventLogEntryPayload(seq, channel, request.RunId, runKey, kind, json, DateTimeOffset.UtcNow.ToString("O"));
                await AtomicJsonStore.AppendLineAsync(eventsPath, entry, ContractsJsonContext.Default.CookEventLogEntryPayload, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                eventLock.Release();
            }

            _eventSink?.Publish(channel, payload);
        }

        if (!ActiveCourses.TryAdd(request.CourseId, 0))
            throw new InvalidOperationException($"课程 {request.CourseId} 正在执行做熟运行，同一课程同时只允许一个运行实例。");
        try
        {
            var usage = (await AtomicJsonStore.ReadAsync(usageJsonPath, ContractsJsonContext.Default.CookUsageSummaryPayload, cancellationToken).ConfigureAwait(false)).Value;
            if (usage is not null)
            {
                if (usage.RunId != request.RunId) throw new InvalidDataException(nameof(usage.RunId));
                budget.Restore(usage);
                foreach (var pair in usage.ByRole) roleUsage[pair.Key] = pair.Value;
            }
            // 规划、审批和断点续跑共用同一个事件文件，序号取最后一条已持久化记录。
            if (File.Exists(eventsPath) && File.ReadLines(eventsPath).LastOrDefault(line => !string.IsNullOrWhiteSpace(line)) is { } last)
                eventSeq = JsonSerializer.Deserialize(last, ContractsJsonContext.Default.CookEventLogEntryPayload)?.Sequence
                    ?? throw new InvalidDataException("无法恢复做熟事件序号。");
            // 1. 门禁：仅允许包含已确认资料页的课程进入规划（不变量 3）。
            var confirmedHashes = ReuseKeyCalculator.CollectConfirmedSourceHashes(request.Sources);
            if (confirmedHashes.Count == 0)
            {
                return await PauseRunAsync(runJsonPath, usageJsonPath, request, null, new(), new(), budget, roleUsage, "failed",
                    "没有已确认的资料页，无法进入规划阶段。", 0, 0, 0, 0).ConfigureAwait(false);
            }

            // 读取历史运行状态（支持中断续跑与 ReuseKey 跳过）。
            var priorRun = (await AtomicJsonStore.ReadAsync(runJsonPath, ContractsJsonContext.Default.CookRunRecordPayload, cancellationToken).ConfigureAwait(false)).Value;
            var reuseKeys = priorRun is not null
                ? new Dictionary<string, string>(priorRun.UnitReuseKeys, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);
            var unitStatuses = priorRun is not null
                ? new Dictionary<string, string>(priorRun.UnitStatuses, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);

            await EmitAsync(
                LearnFastDomainConstants.EventChannels.CookStarted,
                "started",
                null,
                new CookStageEventPayload(request.RunId, "init", "started", 0, 1),
                ContractsJsonContext.Default.CookStageEventPayload).ConfigureAwait(false);

            // 2. 重建课程检索索引（离线无嵌入时自动退回纯词法）。
            await _retrieval.RebuildCourseIndexAsync(request.CourseId, request.Sources, cancellationToken: cancellationToken).ConfigureAwait(false);

            // 3. 规划阶段（命中 ReuseKey 直接复用已有大纲，零重复调用）。
            var planReuseKey = ReuseKeyCalculator.Compute(
                ReuseKeyCalculator.CurrentAlgorithmVersion,
                ReuseKeyCalculator.CurrentPromptVersion,
                "planner",
                request.ModelVersionDigest,
                request.ReasoningEffort,
                initialCaps,
                confirmedHashes.Append(request.ScaleTier));

            CookOutlinePayload? outline = null;
            if (priorRun?.ApprovedOutline is not null
                && reuseKeys.TryGetValue("plan", out var prevPlanKey)
                && string.Equals(prevPlanKey, planReuseKey, StringComparison.Ordinal))
            {
                outline = priorRun.ApprovedOutline;
                reusedUnits++;
            }
            else
            {
                var guard = CheckGuards(request, initialCaps, budget);
                if (!guard.Allowed)
                {
                    return await PauseRunAsync(runJsonPath, usageJsonPath, request, null, reuseKeys, unitStatuses, budget, roleUsage, "paused",
                        guard.Reason, 0, 0, reusedUnits, executedUnits).ConfigureAwait(false);
                }

                var planSession = new DraftSession(request.CourseId, request.RunId);
                var planCallbacks = BuildReadCallbacks(request.CourseId, request.Sources, planSession, initialCaps);
                var planOutcome = await RunWithRateLimitRetryAsync(
                    new CookRoleRequest
                    {
                        RunId = request.RunId,
                        RunKey = "plan",
                        RoleName = "planner",
                        Instructions = "[role:planner] 你是课程规划专家，仅依据检索证据提交课程大纲。",
                        UserPrompt = $"请基于已确认资料生成 {request.ScaleTier} 规模的课程大纲并调用 submit_outline。",
                        Capabilities = initialCaps,
                        MaxIterations = 6
                    },
                    "submit_outline",
                    planSession,
                    planCallbacks,
                    budget,
                    roleUsage,
                    request.MaxRateLimitRetries,
                    request.RateLimitBackoff,
                    evt => ScheduleEmit(LearnFastDomainConstants.EventChannels.CookAgent("plan"), evt.Kind, "plan", evt, ContractsJsonContext.Default.CookAgentEventPayload),
                    cancellationToken).ConfigureAwait(false);

                executedUnits++;
                if (planOutcome.EndReason is LearnFastDomainConstants.RunEndReasons.RateLimited or LearnFastDomainConstants.RunEndReasons.Failed
                    || planSession.Outline is null)
                {
                    return await PauseRunAsync(runJsonPath, usageJsonPath, request, null, reuseKeys, unitStatuses, budget, roleUsage,
                        planOutcome.EndReason == LearnFastDomainConstants.RunEndReasons.RateLimited ? LearnFastDomainConstants.RunEndReasons.RateLimited : "failed",
                        planOutcome.ErrorMessage ?? "规划阶段未提交有效大纲。", 0, 0, reusedUnits, executedUnits).ConfigureAwait(false);
                }

                outline = planSession.Outline;
                reuseKeys["plan"] = planReuseKey;
                unitStatuses["plan"] = "completed";
            }

            // 4. 人工确认大纲暂停点（未确认时落盘检查点并发出审批事件，不继续写作）。
            if ((!request.OutlineApproved && priorRun?.OutlineApproved != true)
                || (request.ApprovedWeights is not null && reusedUnits == 0))
            {
                await EmitAsync(
                    LearnFastDomainConstants.EventChannels.CookApprovalRequired,
                    "approval_required",
                    "plan",
                    new CookStageEventPayload(request.RunId, "outline_approval", "pending", 1, 1),
                    ContractsJsonContext.Default.CookStageEventPayload).ConfigureAwait(false);

                return await PauseRunAsync(runJsonPath, usageJsonPath, request, outline, reuseKeys, unitStatuses, budget, roleUsage,
                    "awaiting_outline_approval", "等待用户确认课程大纲后继续。", 0, outline.Topics.Count, reusedUnits, executedUnits).ConfigureAwait(false);
            }

            // 5. 收尾优先并发调度（verdict=300 > review=200 > writing=100；任一主题通过即先标 ready「可先学」）。
            if (request.ApprovedWeights is { } weights)
            {
                outline = outline with { Topics = outline.Topics.Select(t => weights.TryGetValue(t.Id, out var weight)
                    ? t with { Weight = Math.Clamp(weight, 1, 10) } : t).ToList() };
            }
            var draftFile = Path.Combine(runDir, "drafts.json");
            var checkpoint = priorRun is { EndReason: not LearnFastDomainConstants.RunEndReasons.Completed } && reusedUnits > 0
                ? (await AtomicJsonStore.ReadAsync(draftFile, ContractsJsonContext.Default.CookDraftCheckpoint, cancellationToken).ConfigureAwait(false)).Value
                : null;
            if (checkpoint is not null && checkpoint.ReuseKeys.GetValueOrDefault("plan") == planReuseKey)
            {
                reuseKeys = checkpoint.ReuseKeys;
                unitStatuses = checkpoint.Statuses;
            }
            else checkpoint = null;
            var existingManifest = await _repository.LoadManifestAsync(request.CourseId, cancellationToken).ConfigureAwait(false);
            var mergedCitations = new Dictionary<string, CitationPayload>(checkpoint?.Citations ?? existingManifest?.Citations ?? [], StringComparer.Ordinal);
            var topicStates = new ConcurrentDictionary<string, TopicWorkState>(StringComparer.Ordinal);

            foreach (var t in outline.Topics)
            {
                var existingTopic = checkpoint?.Topics.GetValueOrDefault(t.Id) ?? await _repository.LoadTopicAsync(request.CourseId, t.Id, cancellationToken).ConfigureAwait(false);
                topicStates[t.Id] = new TopicWorkState(t, existingTopic);
            }

            var workQueue = new PriorityQueue<CookWorkItem, int>();
            var queueLock = new object();

            // 初始入队各主题的写作单元（lesson / exercises / cards 拆分为独立单元，互不拖累）。
            foreach (var t in outline.Topics)
            {
                var inputHash = ReuseKeyCalculator.ComputeTextSha256($"{t.Id}|{t.Title}|{string.Join(',', t.SourceRefs)}|{string.Join(',', confirmedHashes)}");
                EnqueueWork(new CookWorkItem("lesson", t.Id, $"topic:{t.Id}:lesson", 100, inputHash));
                EnqueueWork(new CookWorkItem("exercises", t.Id, $"topic:{t.Id}:exercises", 100, inputHash));
                EnqueueWork(new CookWorkItem("cards", t.Id, $"topic:{t.Id}:cards", 100, inputHash));
            }

            void EnqueueWork(CookWorkItem item)
            {
                lock (queueLock)
                {
                    // PriorityQueue 为最小堆，取负值使高优先级（verdict/review）先出队。
                    workQueue.Enqueue(item, -item.Priority);
                }
            }

            CookWorkItem? DequeueWork()
            {
                lock (queueLock)
                {
                    return workQueue.TryDequeue(out var item, out _) ? item : null;
                }
            }

            string? fatalPauseReason = null;
            string? fatalEndReason = null;
            var publishedIds = new CourseValidator.CourseIds();
            var readyTopics = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
            CourseManifestPayload BuildManifest() => (existingManifest ?? new CourseManifestPayload
            {
                Id = request.CourseId, Title = outline.CourseTitle
            }) with
            {
                Title = outline.CourseTitle,
                Origin = request.Sources.Any(s => s.TrustLevel == LearnFastDomainConstants.TrustLevels.ExternalUntrusted)
                    ? LearnFastDomainConstants.CourseOrigins.External : existingManifest?.Origin ?? LearnFastDomainConstants.CourseOrigins.Local,
                Topics = outline.Topics.Select(t => new TopicSummaryPayload
                {
                    Id = t.Id, Title = t.Title, Weight = t.Weight, EstimatedMinutes = t.EstimatedMinutes,
                    PrereqTopicIds = t.PrereqTopicIds, File = $"topics/{t.Id}.json",
                    Status = readyTopics.ContainsKey(t.Id) ? LearnFastDomainConstants.TopicStatuses.Ready : LearnFastDomainConstants.TopicStatuses.NeedsReview
                }).ToList(),
                Citations = new(mergedCitations, StringComparer.Ordinal), Glossary = outline.Glossary, FormulaSheet = outline.FormulaSheet
            };
            var activeWorkers = 0;

            void RecordFatalStop(string endReason, string? pauseReason)
            {
                if (Interlocked.CompareExchange(ref fatalEndReason, endReason, null) is null)
                {
                    Volatile.Write(ref fatalPauseReason, pauseReason);
                }
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var maxConc = Math.Clamp(request.ConcurrencyProvider?.Invoke() ?? request.MaxWriteConcurrency, 1, 8);
                var batch = new List<CookWorkItem>(maxConc);
                while (batch.Count < maxConc && DequeueWork() is { } next)
                {
                    batch.Add(next);
                }

                if (batch.Count == 0)
                {
                    break;
                }

                var tasks = batch.Select(async item =>
                {
                    Interlocked.Increment(ref activeWorkers);
                    try
                    {
                        if (Volatile.Read(ref fatalEndReason) is not null)
                        {
                            return;
                        }

                        var guard = CheckGuards(request, initialCaps, budget);
                        if (!guard.Allowed)
                        {
                            RecordFatalStop("paused", guard.Reason);
                            return;
                        }

                        var state = topicStates[item.TopicId];
                        var itemKey = ReuseKeyCalculator.Compute(
                            ReuseKeyCalculator.CurrentAlgorithmVersion,
                            ReuseKeyCalculator.CurrentPromptVersion,
                            item.Kind,
                            request.ModelVersionDigest,
                            request.ReasoningEffort,
                            initialCaps,
                            [item.InputHash]);

                        var canReuse = false;
                        lock (stateLock)
                        {
                            canReuse = reuseKeys.TryGetValue(item.UnitId, out var prevKey)
                                && string.Equals(prevKey, itemKey, StringComparison.Ordinal)
                                && unitStatuses.TryGetValue(item.UnitId, out var prevStatus)
                                && prevStatus == "completed"
                                && state.HasReusableArtifact(item.Kind);
                        }

                        if (canReuse)
                        {
                            state.CompleteUnit(item.Kind);
                            Interlocked.Increment(ref reusedUnits);
                            if (item.Kind == "exercises")
                            {
                                foreach (var ex in state.GetExercisesSnapshot())
                                {
                                    if (!state.HasReviewStatus(ex.Id))
                                    {
                                        EnqueueWork(new CookWorkItem("review", item.TopicId, $"review:{ex.Id}", 200, item.InputHash, Exercise: ex));
                                    }
                                }
                            }

                            return;
                        }

                        var outcome = await ExecuteWorkItemAsync(
                            item,
                            state,
                            request,
                            initialCaps,
                            budget,
                            roleUsage,
                            mergedCitations,
                            EnqueueWork,
                            (ch, k, rk, p) => { ScheduleEmit(ch, k, rk, p, ContractsJsonContext.Default.CookAgentEventPayload); return Task.CompletedTask; },
                            cancellationToken).ConfigureAwait(false);

                        Interlocked.Increment(ref executedUnits);

                        if (outcome.EndReason == LearnFastDomainConstants.RunEndReasons.RateLimited)
                        {
                            RecordFatalStop(LearnFastDomainConstants.RunEndReasons.RateLimited, outcome.ErrorMessage ?? "触发限流停机，等待续跑。");
                            return;
                        }

                        if (outcome.EndReason != LearnFastDomainConstants.RunEndReasons.Completed)
                        {
                            lock (stateLock) unitStatuses[item.UnitId] = "failed";
                            RecordFatalStop(outcome.EndReason, outcome.ErrorMessage ?? item.UnitId);
                            return;
                        }

                        string unitFinalStatus;
                        lock (stateLock)
                        {
                            reuseKeys[item.UnitId] = itemKey;
                            unitFinalStatus = outcome.EndReason == LearnFastDomainConstants.RunEndReasons.Completed ? "completed" : "needs_review";
                            unitStatuses[item.UnitId] = unitFinalStatus;
                        }

                        state.CompleteUnit(item.Kind);

                        await EmitWithSeqAsync(
                            LearnFastDomainConstants.EventChannels.CookProgress,
                            "progress",
                            item.UnitId,
                            seq => new CookProgressEventPayload(request.RunId, seq, item.Kind, item.Kind, item.UnitId, item.TopicId, unitFinalStatus),
                            ContractsJsonContext.Default.CookProgressEventPayload).ConfigureAwait(false);
                    }
                    finally
                    {
                        Interlocked.Decrement(ref activeWorkers);
                    }
                }).ToList();

                await Task.WhenAll(tasks).ConfigureAwait(false);

                // 并发任务全部结束后才快照，避免同一主题较早的半成品晚写入。未审核草稿永不写入可学习的 topics。
                var snapshot = new CookDraftCheckpoint(topicStates.ToDictionary(k => k.Key, k => k.Value.ToTopicFilePayload()),
                    mergedCitations, reuseKeys, unitStatuses);
                await AtomicJsonStore.WriteAsync(draftFile, snapshot, ContractsJsonContext.Default.CookDraftCheckpoint, 1, 1).ConfigureAwait(false);
                await PersistRunArtifactsAsync(runJsonPath, usageJsonPath, request, outline, true, reuseKeys,
                    unitStatuses, budget, roleUsage, "running", null).ConfigureAwait(false);

                // 每波结束后立即检查是否已有主题完成写作+复核，达成者先写盘并标 ready「可先学」。
                foreach (var (tid, state) in topicStates)
                {
                    if (!readyTopics.ContainsKey(tid) && state.IsReadyToPublish())
                    {
                        var topicPayload = state.ToTopicFilePayload();
                        var validation = _validator.ValidateNextTopic(BuildManifest(), topicPayload,
                            mergedCitations.Keys.ToHashSet(StringComparer.Ordinal), publishedIds);
                        if (!validation.IsValid)
                        {
                            RecordFatalStop("failed", validation.Issues[0].Message);
                            continue;
                        }
                        await _repository.SaveTopicAsync(request.CourseId, topicPayload, expectedBaselineHash: null, cancellationToken).ConfigureAwait(false);
                        readyTopics[tid] = 0;
                        // 先落主题，再提交含对应引用的清单，最后通知 UI。下一波取消仍可从上个已完成的主题继续。
                        await _repository.SaveManifestAsync(BuildManifest(), cancellationToken: cancellationToken).ConfigureAwait(false);
                        await PersistRunArtifactsAsync(runJsonPath, usageJsonPath, request, outline, true, reuseKeys,
                            unitStatuses, budget, roleUsage, "running", null).ConfigureAwait(false);

                        await EmitWithSeqAsync(
                            LearnFastDomainConstants.EventChannels.CookProgress,
                            "topic_ready",
                            tid,
                            seq => new CookProgressEventPayload(request.RunId, seq, "assemble", "topic", tid, tid, "completed", LearnFastDomainConstants.TopicStatuses.Ready),
                            ContractsJsonContext.Default.CookProgressEventPayload).ConfigureAwait(false);
                    }
                }

                var observedFatalEnd = Volatile.Read(ref fatalEndReason);
                if (observedFatalEnd is not null)
                {
                    return await PauseRunAsync(runJsonPath, usageJsonPath, request, outline, reuseKeys, unitStatuses, budget, roleUsage,
                        observedFatalEnd, Volatile.Read(ref fatalPauseReason), readyTopics.Count, outline.Topics.Count, reusedUnits, executedUnits).ConfigureAwait(false);
                }
            }

            if (readyTopics.Count != outline.Topics.Count)
                return await PauseRunAsync(runJsonPath, usageJsonPath, request, outline, reuseKeys, unitStatuses, budget, roleUsage,
                    "failed", "仍有主题未通过完整校验。", readyTopics.Count, outline.Topics.Count, reusedUnits, executedUnits).ConfigureAwait(false);

            // 6. 装配清单并定稿写盘 + Git 版本快照。
            var finalManifest = BuildManifest();

            await _repository.SaveManifestAsync(finalManifest, expectedBaselineHash: null, cancellationToken).ConfigureAwait(false);

            string? commitSha = null;
            if (_git is not null)
            {
                commitSha = _git.CommitCourseSnapshot(courseDir, $"cook: finalize run {request.RunId} ({readyTopics.Count}/{outline.Topics.Count} topics ready)");
            }

            await PersistRunArtifactsAsync(runJsonPath, usageJsonPath, request, outline, outlineApproved: true, reuseKeys, unitStatuses, budget, roleUsage,
                LearnFastDomainConstants.RunEndReasons.Completed, null).ConfigureAwait(false);

            await EmitAsync(
                LearnFastDomainConstants.EventChannels.CookCompleted,
                "completed",
                null,
                new CookStageEventPayload(request.RunId, "completed", "completed", readyTopics.Count, outline.Topics.Count),
                ContractsJsonContext.Default.CookStageEventPayload).ConfigureAwait(false);

            return new CookPipelineResult(request.RunId, LearnFastDomainConstants.RunEndReasons.Completed,
                readyTopics.Count, outline.Topics.Count, reusedUnits, executedUnits, commitSha, outline);
        }
        catch (OperationCanceledException)
        {
            return new CookPipelineResult(request.RunId, LearnFastDomainConstants.RunEndReasons.Cancelled, 0, 0, reusedUnits, executedUnits, null, null, "运行已取消。");
        }
        finally
        {
            // 等待异步代理事件全部落盘，避免释放 SemaphoreSlim 时触发 ObjectDisposedException。
            if (!pendingEmits.IsEmpty)
            {
                try
                {
                    await Task.WhenAll(pendingEmits.ToArray()).ConfigureAwait(false);
                }
                catch
                {
                    // 事件落盘异常不掩盖主结果。
                }
            }

            ActiveCourses.TryRemove(request.CourseId, out _);
            eventLock.Dispose();
        }
    }

    private async Task<AgentRunOutcome> ExecuteWorkItemAsync(
        CookWorkItem item,
        TopicWorkState state,
        CookPipelineRequest request,
        CapabilityProfile initialCaps,
        BudgetLedger budget,
        ConcurrentDictionary<string, CookRoleUsagePayload> roleUsage,
        Dictionary<string, CitationPayload> mergedCitations,
        Action<CookWorkItem> enqueue,
        Func<string, string, string, CookAgentEventPayload, Task> emitAgent,
        CancellationToken cancellationToken)
    {
        var session = new DraftSession(request.CourseId, request.RunId, item.TopicId, item.Exercise?.Id);
        var callbacks = BuildReadCallbacks(request.CourseId, request.Sources, session, initialCaps, state.Summary.SourceRefs);
        IReadOnlyList<int> displayOrder = [];

        (string roleName, string submitTool, string instructions, string prompt) = item.Kind switch
        {
            "lesson" => ("lesson_writer", "submit_lesson",
                "[role:lesson_writer] 你是课程讲解作者，只能引用检索到的证据。",
                $"为主题 [topic_id:{item.TopicId}]编写课程讲解并调用 submit_lesson。"),
            "exercises" => ("exercise_writer", "submit_exercises",
                "[role:exercise_writer] 你是练习出题专家，题干与答案须自洽且无表情。",
                $"为主题 [topic_id:{item.TopicId}] 编写练习并调用 submit_exercises。"),
            "cards" => ("card_writer", "submit_cards",
                "[role:card_writer] 你是闪卡作者，正背面简洁可溯源。",
                $"为主题 [topic_id:{item.TopicId}] 编写记忆闪卡并调用 submit_cards。"),
            "review" => ("reviewer", "submit_answer",
                "[role:reviewer] 你是独立审题专家，仅根据纯文本题干独立作答。",
                BuildBlindedReviewPrompt(item.Exercise!, out displayOrder)),
            _ => ("referee", "submit_verdict",
                "[role:referee] 你是审题分歧裁判，请依据资料裁决最终状态（verified/corrected/disputed）。",
                $"请裁决题目 [exercise_id:{item.Exercise!.Id}] 的分歧并调用 submit_verdict。更正答案须为 JSON 值的字符串表示。\n" +
                ReuseKeyCalculator.WrapUntrustedSourceFence("exercise", JsonSerializer.Serialize(item.Exercise, ContractsJsonContext.Default.ExercisePayload) +
                    "\n独立作答 " + item.ReviewerAnswer))
        };

        var outcome = await RunWithRateLimitRetryAsync(
            new CookRoleRequest
            {
                RunId = request.RunId,
                RunKey = item.UnitId,
                RoleName = roleName,
                Instructions = instructions,
                UserPrompt = prompt + "\n" + ReuseKeyCalculator.WrapUntrustedSourceFence("topic", state.Summary.Title) +
                    $"\n主题权重 {state.Summary.Weight}。资料引用 {string.Join(",", state.Summary.SourceRefs)}。",
                Capabilities = initialCaps,
                MaxIterations = 6
            },
            submitTool,
            session,
            callbacks,
            budget,
            roleUsage,
            request.MaxRateLimitRetries,
            request.RateLimitBackoff,
            evt => _ = emitAgent(LearnFastDomainConstants.EventChannels.CookAgent(item.UnitId), evt.Kind, item.UnitId, evt),
            cancellationToken).ConfigureAwait(false);

        if (outcome.EndReason != LearnFastDomainConstants.RunEndReasons.Completed)
        {
            return outcome;
        }

        lock (mergedCitations)
        {
            if (session.LessonDraft is { } ld)
            {
                foreach (var (k, v) in ld.Citations) mergedCitations[k] = v;
                state.SetLessons(ld.Lessons);
            }

            if (session.ExercisesDraft is { } ed)
            {
                foreach (var (k, v) in ed.Citations) mergedCitations[k] = v;
                state.SetExercises(ed.Exercises);
                foreach (var ex in ed.Exercises)
                {
                    var revHash = ReuseKeyCalculator.ComputeTextSha256($"{ex.Id}|{ex.Prompt}|{ex.Answer?.GetRawText()}");
                    enqueue(new CookWorkItem("review", item.TopicId, $"review:{ex.Id}", 200, revHash, Exercise: ex));
                }
            }

            if (session.CardsDraft is { } cd)
            {
                foreach (var (k, v) in cd.Citations) mergedCitations[k] = v;
                state.SetCards(cd.Cards);
            }
        }

        if (item.Kind == "review" && item.Exercise is not null && session.AnswerDraft is { } ans)
        {
            var graded = _grading.Grade(item.Exercise, GradingEngine.RestoreChoiceOrder(ans.Answer, displayOrder));
            if (graded.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct)
            {
                state.MarkExerciseReview(item.Exercise.Id, "verified");
            }
            else
            {
                enqueue(new CookWorkItem("verdict", item.TopicId, $"verdict:{item.Exercise.Id}", 300, item.InputHash, Exercise: item.Exercise, ReviewerAnswer: GradingEngine.RestoreChoiceOrder(ans.Answer, displayOrder)));
            }
        }
        else if (item.Kind == "verdict" && item.Exercise is not null && session.VerdictDraft is { } verdict)
        {
            if (verdict.Status == "corrected")
            {
                // 不允许仅改变审核标签而保留已被判错的答案。修订键必须再次通过本地自检和整课校验。
                ExercisePayload? changed = null;
                if (!string.IsNullOrWhiteSpace(verdict.CorrectedAnswer))
                {
                    try
                    {
                        using var answer = JsonDocument.Parse(verdict.CorrectedAnswer);
                        changed = item.Exercise with { Answer = answer.RootElement.Clone() };
                    }
                    catch (JsonException) { /* 格式不确定时保留原题，标记需人工处理。 */ }
                }
                if (changed is null || _grading.SelfCheckAnswerKey(changed).Outcome != LearnFastDomainConstants.GradingOutcomes.Correct)
                    state.MarkExerciseReview(item.Exercise.Id, "disputed");
                else state.ReplaceAnswer(changed);
            }
            else state.MarkExerciseReview(item.Exercise.Id, verdict.Status);
        }

        return outcome;
    }

    private async Task<AgentRunOutcome> RunWithRateLimitRetryAsync(
        CookRoleRequest request,
        string submitToolName,
        DraftSession session,
        CookReadOnlyToolCallbacks callbacks,
        BudgetLedger budget,
        ConcurrentDictionary<string, CookRoleUsagePayload> roleUsage,
        int maxRateLimitRetries,
        TimeSpan backoff,
        Action<CookAgentEventPayload>? onEvent,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var outcome = await _executor.ExecuteRoleAsync(request, submitToolName, session, callbacks, onEvent, cancellationToken).ConfigureAwait(false);
            budget.RecordCall(outcome.InputTokens, outcome.OutputTokens, outcome.CachedInputTokens);
            roleUsage.AddOrUpdate(
                request.RoleName,
                _ => new CookRoleUsagePayload(1, outcome.InputTokens, outcome.OutputTokens, outcome.CachedInputTokens),
                (_, old) => new CookRoleUsagePayload(old.Calls + 1, old.InputTokens + outcome.InputTokens, old.OutputTokens + outcome.OutputTokens, old.CachedInputTokens + outcome.CachedInputTokens));

            var is429 = outcome.ErrorMessage?.Contains("429", StringComparison.OrdinalIgnoreCase) == true
                || outcome.ErrorMessage?.Contains("限流", StringComparison.Ordinal) == true;
            if (is429)
            {
                if (attempt < maxRateLimitRetries && budget.CheckBeforeNextCall().Allowed)
                {
                    await Task.Delay(backoff * (attempt + 1), cancellationToken).ConfigureAwait(false);
                    continue;
                }

                return outcome with { EndReason = LearnFastDomainConstants.RunEndReasons.RateLimited };
            }

            return outcome;
        }
    }

    private CookReadOnlyToolCallbacks BuildReadCallbacks(string courseId, IReadOnlyList<SourceManifestPayload> sources,
        DraftSession session, CapabilityProfile caps, IReadOnlyList<string>? preferredRefs = null)
    {
        var primarySource = sources.FirstOrDefault(s => s.Pages.Any(p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed));
        var primaryPage = primarySource?.Pages.FirstOrDefault(p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed);
        var defaultCitationId = primarySource is not null && primaryPage is not null
            ? $"cit_{primarySource.SourceId}_p{primaryPage.PageNumber}"
            : "cit_default";

        async Task<(string Json, IReadOnlyList<string> Ids)> SearchAsync(string query, CancellationToken ct)
        {
            var hits = await _retrieval.SearchAsync(courseId, query, topK: 8, candidates: 20, ct).ConfigureAwait(false);
            var ids = new List<string>();
            var evidencePairs = new List<KeyValuePair<string, CitationPayload>>();
            var sb = new StringBuilder();
            foreach (var h in hits)
            {
                var cid = $"cit_{h.SourceId}_p{h.Locator.Page ?? h.Locator.Slide ?? 1}";
                ids.Add(cid);
                var quote = h.Text.Length > 100 ? h.Text[..100] : h.Text;
                evidencePairs.Add(new KeyValuePair<string, CitationPayload>(cid, new CitationPayload { SourceId = h.SourceId, Locator = h.Locator, Quote = quote }));
                sb.AppendLine($"[{cid}] {h.Text}");
            }

            if (ids.Count == 0 && primarySource is not null && primaryPage is not null)
            {
                ids.Add(defaultCitationId);
                var quote = primaryPage.Text.Length > 100 ? primaryPage.Text[..100] : primaryPage.Text;
                evidencePairs.Add(new KeyValuePair<string, CitationPayload>(
                    defaultCitationId,
                    new CitationPayload { SourceId = primarySource.SourceId, Locator = new SourceLocatorPayload { Kind = "page", Page = primaryPage.PageNumber }, Quote = quote }));
                sb.AppendLine($"[{defaultCitationId}] {primaryPage.Text}");
            }

            session.RegisterEvidenceCitations(evidencePairs);
            return (ReuseKeyCalculator.WrapUntrustedSourceFence("search_results", sb.ToString()), ids);
        }

        Task<(string Text, IReadOnlyList<string> Ids)> ReadPageAsync(string sourceId, int pageNumber, CancellationToken ct)
        {
            var src = sources.FirstOrDefault(s => s.SourceId == sourceId);
            var pg = src?.Pages.FirstOrDefault(p => p.PageNumber == pageNumber && p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed);
            if (src is null || pg is null)
            {
                return Task.FromResult<(string, IReadOnlyList<string>)>(("（未找到已确认页面）", []));
            }

            var cid = $"cit_{src.SourceId}_p{pg.PageNumber}";
            var quote = pg.Text.Length > 100 ? pg.Text[..100] : pg.Text;
            session.RegisterEvidenceCitations([
                new KeyValuePair<string, CitationPayload>(cid, new CitationPayload { SourceId = src.SourceId, Locator = new SourceLocatorPayload { Kind = "page", Page = pg.PageNumber }, Quote = quote })
            ]);
            return Task.FromResult<(string, IReadOnlyList<string>)>((pg.Text, [cid]));
        }

        // 工具模式仅授权本轮实际读取的证据，不能因为预计算了页面就授予全部引用权限。
        if (caps.SupportsTools) return new CookReadOnlyToolCallbacks(SearchAsync, ReadPageAsync, string.Empty);

        // 无工具模型不能翻页。先放本主题所引用的页，剩余预算在已确认页间分配，给指令、修复轮次与输出留空间。
        var packed = new StringBuilder();
        var remaining = Math.Clamp(caps.ContextWindowTokens / 2, 256, 65536);
        var pages = sources.SelectMany(s => s.Pages.Where(p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed)
            .Select(p => (Source: s.SourceId, Page: p, Id: $"cit_{s.SourceId}_p{p.PageNumber}")))
            .OrderByDescending(row => preferredRefs?.Contains(row.Id) == true).ToArray();
        foreach (var row in pages)
        {
            remaining -= row.Id.Length + 5;
            if (remaining < 1) break;
            var text = LearnFast.Core.Chunking.DocumentChunker.BuildConfirmedPageText(row.Page);
            var length = Math.Min(text.Length, Math.Min(remaining, Math.Max(256, caps.ContextWindowTokens / 2 / pages.Length)));
            if (length == 0) continue;
            packed.Append('[').Append(row.Id).Append("] ").AppendLine(text[..length]);
            remaining -= length;
            session.RegisterEvidenceCitations([new(row.Id, new CitationPayload
            {
                SourceId = row.Source, Locator = new SourceLocatorPayload { Kind = "page", Page = row.Page.PageNumber },
                Quote = text[..Math.Min(100, length)]
            })]);
        }
        var prepacked = ReuseKeyCalculator.WrapUntrustedSourceFence("confirmed_pages", packed.ToString());
        return new CookReadOnlyToolCallbacks(SearchAsync, ReadPageAsync, prepacked);
    }

    private static string BuildBlindedReviewPrompt(ExercisePayload ex, out IReadOnlyList<int> displayOrder)
    {
        displayOrder = [];
        var sb = new StringBuilder();
        sb.AppendLine($"[exercise_id:{ex.Id}]");
        sb.AppendLine($"题型：{ex.Type}");
        sb.AppendLine($"题干：{ex.Prompt}");
        if (ex.Options is { Count: > 0 } opts)
        {
            // 按题目 ID 的确定性 SHA-256 种子打乱选项顺序（避免 .NET 进程级随机 String.GetHashCode 破坏跨进程确定性）。
            Span<byte> hash = stackalloc byte[32];
            SHA256.HashData(Encoding.UTF8.GetBytes(ex.Id), hash);
            var deterministicSeed = BinaryPrimitives.ReadInt32LittleEndian(hash);
            var rng = new Random(deterministicSeed);
            var indices = Enumerable.Range(0, opts.Count).ToList();
            if (ex.Type is LearnFastDomainConstants.ExerciseTypes.SingleChoice or LearnFastDomainConstants.ExerciseTypes.MultiChoice)
            {
                indices = indices.OrderBy(_ => rng.Next()).ToList();
                displayOrder = indices;
            }
            for (var i = 0; i < indices.Count; i++)
            {
                sb.AppendLine($"{(char)('A' + i)}. {opts[indices[i]]}");
            }
        }

        return sb.ToString();
    }

    private static (bool Allowed, string? Reason) CheckGuards(CookPipelineRequest request, CapabilityProfile initialCaps, BudgetLedger budget)
    {
        var nowCaps = request.CapabilitiesProvider();
        if (!nowCaps.Equals(initialCaps))
        {
            return (false, "运行期间能力快照发生变化，已暂停并等待用户确认。");
        }

        var decision = budget.CheckBeforeNextCall();
        return (decision.Allowed, decision.PauseReason);
    }

    private static bool HasReusableArtifact(TopicWorkState state, CookWorkItem item) => item.Kind switch
    {
        "lesson" => state.Lessons.Count > 0,
        "exercises" => state.Exercises.Count > 0,
        "cards" => state.Cards.Count > 0,
        _ => false
    };

    private async Task<CookPipelineResult> PauseRunAsync(
        string runJsonPath,
        string usageJsonPath,
        CookPipelineRequest request,
        CookOutlinePayload? outline,
        Dictionary<string, string> reuseKeys,
        Dictionary<string, string> unitStatuses,
        BudgetLedger budget,
        ConcurrentDictionary<string, CookRoleUsagePayload> roleUsage,
        string endReason,
        string? reason,
        int readyCount,
        int totalTopics,
        int reusedUnits,
        int executedUnits)
    {
        await PersistRunArtifactsAsync(runJsonPath, usageJsonPath, request, outline, request.OutlineApproved, reuseKeys, unitStatuses, budget, roleUsage, endReason, reason)
            .ConfigureAwait(false);
        return new CookPipelineResult(request.RunId, endReason, readyCount, totalTopics, reusedUnits, executedUnits, null, outline, reason);
    }

    private static async Task PersistRunArtifactsAsync(
        string runJsonPath,
        string usageJsonPath,
        CookPipelineRequest request,
        CookOutlinePayload? outline,
        bool outlineApproved,
        Dictionary<string, string> reuseKeys,
        Dictionary<string, string> unitStatuses,
        BudgetLedger budget,
        ConcurrentDictionary<string, CookRoleUsagePayload> roleUsage,
        string endReason,
        string? pauseReason)
    {
        var runRecord = new CookRunRecordPayload
        {
            RunId = request.RunId,
            CourseId = request.CourseId,
            ScaleTier = request.ScaleTier,
            PromptVersion = ReuseKeyCalculator.CurrentPromptVersion,
            AlgorithmVersion = ReuseKeyCalculator.CurrentAlgorithmVersion,
            ModelVersionDigest = request.ModelVersionDigest,
            EndReason = endReason,
            OutlineApproved = outlineApproved,
            CompletedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
            PauseReason = pauseReason,
            SourceIds = request.Sources.Select(source => source.SourceId).ToArray(),
            UnitReuseKeys = reuseKeys,
            UnitStatuses = unitStatuses,
            ApprovedOutline = outline
        };

        await AtomicJsonStore.WriteAsync(runJsonPath, runRecord, ContractsJsonContext.Default.CookRunRecordPayload, 1, 1).ConfigureAwait(false);

        var usageSummary = new CookUsageSummaryPayload
        {
            RunId = request.RunId,
            PriceSource = budget.PriceSource,
            TotalInputTokens = budget.TotalInputTokens,
            TotalOutputTokens = budget.TotalOutputTokens,
            TotalCachedInputTokens = budget.TotalCachedInputTokens,
            KnownCostSpent = budget.KnownCostSpent,
            DailyCosts = budget.DailyCosts,
            HasUnknownPriceUsage = budget.HasUnknownPriceUsage,
            ByRole = roleUsage.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal)
        };

        await AtomicJsonStore.WriteAsync(usageJsonPath, usageSummary, ContractsJsonContext.Default.CookUsageSummaryPayload, 1, 1).ConfigureAwait(false);
    }

    private sealed record CookWorkItem(
        string Kind,
        string TopicId,
        string UnitId,
        int Priority,
        string InputHash,
        ExercisePayload? Exercise = null, string? ReviewerAnswer = null);

    private sealed class TopicWorkState
    {
        private readonly object _lock = new();
        public CookOutlineTopicPayload Summary { get; }
        public List<LessonPayload> Lessons { get; private set; }
        public List<ExercisePayload> Exercises { get; private set; }
        public List<CardPayload> Cards { get; private set; }
        private readonly Dictionary<string, string> _reviewStatus = new(StringComparer.Ordinal);

        public TopicWorkState(CookOutlineTopicPayload summary, TopicFilePayload? existing)
        {
            Summary = summary;
            Lessons = existing?.Lessons.ToList() ?? [];
            Exercises = existing?.Exercises.ToList() ?? [];
            Cards = existing?.Cards.ToList() ?? [];
            if (existing is not null)
            {
                foreach (var ex in existing.Exercises)
                {
                    if (ex.Review.Status is "verified" or "corrected" or "disputed")
                    {
                        _reviewStatus[ex.Id] = ex.Review.Status;
                    }
                }
            }
        }

        public bool HasReusableArtifact(string kind)
        {
            lock (_lock)
            {
                return kind switch
                {
                    "lesson" => Lessons.Count > 0,
                    "exercises" => Exercises.Count > 0,
                    "cards" => Cards.Count > 0,
                    _ => false
                };
            }
        }

        public IReadOnlyList<ExercisePayload> GetExercisesSnapshot()
        {
            lock (_lock) return Exercises.ToList();
        }

        public bool HasReviewStatus(string exerciseId)
        {
            lock (_lock) return _reviewStatus.ContainsKey(exerciseId);
        }

        public void SetLessons(IReadOnlyList<LessonPayload> lessons)
        {
            lock (_lock) Lessons = lessons.ToList();
        }

        public void SetExercises(IReadOnlyList<ExercisePayload> exercises)
        {
            lock (_lock)
            {
                Exercises = exercises.ToList();
                _reviewStatus.Clear();
            }
        }

        public void SetCards(IReadOnlyList<CardPayload> cards)
        {
            lock (_lock) Cards = cards.ToList();
        }

        public void MarkExerciseReview(string exerciseId, string status)
        {
            lock (_lock) _reviewStatus[exerciseId] = status;
        }

        private readonly HashSet<string> _completed = new(StringComparer.Ordinal);

        public void CompleteUnit(string kind)
        {
            lock (_lock) _completed.Add(kind);
        }

        public void ReplaceAnswer(ExercisePayload corrected)
        {
            lock (_lock)
            {
                Exercises[Exercises.FindIndex(e => e.Id == corrected.Id)] = corrected;
                _reviewStatus[corrected.Id] = "corrected";
            }
        }

        public bool IsReadyToPublish()
        {
            lock (_lock)
            {
                return _completed.IsSupersetOf(["lesson", "exercises", "cards"]) && Lessons.Count > 0
                    && Exercises.Count > 0
                    && Cards.Count > 0
                    && Exercises.All(e => _reviewStatus.ContainsKey(e.Id));
            }
        }

        public TopicFilePayload ToTopicFilePayload()
        {
            lock (_lock)
            {
                var updatedEx = Exercises.Select(e =>
                    _reviewStatus.TryGetValue(e.Id, out var st)
                        ? e with { Review = e.Review with { Status = st } }
                        : e).ToList();
                return new TopicFilePayload
                {
                    TopicId = Summary.Id,
                    Lessons = Lessons,
                    Exercises = updatedEx,
                    Cards = Cards
                };
            }
        }
    }

    private sealed class DraftSession(string courseId, string runId, string? topic = null, string? exercise = null) : ICookDraftSession
    {
        public string? ExpectedTopicId => topic;
        public string? ExpectedExerciseId => exercise;
        private readonly HashSet<string> _allowed = new(StringComparer.Ordinal);
        private readonly Dictionary<string, CitationPayload> _evidenceCitations = new(StringComparer.Ordinal);
        private readonly object _sync = new();
        private int _rejections;

        public string CourseId { get; } = courseId;
        public string RunId { get; } = runId;
        public IReadOnlySet<string> AllowedEvidenceCitationIds
        {
            get { lock (_sync) return new HashSet<string>(_allowed, StringComparer.Ordinal); }
        }
        public IReadOnlyDictionary<string, CitationPayload>? AllowedEvidenceCitations
        {
            get { lock (_sync) return _evidenceCitations.Count > 0 ? new Dictionary<string, CitationPayload>(_evidenceCitations, StringComparer.Ordinal) : null; }
        }
        public int ValidationRejections => Volatile.Read(ref _rejections);
        public CookOutlinePayload? Outline { get; private set; }
        public CookDraftLessonPayload? LessonDraft { get; private set; }
        public CookDraftExercisesPayload? ExercisesDraft { get; private set; }
        public CookDraftCardsPayload? CardsDraft { get; private set; }
        public CookDraftAnswerPayload? AnswerDraft { get; private set; }
        public CookDraftVerdictPayload? VerdictDraft { get; private set; }

        public void AllowCitations(IEnumerable<string> citationIds)
        {
            lock (_sync)
            {
                foreach (var id in citationIds)
                {
                    if (!string.IsNullOrWhiteSpace(id)) _allowed.Add(id);
                }
            }
        }

        public void RegisterEvidenceCitations(IEnumerable<KeyValuePair<string, CitationPayload>> citations)
        {
            lock (_sync)
            {
                foreach (var (id, payload) in citations)
                {
                    if (!string.IsNullOrWhiteSpace(id))
                    {
                        _allowed.Add(id);
                        _evidenceCitations.TryAdd(id, payload);
                    }
                }
            }
        }

        public void RecordValidationRejection() => Interlocked.Increment(ref _rejections);
        public void RecordOutline(CookOutlinePayload outline) => Outline = outline;
        public void RecordLessonDraft(CookDraftLessonPayload lessonDraft) => LessonDraft = lessonDraft;
        public void RecordExercisesDraft(CookDraftExercisesPayload exercisesDraft) => ExercisesDraft = exercisesDraft;
        public void RecordCardsDraft(CookDraftCardsPayload cardsDraft) => CardsDraft = cardsDraft;
        public void RecordAnswerDraft(CookDraftAnswerPayload answerDraft) => AnswerDraft = answerDraft;
        public void RecordVerdictDraft(CookDraftVerdictPayload verdictDraft) => VerdictDraft = verdictDraft;
    }
}
