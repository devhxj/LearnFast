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
using LearnFast.Core.Calendar;
using LearnFast.Core.Cook;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Enhancers;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Persistence;
using Stages = LearnFast.Contracts.LearnFastDomainConstants.CookStages;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;
using Channels = LearnFast.Contracts.LearnFastDomainConstants.EventChannels;
using ReviewStatus = LearnFast.Contracts.LearnFastDomainConstants.ExerciseReviewStatuses;

namespace LearnFast.Infrastructure.Cook;

/// <summary>课程生成流程运行请求。</summary>
public sealed record CookPipelineRequest
{
    public required string CourseId { get; init; }
    public required string RunId { get; init; }
    public required IReadOnlyList<SourceManifestPayload> Sources { get; init; }
    public required Func<CapabilityProfile> CapabilitiesProvider { get; init; }
    public string ModelVersionDigest { get; init; } = "fake-baseline-v1";
    public string? ReasoningEffort { get; init; }
    public string ScaleTier { get; init; } = LearnFastDomainConstants.CourseScales.Compact;
    /// <summary>从新课读取检查进入规划时传入最后一次保存的书签。旧窗口不能接管已经更新或放弃的检查。</summary>
    public SourceReviewBookmark? ExpectedSourceReview { get; init; }
    /// <summary>从桌面编辑器批准或重排时，绑定最后一次保存的大纲检查点。写资料前须先确认该运行仍可编辑。</summary>
    public string? ExpectedRunHash { get; init; }
    /// <summary>桌面保存队列移交的原始文件版本，不进入模型、事件或运行清单。</summary>
    public SourceFileVersions? ExpectedSources { get; init; }
    /// <summary>新课首次发布的考试日期。它只影响本地调度，不进入提示、复用键或费用估计。</summary>
    public DateOnly? ExamDate { get; init; }
    public int MaxOutputTokens { get; init; } = 4_096;
    public bool OutlineApproved { get; init; }
    /// <summary>交互式批准携带原规划版本。自动化调用可用 OutlineApproved 直接批准未经修改的初始规划。</summary>
    public OutlineApproval? Approval { get; init; }
    /// <summary>仅接收用户预览后选用的本地图片。课程生成、重试或恢复都不调用图像模型。</summary>
    public CourseArtwork? Cover { get; init; }
    internal string? SavedCoverSha256 { get; init; }
    internal CookRunRecordPayload? PreviousRecord { get; init; }
    public Func<int>? ConcurrencyProvider { get; init; }
    /// <summary>区分保留恢复入口的暂停和明确取消。在观察到取消后读取，避免操作中途更换令牌。</summary>
    public Func<bool>? PauseOnCancellation { get; init; }
    public int MaxWriteConcurrency { get; init; } = 3;
    public int MaxRateLimitRetries { get; init; } = 2;
    public TimeSpan RateLimitBackoff { get; init; } = TimeSpan.FromSeconds(1);
    public BudgetLedger? Budget { get; init; }
}

/// <summary>课程生成流程执行结果汇总。</summary>
public sealed record CookPipelineResult(
    string RunId,
    string EndReason,
    int TopicsReady,
    int TotalTopics,
    int ReusedUnitsSkipped,
    int ExecutedUnits,
    string? GitCommitSha,
    CookOutlinePayload? Outline,
    string? PauseReason = null)
{
    public string? OutlineRevision { get; init; }
    /// <summary>暂停结果返回刚提交的磁盘版本，不另读一份可能属于后续编辑的记录。</summary>
    public CookRunSnapshot? Checkpoint { get; init; }
}

/// <summary>
/// 完整一期课程生成任务编排器（M1.4）：读取确认门禁 → 建索引 → 规划 → 大纲确认暂停 →
/// 收尾优先并发调度（裁判 &gt; 审题 &gt; 写作）→ 渐进标 <c>ready</c>「可先学」→ 装配定稿与 Git 快照。
/// </summary>
/// <remarks>
/// 单门课同一时刻只允许一个课程生成任务；每个单元按确定性 <see cref="ReuseKeyCalculator"/> 判定复用，
/// 中断续跑时命中未变更单元直接跳过（零重复模型调用）。模型调用期间不持有 SQLite 写事务。
/// </remarks>
public sealed partial class CookOrchestrator
{
    private readonly ICourseRepository _repository;
    private readonly IRetrievalService _retrieval;
    private readonly ISourcePageOcr? _ocr;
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
        CourseValidator? validator = null,
        ISourcePageOcr? ocr = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(retrieval);
        ArgumentNullException.ThrowIfNull(executor);
        ArgumentNullException.ThrowIfNull(grading);
        _repository = repository;
        _retrieval = retrieval;
        _ocr = ocr;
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
        var scale = CourseScaleProfile.Resolve(request.ScaleTier);

        var courseDir = _repository.GetCourseDirectory(request.CourseId);
        var runDir = PathSandbox.ResolveSafePath(courseDir, $"runs/{request.RunId}");
        var runJsonPath = PathSandbox.ResolveSafePath(runDir, "run.json");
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
        var stage = Stages.Plan;
        var readyTopics = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        var issues = new ConcurrentDictionary<string, CookUnitIssue>(StringComparer.Ordinal);
        var reuseKeys = new Dictionary<string, string>(StringComparer.Ordinal);
        var unitStatuses = new Dictionary<string, string>(StringComparer.Ordinal);
        CookOutlinePayload? outline = null;
        bool outlineApproved = false;

        void ScheduleEmit<TPayload>(string channel, string kind, string? runKey, TPayload payload, System.Text.Json.Serialization.Metadata.JsonTypeInfo<TPayload> typeInfo) =>
            pendingEmits.Add(EmitWithSeqAsync(channel, kind, runKey, _ => payload, typeInfo));

        Task EmitAsync<TPayload>(string channel, string kind, string? runKey, TPayload payload, System.Text.Json.Serialization.Metadata.JsonTypeInfo<TPayload> typeInfo) =>
            EmitWithSeqAsync(channel, kind, runKey, _ => payload, typeInfo);

        Task ReportStageAsync(string next, int total)
        {
            if (stage == next) return Task.CompletedTask;
            stage = next;
            return EmitAsync(LearnFastDomainConstants.EventChannels.CookStage, "stage", null,
                new CookStageEventPayload(request.RunId, stage, "running", readyTopics.Count, total),
                ContractsJsonContext.Default.CookStageEventPayload);
        }

        Task ReportUnitAsync(CookWorkItem item, string status, string? reason = null) =>
            EmitWithSeqAsync(LearnFastDomainConstants.EventChannels.CookProgress, "progress", item.UnitId,
                seq => new CookProgressEventPayload(request.RunId, seq, stage, item.Kind, item.UnitId, item.TopicId, status,
                    Reason: reason, ExerciseId: item.Exercise?.Id),
                ContractsJsonContext.Default.CookProgressEventPayload);

        Task FailUnitAsync(CookWorkItem item, string reason)
        {
            lock (stateLock) unitStatuses[item.UnitId] = "failed";
            issues[item.UnitId] = new(item.TopicId, item.UnitId, item.Kind, reason, item.Exercise?.Id);
            return ReportUnitAsync(item, "failed", reason);
        }

        Task<CookRunSnapshot> PersistAsync(string reason, string? detail = null) =>
            PersistRunArtifactsAsync(runJsonPath, usageJsonPath, request, outline, outlineApproved, reuseKeys,
                unitStatuses, budget, roleUsage, reason, detail,
                issues.Values.OrderBy(i => i.UnitId, StringComparer.Ordinal).ToArray(),
                readyTopics.Keys.Order(StringComparer.Ordinal).ToArray(), stage);

        async Task EmitWithSeqAsync<TPayload>(string channel, string kind, string? runKey, Func<long, TPayload> payloadFactory, System.Text.Json.Serialization.Metadata.JsonTypeInfo<TPayload> typeInfo)
        {
            await eventLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                // 在同一串行锁内递增序号并落盘，确保 events.jsonl 序号严格单调且无跳号。
                var seq = Interlocked.Increment(ref eventSeq);
                var payload = payloadFactory(seq);
                var json = JsonSerializer.Serialize(payload, typeInfo);
                var entry = new CookEventLogEntryPayload(seq, channel, request.RunId, runKey, kind, json, DateTimeOffset.UtcNow.ToString("O"));
                await AtomicJsonStore.AppendLineAsync(eventsPath, entry, ContractsJsonContext.Default.CookEventLogEntryPayload, CancellationToken.None).ConfigureAwait(false);
                // 在锁内按落盘顺序投递。没有 UI 调度器时订阅回调同步执行，不能让并行单元同时改动面板。
                _eventSink?.Publish(channel, payload);
            }
            finally
            {
                eventLock.Release();
            }
        }

        // 先提交可恢复状态，再通知前端。终止事件只含稳定的状态码，不把供应商错误正文复制进事件流。
        async Task<CookPipelineResult> StopAsync(string reason, string? detail = null)
        {
            // 重新规划未产出可供审核的新大纲时，原输入仍可恢复。不得把新规模或新模型的版本写到旧大纲上。
            if (request.ExpectedRunHash is not null && !EndReasons.IsTerminal(reason) &&
                request.PreviousRecord is { ApprovedOutline: { } previous } prior &&
                (outline is null || !outlineApproved && ReferenceEquals(outline, previous)))
            {
                outline = previous;
                outlineApproved = prior.OutlineApproved;
                request = request with
                {
                    ScaleTier = prior.ScaleTier, SavedCoverSha256 = prior.CoverSha256, ModelVersionDigest = prior.ModelVersionDigest
                };
            }
            var saved = await PersistAsync(reason, detail).ConfigureAwait(false);
            var total = outline?.Topics.Count ?? 0;
            var channel = reason switch
            {
                EndReasons.AwaitingOutlineApproval => Channels.CookApprovalRequired,
                EndReasons.Cancelled => Channels.CookCancelled,
                EndReasons.Paused or EndReasons.RateLimited => Channels.CookPaused,
                _ => Channels.CookFailed
            };
            var approval = reason == EndReasons.AwaitingOutlineApproval;
            var payload = approval
                ? new CookStageEventPayload(request.RunId, "outline_approval", "pending", 1, 1)
                : new CookStageEventPayload(request.RunId, stage, reason, readyTopics.Count, total);
            await EmitAsync(channel, approval ? "approval_required" : reason, approval ? "plan" : null,
                payload, ContractsJsonContext.Default.CookStageEventPayload).ConfigureAwait(false);
            return new(request.RunId, reason, readyTopics.Count, total, reusedUnits, executedUnits, null, outline, detail)
            {
                OutlineRevision = OutlineApproval.RevisionOf(reuseKeys.GetValueOrDefault("plan"), outline),
                Checkpoint = saved
            };
        }

        using var mutation = CourseMutation.Enter(courseDir);
        try
        {
            // 先核对用户刚刚确认的检查版本，再创建目录或写事件。旧请求不能让已放弃的草稿复活。
            var read = await AtomicJsonStore.ReadAsync(runJsonPath, ContractsJsonContext.Default.CookRunRecordPayload).ConfigureAwait(false);
            var priorRun = read.Value;
            if (request.ExpectedRunHash is { } baseline)
            {
                CookRunSnapshot.AssertCurrent(read, request.CourseId, request.RunId, baseline);
                if (priorRun!.SourceReview is not null ||
                    !priorRun.SourceIds.SequenceEqual(request.Sources.Select(s => s.SourceId), StringComparer.Ordinal))
                    throw new CookRunChangedException();
            }
            if (priorRun?.SourceEdits is not null && (request.Approval is not null || request.OutlineApproved))
                throw new CookRunChangedException();
            var fromReview = request.ExpectedSourceReview is not null || priorRun?.EndReason == EndReasons.AwaitingSourceReview;
            if (fromReview && !SourceReviewStore.Matches(read, courseDir, request.CourseId, request.RunId,
                    request.ExpectedSourceReview, request.Sources.Select(s => s.SourceId)))
                throw new CookRunChangedException();
            if (fromReview || request.ExpectedRunHash is not null)
                await SourceFileVersions.VerifyForPlanningAsync(_repository, request.CourseId, request.Sources, request.ExpectedSources)
                    .ConfigureAwait(false);
            if (fromReview)
            {
                // 写入 started 之前移交所有权。即使建索引或调用规划模型时退出，课程库也只能恢复生成流程。
                var starting = priorRun! with { EndReason = EndReasons.Running, SourceReview = null, ReviewAttachments = null, ReviewFileHashes = null };
                await AtomicJsonStore.WriteAsync(runJsonPath, starting, ContractsJsonContext.Default.CookRunRecordPayload,
                    LearnFastDomainConstants.CurrentCourseSchemaVersion, starting.SchemaVersion, read.ContentHash).ConfigureAwait(false);
                priorRun = null;
            }
            Directory.CreateDirectory(runDir);
            // 已取消的令牌仍需读取原账本及序号，才能在不丢失先前用量的情况下关闭旧的恢复入口。
            var usage = (await AtomicJsonStore.ReadAsync(usageJsonPath, ContractsJsonContext.Default.CookUsageSummaryPayload).ConfigureAwait(false)).Value;
            if (usage is not null)
            {
                if (usage.RunId != request.RunId) throw new InvalidDataException(nameof(usage.RunId));
                budget.Restore(usage);
                foreach (var pair in usage.ByRole) roleUsage[pair.Key] = pair.Value;
            }
            // 规划、审批和断点续跑共用同一个事件文件，序号取最后一条已持久化记录。
            if (File.Exists(eventsPath) && File.ReadLines(eventsPath).LastOrDefault(line => !string.IsNullOrWhiteSpace(line)) is { } last)
                eventSeq = JsonSerializer.Deserialize(last, ContractsJsonContext.Default.CookEventLogEntryPayload)?.Sequence
                    ?? throw new InvalidDataException("无法恢复课程生成事件序号。");
            // 1. 门禁：仅允许包含已确认资料页的课程进入规划（不变量 3）。
            var confirmedHashes = ReuseKeyCalculator.CollectConfirmedSourceHashes(request.Sources);
            if (confirmedHashes.Count == 0)
            {
                return await StopAsync(EndReasons.Failed, "没有已确认的资料页，无法进入规划阶段。").ConfigureAwait(false);
            }

            // 读取历史运行状态（支持中断续跑与 ReuseKey 跳过）。
            if (priorRun is not null)
            {
                request = request with { PreviousRecord = priorRun };
                if (request.ExamDate is null) request = request with { ExamDate = priorRun.ExamDate };
                reuseKeys = priorRun.UnitReuseKeys;
                unitStatuses = priorRun.UnitStatuses;
            }
            var resuming = priorRun is not null && !EndReasons.IsTerminal(priorRun.EndReason);
            cancellationToken.ThrowIfCancellationRequested();
            await EmitAsync(
                resuming ? Channels.CookResumed : Channels.CookStarted,
                resuming ? "resumed" : "started",
                null,
                new CookStageEventPayload(request.RunId, Stages.Plan, resuming ? "resumed" : "started", 0, 1),
                ContractsJsonContext.Default.CookStageEventPayload).ConfigureAwait(false);

            // 2. 重建课程检索索引（离线无嵌入时自动退回纯词法）。
            await _retrieval.RebuildCourseIndexAsync(request.CourseId, request.Sources, cancellationToken: cancellationToken).ConfigureAwait(false);
            using var reader = new CookSourceReader(request.CourseId, request.Sources, initialCaps, _retrieval, _ocr, cancellationToken);

            // 3. 规划阶段（命中 ReuseKey 直接复用已有大纲，零重复调用）。
            var planReuseKey = ReuseKeyCalculator.Compute(
                ReuseKeyCalculator.CurrentAlgorithmVersion,
                ReuseKeyCalculator.PromptVersionFor("planner"),
                "planner",
                request.ModelVersionDigest,
                request.ReasoningEffort,
                initialCaps,
                confirmedHashes.Append(scale.Tier));

            var examPaperIds = OutlineApproval.ExamPaperIds(request.Sources);
            var planReused = priorRun?.ApprovedOutline is not null
                && reuseKeys.TryGetValue("plan", out var prevPlanKey)
                && string.Equals(prevPlanKey, planReuseKey, StringComparison.Ordinal);
            if (planReused)
            {
                outline = priorRun!.ApprovedOutline!;
                reusedUnits++;
            }
            else
            {
                var guard = CheckGuards(request, initialCaps, budget);
                if (!guard.Allowed)
                {
                    return await StopAsync(EndReasons.Paused, guard.Reason).ConfigureAwait(false);
                }

                var planSession = new DraftSession(request.CourseId, request.RunId, scale) { ExamPaperIds = examPaperIds };
                var planCallbacks = reader.Bind(planSession);
                var planOutcome = await RunWithRateLimitRetryAsync(
                    new CookRoleRequest
                    {
                        RunId = request.RunId,
                        RunKey = "plan",
                        RoleName = "planner",
                        Instructions = "[role:planner] 你是课程规划专家，仅依据检索证据提交课程大纲。",
                        UserPrompt = "请基于已确认资料提交课程大纲，主题与公式表均须附引用，先修关系不得成环。",
                        Capabilities = initialCaps,
                        MaxIterations = scale.MaxIterations,
                        MaxOutputTokens = request.MaxOutputTokens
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
                cancellationToken.ThrowIfCancellationRequested();
                if (planOutcome.EndReason != EndReasons.Completed || planSession.Outline is null)
                {
                    return await StopAsync(planOutcome.EndReason == EndReasons.Completed ? EndReasons.Failed : planOutcome.EndReason,
                        planOutcome.ErrorMessage ?? "规划阶段未提交有效大纲。").ConfigureAwait(false);
                }

                outline = planSession.Outline;
                reuseKeys["plan"] = planReuseKey;
                unitStatuses["plan"] = "completed";
            }

            // 4. 人工确认大纲暂停点（未确认时落盘检查点并发出审批事件，不继续写作）。
            // 注意旧的批准只绑定命中复用键的那份大纲，资料或模型变化会产生一份需要重新审阅的大纲。
            var evidence = OutlineApproval.Evidence(outline, request.Sources);
            var revision = OutlineApproval.RevisionOf(planReuseKey, outline);
            if ((!planReused && (priorRun?.ApprovedOutline is not null || request.Approval is not null))
                || (request.Approval is { } approval && approval.Revision != revision)
                || (request.Approval is null && !request.OutlineApproved &&
                    !(planReused && priorRun!.OutlineApproved && request.ExpectedRunHash is null)))
            {
                return await StopAsync(EndReasons.AwaitingOutlineApproval, "等待用户确认课程大纲后继续。").ConfigureAwait(false);
            }

            var candidate = request.Approval?.ApplyTo(outline) ?? outline;
            var checkedPlan = _validator.ValidateOutline(candidate, evidence.Keys.ToHashSet(StringComparer.Ordinal), scale,
                editedByUser: request.Approval is not null || (planReused && priorRun!.OutlineApproved),
                examPaperIds: examPaperIds);
            if (!checkedPlan.IsValid)
            {
                // 审批被拒时保留原大纲，任何未校验的修订都不得进入检查点。
                return await StopAsync(EndReasons.AwaitingOutlineApproval, checkedPlan.Issues[0].Code).ConfigureAwait(false);
            }
            outline = candidate;
            outlineApproved = true;

            // 先发布不可变的图片，再让检查点和渐进发布的主题引用它。获批前不落盘，旧图也不会被覆写。
            // 无交互的暂停恢复沿用上次批准的选择。交互时用户可以重新选回内置插画。
            var cover = request.Cover;
            if (cover is null && request.Approval is null && planReused && priorRun is { OutlineApproved: true })
                cover = await CourseArtwork.TryLoadAsync(courseDir, priorRun.CoverSha256, cancellationToken).ConfigureAwait(false);
            if (cover is not null) await cover.SaveAsync(courseDir, cancellationToken).ConfigureAwait(false);
            request = request with { SavedCoverSha256 = cover?.Sha256 };

            // 5. 收尾优先并发调度（verdict=300 > review=200 > writing=100；任一主题通过即先标 ready「可先学」）。
            var draftFile = Path.Combine(runDir, "drafts.json");
            var checkpoint = priorRun is { EndReason: not LearnFastDomainConstants.RunEndReasons.Completed } && planReused
                ? (await AtomicJsonStore.ReadAsync(draftFile, ContractsJsonContext.Default.CookDraftCheckpoint, cancellationToken).ConfigureAwait(false)).Value
                : null;
            if (checkpoint is not null && checkpoint.ReuseKeys.GetValueOrDefault("plan") == planReuseKey)
            {
                reuseKeys = checkpoint.ReuseKeys;
                unitStatuses = checkpoint.Statuses;
            }
            else checkpoint = null;
            // 第一波写作也可以被暂停，须先持久化本次批准的大纲和权重。
            await PersistAsync(EndReasons.Running).ConfigureAwait(false);
            var existingManifest = await _repository.LoadManifestAsync(request.CourseId, cancellationToken).ConfigureAwait(false);
            var citations = new CookEvidence(outline, request.Sources, checkpoint?.Citations ?? existingManifest?.Citations);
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
                // 规划键覆盖资料、能力和规模，单个主题的完整协议覆盖标题、权重、先修与出处。
                // 不纳入大纲其他主题，局部调整仍能复用未改动的写作单元。
                var inputHash = ReuseKeyCalculator.ComputeTextSha256(planReuseKey + "\n" +
                    JsonSerializer.Serialize(t, ContractsJsonContext.Default.CookOutlineTopicPayload));
                EnqueueWork(new CookWorkItem("lesson", t.Id, CookUnitId.ForTopic(t.Id, "lesson"), 100, inputHash));
                // 只有练习生成受获批样卷题型影响。取消模板时课与卡仍可复用。
                var requestedTypes = outline.ExamTemplate?.Sections
                    .Where(section => ExamPlanner.CoversTopic(section, t.Id))
                    .Select(section => section.ExerciseType).OfType<string>().Distinct(StringComparer.Ordinal).ToArray() ?? [];
                var exerciseHash = requestedTypes.Length == 0 ? inputHash :
                    ReuseKeyCalculator.ComputeTextSha256(inputHash + "\n" + string.Join(',', requestedTypes));
                EnqueueWork(new CookWorkItem("exercises", t.Id, CookUnitId.ForTopic(t.Id, "exercises"), 100, exerciseHash,
                    RequestedTypes: requestedTypes));
                EnqueueWork(new CookWorkItem("cards", t.Id, CookUnitId.ForTopic(t.Id, "cards"), 100, inputHash));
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
            CourseManifestPayload BuildManifest(TopicFilePayload? pending = null) => (existingManifest ?? new CourseManifestPayload
            {
                Id = request.CourseId, Title = outline.CourseTitle,
                ExamDate = request.ExamDate is { } exam ? StudyDate.Write(exam) : null
            }) with
            {
                Title = outline.CourseTitle,
                CoverSha256 = request.SavedCoverSha256,
                Origin = request.Sources.Any(s => s.TrustLevel == LearnFastDomainConstants.TrustLevels.ExternalUntrusted)
                    ? LearnFastDomainConstants.CourseOrigins.External : existingManifest?.Origin ?? LearnFastDomainConstants.CourseOrigins.Local,
                Topics = outline.Topics.Select(t => new TopicSummaryPayload
                {
                    Id = t.Id, Title = t.Title, Weight = t.Weight, EstimatedMinutes = t.EstimatedMinutes,
                    PrereqTopicIds = t.PrereqTopicIds, File = $"topics/{t.Id}.json",
                    Status = readyTopics.ContainsKey(t.Id) ? LearnFastDomainConstants.TopicStatuses.Ready : LearnFastDomainConstants.TopicStatuses.NeedsReview
                }).ToList(),
                Citations = citations.ForManifest(pending),
                Glossary = outline.Glossary, FormulaSheet = outline.FormulaSheet,
                ExamTemplates = outline.ExamTemplate is { } template ? [template] : []
            };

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

                await ReportStageAsync(batch[0].Kind is "review" or "verdict" ? Stages.Review : Stages.Write,
                    outline.Topics.Count).ConfigureAwait(false);
                var tasks = batch.Select(async item =>
                {
                    if (Volatile.Read(ref fatalEndReason) is not null)
                    {
                        return;
                    }

                    var state = topicStates[item.TopicId];
                    var itemKey = ReuseKeyCalculator.Compute(
                        ReuseKeyCalculator.CurrentAlgorithmVersion,
                        ReuseKeyCalculator.PromptVersionFor(item.Kind),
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
                            && state.TryReuseArtifact(item.Kind, citations);
                    }

                    if (canReuse)
                    {
                        state.CompleteUnit(item.Kind);
                        Interlocked.Increment(ref reusedUnits);
                        await ReportUnitAsync(item, "completed").ConfigureAwait(false);
                        if (item.Kind == "exercises")
                        {
                            foreach (var ex in state.GetExercisesSnapshot())
                            {
                                if (!ExerciseReview.IsCurrent(ex))
                                {
                                    EnqueueWork(new CookWorkItem("review", item.TopicId, $"review:{ex.Id}", 200, ExerciseReview.Fingerprint(ex), Exercise: ex));
                                }
                            }
                        }

                        return;
                    }

                    // 复用既有结果不发请求，预算只在即将产生新用量时拦截。
                    var guard = CheckGuards(request, initialCaps, budget);
                    if (!guard.Allowed)
                    {
                        RecordFatalStop(EndReasons.Paused, guard.Reason);
                        return;
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    await ReportUnitAsync(item, "running").ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    var outcome = await ExecuteWorkItemAsync(
                        item,
                        state,
                        request,
                        reader,
                        initialCaps,
                        budget,
                        roleUsage,
                        citations,
                        EnqueueWork,
                        (ch, k, rk, p) => { ScheduleEmit(ch, k, rk, p, ContractsJsonContext.Default.CookAgentEventPayload); return Task.CompletedTask; },
                        cancellationToken).ConfigureAwait(false);

                    Interlocked.Increment(ref executedUnits);
                    cancellationToken.ThrowIfCancellationRequested();

                    if (outcome.EndReason is EndReasons.RateLimited or EndReasons.Paused)
                    {
                        RecordFatalStop(outcome.EndReason, outcome.ErrorMessage);
                        return;
                    }

                    if (outcome.EndReason is EndReasons.MaxIterations or EndReasons.Timeout)
                    {
                        // 单角色用尽修复次数或时间只阻止本主题发布。全局额度、限流、网络错误仍立即停派。
                        await FailUnitAsync(item, outcome.EndReason).ConfigureAwait(false);
                        return;
                    }
                    if (outcome.EndReason != EndReasons.Completed)
                    {
                        await FailUnitAsync(item, outcome.EndReason).ConfigureAwait(false);
                        RecordFatalStop(outcome.EndReason, null);
                        return;
                    }

                    lock (stateLock)
                    {
                        reuseKeys[item.UnitId] = itemKey;
                        unitStatuses[item.UnitId] = "completed";
                    }

                    state.CompleteUnit(item.Kind);

                    await ReportUnitAsync(item, "completed").ConfigureAwait(false);
                }).ToList();

                await Task.WhenAll(tasks).ConfigureAwait(false);

                // 并发任务全部结束后才快照，避免同一主题较早的半成品晚写入。未审核草稿永不写入可学习的 topics。
                var snapshot = new CookDraftCheckpoint(topicStates.ToDictionary(k => k.Key, k => k.Value.ToTopicFilePayload()),
                    citations.Checkpoint(), reuseKeys, unitStatuses);
                await AtomicJsonStore.WriteAsync(draftFile, snapshot, ContractsJsonContext.Default.CookDraftCheckpoint, 1, 1).ConfigureAwait(false);
                await PersistAsync(EndReasons.Running).ConfigureAwait(false);

                // 每波结束后立即检查是否已有主题完成写作+复核，达成者先写盘并标 ready「可先学」。
                foreach (var entry in outline.Topics)
                {
                    var tid = entry.Id;
                    var state = topicStates[tid];
                    if (!readyTopics.ContainsKey(tid) && state.IsReadyToPublish())
                    {
                        await ReportStageAsync(Stages.Assemble, outline.Topics.Count).ConfigureAwait(false);
                        var topicPayload = state.ToTopicFilePayload();
                        var manifest = BuildManifest(topicPayload);
                        var validation = _validator.ValidateNextTopic(manifest, topicPayload,
                            manifest.Citations.Keys.ToHashSet(StringComparer.Ordinal), publishedIds, scale: scale);
                        if (!validation.IsValid)
                        {
                            // 单份草稿合法仍可能跨主题重号或引用另一单元不存在的题。只失效所属单元，
                            // 同步改写复用检查点，防止下次恢复反复装配完全相同的坏草稿。
                            var parts = validation.Issues.Select(i => i.Part).Distinct().ToArray();
                            foreach (var part in parts.Contains(null) ? Enum.GetValues<DraftPart>() : parts.OfType<DraftPart>())
                            {
                                var kind = part switch
                                {
                                    DraftPart.Lesson => "lesson", DraftPart.Exercises => "exercises",
                                    DraftPart.Cards => "cards", _ => throw new ArgumentOutOfRangeException()
                                };
                                state.InvalidateUnit(kind);
                                await FailUnitAsync(new(kind, tid, CookUnitId.ForTopic(tid, kind), 0, ""), EndReasons.Failed).ConfigureAwait(false);
                            }
                            await AtomicJsonStore.WriteAsync(draftFile, snapshot, ContractsJsonContext.Default.CookDraftCheckpoint, 1, 1).ConfigureAwait(false);
                            await PersistAsync(EndReasons.Running).ConfigureAwait(false);
                            continue;
                        }
                        await _repository.SaveTopicAsync(request.CourseId, topicPayload, expectedBaselineHash: null, cancellationToken).ConfigureAwait(false);
                        citations.Publish(topicPayload);
                        readyTopics[tid] = 0;
                        // 先落主题，再提交含对应引用的清单，最后通知 UI。下一波取消仍可从上个已完成的主题继续。
                        await _repository.SaveManifestAsync(BuildManifest(), cancellationToken: cancellationToken).ConfigureAwait(false);
                        await PersistAsync(EndReasons.Running).ConfigureAwait(false);

                        // 争议是已发布题库的属性。复用、暂停恢复也按实际题库重发，不能把盲审结束误当作争议解决。
                        foreach (var exercise in topicPayload.Exercises.Where(e => !ExerciseEligibility.CanPractice(e)))
                        {
                            var reviewKey = $"verdict:{exercise.Id}";
                            await EmitWithSeqAsync(Channels.CookProgress, "needs_review", reviewKey,
                                seq => new CookProgressEventPayload(request.RunId, seq, Stages.Assemble, "verdict",
                                    reviewKey, tid, "needs_review", ExerciseId: exercise.Id),
                                ContractsJsonContext.Default.CookProgressEventPayload).ConfigureAwait(false);
                        }
                        await EmitWithSeqAsync(
                            LearnFastDomainConstants.EventChannels.CookProgress,
                            "topic_ready",
                            tid,
                            seq => new CookProgressEventPayload(request.RunId, seq, Stages.Assemble, "topic", tid, tid, "completed", LearnFastDomainConstants.TopicStatuses.Ready),
                            ContractsJsonContext.Default.CookProgressEventPayload).ConfigureAwait(false);
                    }
                }

                var observedFatalEnd = Volatile.Read(ref fatalEndReason);
                if (observedFatalEnd is not null)
                {
                    return await StopAsync(observedFatalEnd, Volatile.Read(ref fatalPauseReason)).ConfigureAwait(false);
                }
            }

            if (issues.Values.OrderBy(i => i.UnitId, StringComparer.Ordinal).FirstOrDefault() is { } first)
                return await StopAsync(first.Reason).ConfigureAwait(false);
            if (readyTopics.Count != outline.Topics.Count)
                return await StopAsync(EndReasons.Failed, "仍有主题未通过完整校验。").ConfigureAwait(false);

            // 6. 装配清单并定稿写盘 + Git 版本快照。
            await ReportStageAsync(Stages.FinalizeCourse, outline.Topics.Count).ConfigureAwait(false);
            var finalManifest = BuildManifest();

            await _repository.SaveManifestAsync(finalManifest, expectedBaselineHash: null, cancellationToken).ConfigureAwait(false);

            string? commitSha = null;
            if (_git is not null)
            {
                commitSha = _git.CommitCourseSnapshot(courseDir, $"cook: finalize run {request.RunId} ({readyTopics.Count}/{outline.Topics.Count} topics ready)");
            }

            await PersistAsync(EndReasons.Completed).ConfigureAwait(false);

            await EmitAsync(
                LearnFastDomainConstants.EventChannels.CookCompleted,
                "completed",
                null,
                new CookStageEventPayload(request.RunId, "completed", "completed", readyTopics.Count, outline.Topics.Count),
                ContractsJsonContext.Default.CookStageEventPayload).ConfigureAwait(false);

            return new CookPipelineResult(request.RunId, LearnFastDomainConstants.RunEndReasons.Completed,
                readyTopics.Count, outline.Topics.Count, reusedUnits, executedUnits, commitSha, outline)
            {
                OutlineRevision = OutlineApproval.RevisionOf(planReuseKey, outline)
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            var reason = request.PauseOnCancellation?.Invoke() == true ? EndReasons.Paused : EndReasons.Cancelled;
            // 取消可能发生在并发波次中间。只读取上次完整快照的复用键，不能把内存里的半波结果标成已完成。
            // 账本则要包含当前波次已经消费的用量。此处的短写入独立于已取消的令牌。
            var saved = (await AtomicJsonStore.ReadAsync(runJsonPath, ContractsJsonContext.Default.CookRunRecordPayload).ConfigureAwait(false)).Value;
            outline = saved?.ApprovedOutline;
            outlineApproved = saved?.OutlineApproved == true;
            // 使用最后一次完整落盘的同一个对象，避免早于批准的暂停清空大纲手稿或混用新旧规模。
            if (saved is not null)
            {
                request = request with
                {
                    PreviousRecord = saved, SavedCoverSha256 = saved.CoverSha256, ScaleTier = saved.ScaleTier,
                    ModelVersionDigest = saved.ModelVersionDigest
                };
                issues.Clear();
                foreach (var issue in saved.UnitIssues) issues[issue.UnitId] = issue;
                foreach (var id in saved.ReadyTopicIds ?? []) readyTopics[id] = 0;
            }
            reuseKeys = saved?.UnitReuseKeys ?? [];
            unitStatuses = saved?.UnitStatuses ?? [];
            return await StopAsync(reason).ConfigureAwait(false);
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

            eventLock.Dispose();
        }
    }

    private async Task<AgentRunOutcome> ExecuteWorkItemAsync(
        CookWorkItem item,
        TopicWorkState state,
        CookPipelineRequest request,
        CookSourceReader reader,
        CapabilityProfile initialCaps,
        BudgetLedger budget,
        ConcurrentDictionary<string, CookRoleUsagePayload> roleUsage,
        CookEvidence citations,
        Action<CookWorkItem> enqueue,
        Func<string, string, string, CookAgentEventPayload, Task> emitAgent,
        CancellationToken cancellationToken)
    {
        var scale = CourseScaleProfile.Resolve(request.ScaleTier);
        var session = new DraftSession(request.CourseId, request.RunId, scale, item.TopicId, item.Exercise?.Id);
        var callbacks = reader.Bind(session, state.Summary.SourceRefs, blindReview: item.Kind == "review");
        Func<string, string> restoreAnswer = static answer => answer;

        (string roleName, string submitTool, string instructions, string prompt) = item.Kind switch
        {
            "lesson" => ("lesson_writer", "submit_lesson",
                "[role:lesson_writer] 你是课程讲解作者，只能引用检索到的证据。",
                $"为主题 [topic_id:{item.TopicId}]编写课程讲解并调用 submit_lesson。"),
            "exercises" => ("exercise_writer", "submit_exercises",
                "[role:exercise_writer] 你是练习出题专家，题干与答案须自洽且无表情。",
                $"为主题 [topic_id:{item.TopicId}] 编写练习并调用 submit_exercises。" +
                    (item.RequestedTypes is { Count: > 0 } types ? $"在题量配额内优先覆盖样卷题型 {string.Join('、', types)}。" : "")),
            "cards" => ("card_writer", "submit_cards",
                "[role:card_writer] 你是闪卡作者，正背面简洁可溯源。",
                $"为主题 [topic_id:{item.TopicId}] 编写记忆闪卡并调用 submit_cards。"),
            "review" => ("reviewer", "submit_answer",
                "[role:reviewer] 你是独立审题专家，仅根据纯文本题干独立作答。",
                BuildBlindedReviewPrompt(item.Exercise!, out restoreAnswer)),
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
                UserPrompt = item.Kind == "review" ? prompt : prompt + "\n" +
                    ReuseKeyCalculator.WrapUntrustedSourceFence("topic", JsonSerializer.Serialize(state.Summary,
                        ContractsJsonContext.Default.CookOutlineTopicPayload)),
                Capabilities = initialCaps,
                MaxIterations = scale.MaxIterations,
                MaxOutputTokens = request.MaxOutputTokens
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

        if (session.LessonDraft is { } ld)
        {
            citations.Accept(ld.Citations);
            state.SetLessons(ld.Lessons);
        }

        if (session.ExercisesDraft is { } ed)
        {
            citations.Accept(ed.Citations);
            state.SetExercises(ed.Exercises);
            foreach (var ex in state.GetExercisesSnapshot())
            {
                if (!ExerciseReview.RequiresAnswer(ex)) continue;
                var revHash = ExerciseReview.Fingerprint(ex);
                enqueue(new CookWorkItem("review", item.TopicId, $"review:{ex.Id}", 200, revHash, Exercise: ex));
            }
        }

        if (session.CardsDraft is { } cd)
        {
            citations.Accept(cd.Citations);
            state.SetCards(cd.Cards);
        }

        if (item.Kind == "review" && item.Exercise is not null && session.AnswerDraft is { } ans)
        {
            var restored = restoreAnswer(ans.Answer);
            var graded = _grading.Grade(item.Exercise, restored);
            if (graded.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct)
            {
                state.MarkExerciseReview(item.Exercise.Id, ReviewStatus.Verified);
            }
            else
            {
                enqueue(new CookWorkItem("verdict", item.TopicId, $"verdict:{item.Exercise.Id}", 300, item.InputHash, Exercise: item.Exercise, ReviewerAnswer: restored));
            }
        }
        else if (item.Kind == "verdict" && item.Exercise is not null && session.VerdictDraft is { } verdict)
        {
            if (verdict.Status == ReviewStatus.Corrected)
            {
                // 不允许仅改变审核标签而保留已被判错的答案。修订键必须再次通过本地自检和整课校验。
                ExercisePayload? changed = null;
                if (!string.IsNullOrWhiteSpace(verdict.CorrectedAnswer))
                {
                    try
                    {
                        using var answer = JsonDocument.Parse(verdict.CorrectedAnswer);
                        changed = ExerciseReview.Correct(item.Exercise, answer.RootElement, verdict.Reason, _grading);
                    }
                    catch (JsonException) { /* 格式不确定时保留原题，标记需人工处理。 */ }
                }
                if (changed is null)
                    state.MarkExerciseReview(item.Exercise.Id, ReviewStatus.Disputed);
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
        // 每次重新进入角色执行器，其局部序号都会重置。转发到同一 runKey 时必须继续递增。
        var sequence = 0L;
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var timeout = request.Timeout;
        void Forward(CookAgentEventPayload evt) => onEvent?.Invoke(evt with { Sequence = Interlocked.Increment(ref sequence) });
        for (var attempt = 0; ; attempt++)
        {
            var outcome = await _executor.ExecuteRoleAsync(request, submitToolName, session, callbacks, Forward, cancellationToken).ConfigureAwait(false);
            budget.RecordCall(outcome.InputTokens, outcome.OutputTokens, outcome.CachedInputTokens);
            roleUsage.AddOrUpdate(
                request.RoleName,
                _ => new CookRoleUsagePayload(1, outcome.InputTokens, outcome.OutputTokens, outcome.CachedInputTokens),
                (_, old) => new CookRoleUsagePayload(old.Calls + 1, old.InputTokens + outcome.InputTokens, old.OutputTokens + outcome.OutputTokens, old.CachedInputTokens + outcome.CachedInputTokens));

            if (outcome.EndReason != EndReasons.RateLimited || attempt >= maxRateLimitRetries) return outcome;
            var decision = budget.CheckBeforeNextCall();
            if (!decision.Allowed) return outcome with { EndReason = EndReasons.Paused, ErrorMessage = decision.PauseReason };
            var wait = backoff * (attempt + 1);
            if (outcome.RetryAfter is { } minimum && minimum > wait) wait = minimum;
            // 供应商要求的等待超过单角色时限时保留检查点，不能提前重发，也不能无限悬挂。
            if (wait >= timeout - System.Diagnostics.Stopwatch.GetElapsedTime(started)) return outcome;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, cancellationToken).ConfigureAwait(false);
            var remaining = timeout - System.Diagnostics.Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) return outcome;
            request = request with { Timeout = remaining };
            // 退避期间并发单元仍可能消耗剩余额度。
            decision = budget.CheckBeforeNextCall();
            if (!decision.Allowed) return outcome with { EndReason = EndReasons.Paused, ErrorMessage = decision.PauseReason };
        }
    }


    /// <summary>题面和答案逆映射必须成对产生。补充可见坐标和几何时仍不传出原始部件名、题解、标签或答案值。</summary>
    private static string BuildBlindedReviewPrompt(ExercisePayload ex, out Func<string, string> restore)
    {
        restore = static answer => answer;
        var sb = new StringBuilder();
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
                restore = answer => GradingEngine.RestoreChoiceOrder(answer, indices);
            }
            for (var i = 0; i < indices.Count; i++)
            {
                sb.AppendLine($"{(char)('A' + i)}. {opts[indices[i]]}");
            }
        }

        var json = ContractsJsonContext.Default;
        switch (ex.Type)
        {
            case LearnFastDomainConstants.ExerciseTypes.Ordering:
                sb.AppendLine($"按顺序提交 {GradingEngine.ItemCount(ex)} 个零基编号，用逗号分隔。");
                break;
            case LearnFastDomainConstants.ExerciseTypes.DiagramLabeling when ExerciseDiagram.Create(ex) is { } diagram:
                sb.AppendLine("为图中的 part_id 填写标注，提交 JSON 对象。几何采用 SVG 坐标。");
                sb.AppendLine(JsonSerializer.Serialize(diagram.PublicParts, json.IReadOnlyListDiagramPartPayload));
                restore = diagram.RestoreResponse;
                break;
            case LearnFastDomainConstants.ExerciseTypes.Matching or LearnFastDomainConstants.ExerciseTypes.DiagramLabeling:
                sb.AppendLine("提交 JSON 对象，需填写的键为 " + JsonSerializer.Serialize(GradingEngine.PairKeys(ex).ToArray(), json.StringArray));
                break;
            case LearnFastDomainConstants.ExerciseTypes.CurvePrediction:
                sb.AppendLine("按横坐标顺序提交预测的纵坐标，用逗号分隔。横坐标为 " +
                    JsonSerializer.Serialize(GradingEngine.SamplePositions(ex).ToArray(), json.DoubleArray));
                if (ex.PredictionYRange is { } y) sb.AppendLine(FormattableString.Invariant($"纵轴范围 [{y.Min}, {y.Max}]"));
                break;
            case LearnFastDomainConstants.ExerciseTypes.Numeric when !string.IsNullOrWhiteSpace(ex.Unit):
                sb.AppendLine("使用单位 " + ex.Unit);
                break;
            case LearnFastDomainConstants.ExerciseTypes.Expression:
                if (ex.Variables is { Count: > 0 }) sb.AppendLine("变量 " + string.Join("、", ex.Variables));
                if (!string.IsNullOrWhiteSpace(ex.RequiredForm)) sb.AppendLine("形式要求 " + ex.RequiredForm);
                break;
        }
        return $"[exercise_id:{ex.Id}]\n" + ReuseKeyCalculator.WrapUntrustedSourceFence("exercise", sb.ToString());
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

    private static async Task<CookRunSnapshot> PersistRunArtifactsAsync(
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
        string? pauseReason,
        IReadOnlyList<CookUnitIssue> issues,
        IReadOnlyList<string> readyTopicIds,
        string stage)
    {
        var runRecord = new CookRunRecordPayload
        {
            RunId = request.RunId,
            CourseId = request.CourseId,
            ScaleTier = request.ScaleTier,
            ExamDate = request.ExamDate,
            CoverSha256 = request.SavedCoverSha256,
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
            UnitIssues = issues,
            ReadyTopicIds = readyTopicIds,
            Stage = stage,
            ApprovedOutline = outline,
            // 成功批准会创建新的大纲对象。只有回到同一份待编辑规划时才保留未提交的输入。
            OutlineEdits = !EndReasons.IsTerminal(endReason) && ReferenceEquals(request.PreviousRecord?.ApprovedOutline, outline)
                ? request.PreviousRecord?.OutlineEdits : null,
            // 取到可复核的规划（含相同输入的复用命中）才完成再次校对。预算不足、暂停或失败仍需回到资料页。
            SourceEdits = endReason != EndReasons.AwaitingOutlineApproval && !EndReasons.IsTerminal(endReason) && !outlineApproved
                ? request.PreviousRecord?.SourceEdits : null,
            StartedAtUtc = request.PreviousRecord?.StartedAtUtc,
            ExtraFields = request.PreviousRecord?.ExtraFields
        };

        var hash = await AtomicJsonStore.WriteAsync(runJsonPath, runRecord, ContractsJsonContext.Default.CookRunRecordPayload, 1, 1).ConfigureAwait(false);
        await SaveUsageAsync(usageJsonPath, request.RunId, budget, roleUsage).ConfigureAwait(false);
        return new(runRecord, hash);
    }

    private static async Task SaveUsageAsync(string usageJsonPath, string runId, BudgetLedger budget,
        ConcurrentDictionary<string, CookRoleUsagePayload> roleUsage)
    {
        var usageSummary = new CookUsageSummaryPayload
        {
            RunId = runId,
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
        ExercisePayload? Exercise = null, string? ReviewerAnswer = null, IReadOnlyList<string>? RequestedTypes = null);

    private sealed class TopicWorkState
    {
        private readonly object _lock = new();
        public CookOutlineTopicPayload Summary { get; }
        public List<LessonPayload> Lessons { get; private set; }
        public List<ExercisePayload> Exercises { get; private set; }
        public List<CardPayload> Cards { get; private set; }
        private readonly TopicFilePayload _original;
        private readonly HashSet<string> _reviewed = new(StringComparer.Ordinal);

        public TopicWorkState(CookOutlineTopicPayload summary, TopicFilePayload? existing)
        {
            Summary = summary;
            _original = existing is not null && existing.TopicId == summary.Id && CourseValidator.IsReadableTopic(existing)
                ? existing : new() { TopicId = summary.Id };
            Lessons = _original.Lessons.ToList();
            Exercises = _original.Exercises.Select(e =>
            {
                if (!ExerciseReview.RequiresAnswer(e))
                {
                    _reviewed.Add(e.Id);
                    return ExerciseReview.Record(e, ReviewStatus.RubricValidated);
                }
                if (!ExerciseReview.IsCurrent(e)) return e with { Review = new() };
                _reviewed.Add(e.Id);
                return e;
            }).ToList();
            Cards = _original.Cards.ToList();
        }

        public bool TryReuseArtifact(string kind, CookEvidence evidence)
        {
            lock (_lock)
            {
                return kind switch
                {
                    "lesson" => Lessons.Count > 0 && evidence.TryReuse(CitationReferences.FromLessons(Lessons)),
                    "exercises" => Exercises.Count > 0 && evidence.TryReuse(CitationReferences.FromExercises(Exercises)),
                    "cards" => Cards.Count > 0 && evidence.TryReuse(CitationReferences.FromCards(Cards)),
                    _ => false
                };
            }
        }

        public IReadOnlyList<ExercisePayload> GetExercisesSnapshot()
        {
            lock (_lock) return Exercises.ToList();
        }

        public void SetLessons(IReadOnlyList<LessonPayload> lessons)
        {
            lock (_lock) Lessons = lessons.ToList();
        }

        public void SetExercises(IReadOnlyList<ExercisePayload> exercises)
        {
            lock (_lock)
            {
                // 出题方可能带回旧的 verified 状态。暂停发生在盲审之前时，检查点也必须保持 pending。
                Exercises = exercises.Select(e => e with { Review = new() }).ToList();
                _reviewed.Clear();
                foreach (var open in exercises.Where(e => !ExerciseReview.RequiresAnswer(e)))
                    MarkExerciseReview(open.Id, ReviewStatus.RubricValidated);
            }
        }

        public void SetCards(IReadOnlyList<CardPayload> cards)
        {
            lock (_lock) Cards = cards.ToList();
        }

        public void MarkExerciseReview(string exerciseId, string status)
        {
            lock (_lock)
            {
                var index = Exercises.FindIndex(e => e.Id == exerciseId);
                Exercises[index] = ExerciseReview.Record(Exercises[index], status);
                _reviewed.Add(exerciseId);
            }
        }

        private readonly HashSet<string> _completed = new(StringComparer.Ordinal);

        public void CompleteUnit(string kind)
        {
            lock (_lock) _completed.Add(kind);
        }

        public void InvalidateUnit(string kind)
        {
            lock (_lock) _completed.Remove(kind);
        }

        public void ReplaceAnswer(ExercisePayload corrected)
        {
            lock (_lock)
            {
                Exercises[Exercises.FindIndex(e => e.Id == corrected.Id)] = corrected;
                _reviewed.Add(corrected.Id);
            }
        }

        public bool IsReadyToPublish()
        {
            lock (_lock)
            {
                return _completed.IsSupersetOf(["lesson", "exercises", "cards"]) && Lessons.Count > 0
                    && Exercises.Count > 0
                    && Cards.Count > 0
                    && Exercises.All(e => _reviewed.Contains(e.Id));
            }
        }

        public TopicFilePayload ToTopicFilePayload()
        {
            lock (_lock)
            {
                return _original with
                {
                    Lessons = Lessons,
                    Exercises = Exercises.ToArray(),
                    Cards = Cards
                };
            }
        }
    }

    private sealed class DraftSession(string courseId, string runId, CourseScaleProfile scale, string? topic = null, string? exercise = null) : ICookDraftSession
    {
        public CourseScaleProfile Scale => scale;
        public string? ExpectedTopicId => topic;
        public string? ExpectedExerciseId => exercise;
        public IReadOnlySet<string>? ExamPaperIds { get; init; }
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
