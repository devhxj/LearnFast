using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Cook;
using LearnFast.Infrastructure.Cook;

namespace LearnFast.App.UI.Pages;

/// <summary>新建、检查、规划与批准共享一个运行号。审批前不启动写作，暂停后复用同一份检查点。</summary>
public sealed partial class MainPage
{
    private IngestReviewState? _review;
    private CookPanelState? _panel;
    private string? _draftCourseId;
    private string _seed = string.Empty;
    private readonly List<string> _files = [];
    private CancellationTokenSource? _cooking;
    private bool _reading;
    private bool _pauseRequested;
    private bool _outlineApproved;
    private int _concurrency = 3;

    private IReadOnlyList<CookRunRecordPayload> _pending = [];

    /// <summary>恢复检查点只导航到检查或大纲。重启应用本身不会发送模型请求。</summary>
    public async Task RestoreCookAsync(CookRunRecordPayload run)
    {
        EnsureInitializedFromProps();
        if (_runtime is null || _reading || _cooking is not null) return;
        var sources = new List<SourceManifestPayload>();
        foreach (var sourceId in run.SourceIds)
            sources.Add(await _runtime.CourseRepository.LoadSourceAsync(run.CourseId, sourceId) ?? throw new InvalidDataException(sourceId));
        DispatchUi(() =>
        {
            if (_cooking is not null || _reading) return;
            _scaleTier.Value = run.ScaleTier;
            _review = new IngestReviewState(sources);
            _draftCourseId = run.CourseId;
            _editableOutline = run.ApprovedOutline;
            _outlineApproved = false;
            _concurrency = _runtime.Settings.MaxTopicConcurrency;
            _panel = new CookPanelState { RunId = run.RunId, MaxWriteConcurrency = _concurrency };
            _runtime.Lifecycle.ActiveCookPanel = _panel;
            NavigateTo(_editableOutline is null || !_review.CanEnterPlanning() ? TabIngestReview : TabOutline);
        });
    }

    private async Task PickMaterialAsync()
    {
        if (_runtime is null) return;
        var path = await _runtime.FileDialogs.PickOpenFileAsync(AppStrings.Get("new_course.mode_files"),
            ["pdf", "pptx", "docx", "jpg", "jpeg", "png", "webp", "bmp", "srt", "vtt", .. LearnFast.Infrastructure.Speech.AudioIngestTranscriber.Extensions]);
        if (path is not null) DispatchUi(() => AddFile(path));
    }

    private void AddFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || _reading) return;
        if (!_files.Contains(path, StringComparer.Ordinal)) _files.Add(path);
        _workflowVersion.Value++;
    }

    /// <summary>读取本地用户选择的资料，或创建主题种子。源文件路径不写入课程清单。</summary>
    public async Task PrepareMaterialsAsync(string? seed, IReadOnlyList<string> files)
    {
        EnsureInitializedFromProps();
        if (_runtime is null || _reading || _cooking is not null) return;
        if (string.IsNullOrWhiteSpace(seed) && files.Count == 0)
        {
            SetStatusAndRefresh(AppStrings.Get("ingest.blocked_hint"));
            return;
        }
        _reading = true;
        var id = $"c-{Guid.NewGuid():N}";
        var sources = new List<SourceManifestPayload>();
        try
        {
            if (!string.IsNullOrWhiteSpace(seed))
            {
                var title = seed.Split('\n', 2)[0].Trim();
                sources.Add(await _runtime.Ingest.CreateTopicSeedAsync(id, "seed", title, seed));
            }
            foreach (var file in files)
            {
                if (LearnFast.Infrastructure.Speech.AudioIngestTranscriber.Extensions.Contains(Path.GetExtension(file).TrimStart('.'), StringComparer.OrdinalIgnoreCase))
                {
                    sources.Add(await _runtime.AudioTranscriber.TranscribeToSourceAsync(id, $"s{sources.Count + 1}", file));
                    continue;
                }
                sources.Add(await _runtime.Ingest.IngestSourceAsync(id, $"s{sources.Count + 1}", file,
                    onProgress: (page, total, _) => SetStatusAndRefresh($"{Path.GetFileName(file)} · {page}/{total}")));
            }
            BeginReview(id, sources);
        }
        finally { DispatchUi(() => _reading = false); }
    }

    private void BeginReview(string id, List<SourceManifestPayload> sources)
    {
        if (_runtime is null) return;
        DispatchUi(() =>
        {
            _review = new IngestReviewState(sources);
            _draftCourseId = id;
            _editableOutline = null;
            _outlineApproved = false;
            _concurrency = _runtime.Settings.MaxTopicConcurrency;
            _panel = new CookPanelState { RunId = $"run-{Guid.NewGuid():N}", MaxWriteConcurrency = _concurrency };
            _runtime.Lifecycle.ActiveCookPanel = _panel;
            NavigateTo(TabIngestReview);
        });
    }

    private async Task RecognizePageAsync(string sourceId, int pageNo, bool vision = false)
    {
        if (_runtime is null || _draftCourseId is null || _review is not { } review) return;
        var before = review.SelectedPage;
        if (vision)
        {
            if (before?.ImagePath is not { } image || !_runtime.BuildCapabilitySnapshot().VisionAvailable) return;
            var courseDir = _runtime.CourseRepository.GetCourseDirectory(_draftCourseId);
            var path = LearnFast.Core.Security.PathSandbox.ResolveSafePath(courseDir, $"sources/{sourceId}/{image}");
            var text = await _runtime.Enhancers.TranscribePageAsync(await File.ReadAllBytesAsync(path));
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidDataException(AppStrings.Get("share.vision_title"));
            DispatchUi(() =>
            {
                if (review != _review || !ReferenceEquals(before, review.SelectedPage)) return;
                review.ReplaceText(sourceId, pageNo, text);
                _workflowVersion.Value++;
            });
            return;
        }
        var lines = await _runtime.Ingest.ReOcrRegionAsync(_draftCourseId, sourceId, pageNo);
        DispatchUi(() =>
        {
            // OCR 完成前用户可能已经修改正文，不让迟到的识别结果覆盖手动更正。
            if (before is null || !ReferenceEquals(before, review.SelectedPage) || lines.Count == 0) return;
            review.ReplaceText(sourceId, pageNo, string.Join('\n', lines.Select(line => line.Text)), lines);
            _workflowVersion.Value++;
        });
    }

    private void StopCook(bool pause)
    {
        if (_cooking is null) return;
        _pauseRequested = pause;
        _cooking.Cancel();
    }

    /// <summary>把读取检查快照交给宿主。等待大纲确认时返回控制权，续跑时只提交已选权重。</summary>
    public async Task RunCookAsync(bool approve)
    {
        if (_runtime is not { } runtime || _panel is not { } panel || _draftCourseId is not { } id
            || _review is not { } review || _cooking is not null || !review.CanEnterPlanning()) return;
        if (approve && _editableOutline is null) return;
        if (!runtime.UseFakeAi && string.IsNullOrWhiteSpace(runtime.LlmConfig.ApiKey))
        {
            NavigateTo(TabSettings);
            SetStatusAndRefresh(AppStrings.Get("main.probe_tools_offline"));
            return;
        }
        var sources = review.Sources.ToArray();
        _outlineApproved = approve;
        var config = runtime.LlmConfig;
        var request = new CookPipelineRequest
        {
            RunId = panel.RunId, CourseId = id, Sources = sources, ScaleTier = _scaleTier.Value,
            CapabilitiesProvider = runtime.BuildCapabilitySnapshot, OutlineApproved = approve,
            ApprovedWeights = approve ? _editableOutline!.Topics.ToDictionary(t => t.Id, t => t.Weight) : null,
            ModelVersionDigest = runtime.UseFakeAi ? "fake-baseline-v1" :
                ReuseKeyCalculator.ComputeTextSha256($"{config.Protocol}|{config.Endpoint}|{config.Model}"),
            ReasoningEffort = config.ReasoningEffort, ConcurrencyProvider = () => Volatile.Read(ref _concurrency)
        };
        var cancellation = _cooking = new CancellationTokenSource();
        _pauseRequested = false;
        panel.IsPaused = false;
        panel.IsRunning = true;
        panel.PauseReason = null;
        NavigateTo(TabCookPanel);
        var subscriptions = new List<IDisposable>();
        BudgetLedger? budget = null;
        void ShowUsage()
        {
            if (budget is null) return;
            panel.TotalInputTokens = budget.TotalInputTokens;
            panel.TotalOutputTokens = budget.TotalOutputTokens;
            panel.HasUnknownPriceUsage = budget.HasUnknownPriceUsage;
            panel.KnownCostSpent = budget.KnownCostSpent;
        }
        void Subscribe<T>(string channel, Func<T, bool> apply) =>
            subscriptions.Add(runtime.EventBus.Subscribe<T>(channel, evt => DispatchUi(() =>
            {
                if (ReferenceEquals(panel, _panel) && apply(evt)) { ShowUsage(); _workflowVersion.Value++; }
            })));
        try
        {
            Subscribe<CookProgressEventPayload>(LearnFastDomainConstants.EventChannels.CookProgress,
                evt => evt.RunId == panel.RunId && panel.ApplyProgressEvent(evt));
            Subscribe<CookStageEventPayload>(LearnFastDomainConstants.EventChannels.CookStarted,
                evt => evt.RunId == panel.RunId && panel.ApplyStageEvent(evt));
            Subscribe<CookStageEventPayload>(LearnFastDomainConstants.EventChannels.CookCompleted,
                evt => evt.RunId == panel.RunId && panel.ApplyStageEvent(evt));
            var keys = new List<string> { "plan" };
            foreach (var topic in _editableOutline?.Topics ?? [])
                foreach (var lane in new[] { "lesson", "exercises", "cards" }) keys.Add($"topic:{topic.Id}:{lane}");
            foreach (var key in keys)
                Subscribe<CookAgentEventPayload>(LearnFastDomainConstants.EventChannels.CookAgent(key),
                    evt => evt.RunId == panel.RunId && panel.ApplyAgentEvent(evt));

            foreach (var source in sources) await runtime.CourseRepository.SaveSourceAsync(id, source, cancellation.Token);
            var date = CourseWorkspace.LocalDate(DateTimeOffset.UtcNow);
            var other = config.MaxDailyCost.HasValue
                ? await runtime.CourseRepository.ReadOtherRunCostsAsync(date, id, panel.RunId, cancellation.Token) : 0;
            var pricing = new ModelPricing(config.InputPricePerMillion, config.OutputPricePerMillion,
                config.CachedInputPricePerMillion, config.PriceSource, config.PriceVerifiedDate);
            budget = new BudgetLedger(pricing, config.MaxRunTokens, config.MaxRunCost, config.MaxDailyCost, other, date);
            request = request with { Budget = budget };
            var runner = runtime.CreateCookOrchestrator(sources);
            var result = await runner.RunAsync(request, cancellation.Token);
            DispatchUi(() =>
            {
                ShowUsage();
                if (result.Outline is { } outline)
                {
                    _editableOutline = outline;
                    panel.RegisterOutlineTopics(outline);
                }
                panel.IsPaused = result.EndReason != LearnFastDomainConstants.RunEndReasons.Completed;
                panel.PauseReason = _pauseRequested ? AppStrings.Get("cook.pause") : result.PauseReason;
                if (result.EndReason == "awaiting_outline_approval") { _outlineApproved = false; NavigateTo(TabOutline); }
                else if (result.TopicsReady > 0)
                {
                    RunUiAction(LoadLibraryAsync);
                    if (result.EndReason == LearnFastDomainConstants.RunEndReasons.Completed)
                    {
                        _files.Clear();
                        _seed = string.Empty;
                    }
                }
                if (panel.IsPaused) RunUiAction(LoadLibraryAsync);
                _workflowVersion.Value++;
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            DispatchUi(() => panel.IsPaused = true);
        }
        finally
        {
            foreach (var subscription in subscriptions) subscription.Dispose();
            DispatchUi(() =>
            {
                panel.IsRunning = false;
                _cooking = null;
                cancellation.Dispose();
                _workflowVersion.Value++;
            });
        }
    }
}
