using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Cook;
using LearnFast.Core.Calendar;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Enhancers;
using LearnFast.Infrastructure.Ingest;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;
using Stages = LearnFast.Contracts.LearnFastDomainConstants.CookStages;

namespace LearnFast.App.UI.Pages;

/// <summary>新建、检查、规划与批准共享一个运行号。审批前不启动写作，暂停后复用同一份检查点。</summary>
public sealed partial class MainPage
{
    private IngestReviewState? _review;
    private CookPanelState? _panel;
    private string? _draftCourseId;
    private DateOnly? _draftExamDate;
    private string _examDateInput = "";
    private int? _targetDifficulty;
    private string _seed = string.Empty;
    private string _pasted = string.Empty;
    private string _webAddress = string.Empty;
    private bool _usePaste;
    private bool _useWeb;
    private readonly List<string> _files = [];
    private CancellationTokenSource? _cooking;
    private bool _cookPresentationPending;
    private volatile bool _pauseRequested;
    private bool _outlineApproved;
    private OutlineEditSession? _outlineSession;
    private int _concurrency = 3;

    private IReadOnlyList<CookRunRecordPayload> _pending = [];

    private void TrackOutline(CookRunSnapshot? checkpoint)
    {
        _outlineSession = null;
        if (_runtime is null || OutlineEditor is not { } editor || checkpoint is null ||
            EndReasons.IsTerminal(checkpoint.Record.EndReason)) return;
        if (checkpoint.Record.OutlineEdits is { } edits && !editor.Restore(edits))
            _statusBanner.Value = AppStrings.Get("outline.invalid_draft");
        _outlineSession = new(_runtime.CourseRepository, checkpoint, editor, (session, saved) => DispatchUi(() =>
        {
            if (session != _outlineSession || _dataRetired) return;
            _pending = _pending.Select(item => item.CourseId == saved.CourseId && item.RunId == saved.RunId ? saved : item).ToArray();
            if (ActiveTabId == TabCourses) _workflowVersion.Value++;
        }));
    }

    private Task SaveOutline(bool periodic = false)
    {
        if (_outlineSession is not { } session || _cooking is not null || _dataRetired || _dataRequest is not null)
            return Task.CompletedTask;
        var previous = session.Pending;
        var save = session.Save(periodic);
        if (previous != save) RunBackgroundSave(() => save);
        return save;
    }

    // 同一时刻只有检查或大纲其中一份会话拥有写入权。切换草稿前等最后一次提交完成。
    private Task SaveCourseDraft() => _outlineSession is null ? SaveSourceReview() : SaveOutline();

    /// <summary>恢复检查、待批准的大纲或已批准的生成进度。重启应用本身不会发送模型请求。</summary>
    public async Task RestoreCookAsync(CookRunRecordPayload run)
    {
        EnsureInitializedFromProps();
        if (_runtime is not { } runtime || MaterialsBusy || _cooking is not null || EndReasons.IsTerminal(run.EndReason)) return;
        var previous = _panel;
        var version = ++_restoreVersion;
        _confirmDiscard = null;
        try { await SaveCourseDraft().ConfigureAwait(false); }
        catch (CookRunChangedException) when (previous?.RunId == run.RunId)
        {
            // 用户已明确选择重开同一条磁盘记录。旧版本保存冲突不能封死重新读取的入口。
        }
        // 库中按钮可能早于最后一次保存或定稿。重新读取当前版本，目录枚举、图片解码和原件校验都留在后台。
        var repository = runtime.CourseRepository;
        var config = runtime.LlmConfig;
        var (saved, review, cover, panel) = await Task.Run<(CookRunSnapshot?, IngestReviewState?, CourseArtwork?, CookPanelState?)>(async () =>
        {
            var snapshot = await repository.LoadPendingSnapshotAsync(run.CourseId, run.RunId);
            if (snapshot?.Record is not { } current) return (null, null, null, null);
            var art = current.CoverSha256 is null ? null :
                await CourseArtwork.TryLoadAsync(repository.GetCourseDirectory(current.CourseId), current.CoverSha256);
            var sources = new List<SourceManifestPayload>();
            foreach (var sourceId in current.SourceIds)
                sources.Add(await repository.LoadSourceAsync(current.CourseId, sourceId) ?? throw new InvalidDataException(sourceId));
            var state = new IngestReviewState(sources);
            // 调序不改变原页号。页已不存在时保留状态机选择的首项。
            if (current.SourceReview is { } bookmark &&
                sources.Any(s => s.SourceId == bookmark.SourceId && s.Pages.Any(p => p.PageNumber == bookmark.PageNumber)))
            {
                state.SelectedSourceId = bookmark.SourceId;
                state.SelectedPageNumber = bookmark.PageNumber;
            }
            var progress = new CookPanelState { RunId = current.RunId };
            if (current.SourceReview is null)
            {
                var date = CourseWorkspace.LocalDate(DateTimeOffset.UtcNow);
                var ledger = await BudgetLedger.OpenAsync(repository, config, current.CourseId, current.RunId, date, preview: true);
                var manifest = current.OutlineApproved ? await repository.LoadManifestAsync(current.CourseId) : null;
                var published = manifest?.Topics.Where(t => t.Status == LearnFastDomainConstants.TopicStatuses.Ready)
                    .Select(t => t.Id).ToHashSet(StringComparer.Ordinal) ?? [];
                progress.Restore(current, published, ledger.ReadTotals());
                foreach (var id in published)
                    if (progress.CanOpenTopicForEarlyStudy(id) && await repository.LoadTopicAsync(current.CourseId, id) is { } topic)
                        progress.SyncDisputes([topic]);
            }
            return (snapshot, state, art, progress);
        }).ConfigureAwait(false);
        if (saved is null || review is null || panel is null) return;
        run = saved.Record;
        DispatchUi(() =>
        {
            if (_cooking is not null || MaterialsBusy || _restoreVersion != version || !ReferenceEquals(previous, _panel)
                || (_panel?.RunId == run.RunId && _panel.IsTerminal)) return;
            _scaleTier.Value = run.ScaleTier;
            DiscardAttachment();
            _review = review;
            _sourceReview = null;
            if (run.SourceReview is not null) TrackReview(run, _review);
            _draftCourseId = run.CourseId;
            _draftExamDate = run.ExamDate;
            var revision = OutlineApproval.RevisionOf(run.UnitReuseKeys.GetValueOrDefault("plan"), run.ApprovedOutline);
            OutlineEditor = run.ApprovedOutline is null ? null :
                new(run.ApprovedOutline, revision, CourseScaleProfile.Resolve(run.ScaleTier), _review.Sources, _runtime.Validator, cover);
            TrackOutline(saved);
            _outlineApproved = run.OutlineApproved && OutlineEditor is not null && run.OutlineEdits is null;
            _concurrency = _runtime.Settings.MaxTopicConcurrency;
            _panel = panel;
            _panel.MaxWriteConcurrency = _concurrency;
            if (OutlineEditor is not null && !_outlineApproved)
            {
                _panel.RegisterOutlineTopics(OutlineEditor.Draft);
                _panel.Finish(EndReasons.AwaitingOutlineApproval);
            }
            _runtime.Lifecycle.ActiveCookPanel = _panel;
            NavigateTo(OutlineEditor is null || !_review.CanEnterPlanning() ? TabIngestReview :
                _outlineApproved ? TabCookPanel : TabOutline);
        });
    }

    // 移除仍属大纲编辑，用户可在批准前撤销，不能从监视器直接丢弃课程文件或已确认内容。
    private void AmendOutline(CookPanelState panel, string? removeTopicId = null)
    {
        if (_cooking is not null || panel != _panel || OutlineEditor is not { } editor || panel.IsTerminal) return;
        if (removeTopicId is not null)
        {
            if (editor.Draft.Topics.Count <= 1 || !panel.PendingItems.Any(i => i.TopicId == removeTopicId) ||
                panel.CanOpenTopicForEarlyStudy(removeTopicId)) return;
            editor.RemoveTopic(removeTopicId);
        }
        _outlineApproved = false;
        panel.RegisterOutlineTopics(editor.Draft);
        panel.Finish(EndReasons.AwaitingOutlineApproval);
        NavigateTo(TabOutline);
    }

    private async Task PickMaterialAsync()
    {
        if (_runtime is null) return;
        var path = await _runtime.FileDialogs.PickOpenFileAsync(AppStrings.Get("new_course.mode_files"),
            SourceFileFormats.Extensions);
        if (path is not null) DispatchUi(() => AddFile(path));
    }

    private void AddFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || MaterialsBusy || !SourceFileFormats.SupportsPath(path)) return;
        path = Path.GetFullPath(path);
        if (!_files.Contains(path, StringComparer.Ordinal)) _files.Add(path);
        _workflowVersion.Value++;
    }

    /// <summary>读取本地用户选择的资料，或创建主题种子。源文件路径不写入课程清单。</summary>
    public async Task PrepareMaterialsAsync(string? seed, IReadOnlyList<string> files, string? examDate = null,
        int? targetDifficulty = null, string? pasted = null, string? webAddress = null)
    {
        EnsureInitializedFromProps();
        if (_runtime is null || MaterialsBusy || _cooking is not null) return;
        if (string.IsNullOrWhiteSpace(seed) && files.Count == 0 && string.IsNullOrWhiteSpace(pasted) && string.IsNullOrWhiteSpace(webAddress))
        {
            SetStatusAndRefresh(AppStrings.Get("ingest.blocked_hint"));
            return;
        }
        if (!string.IsNullOrWhiteSpace(webAddress) && WebMaterialReader.PublicPage(webAddress) is null)
        {
            SetStatusAndRefresh(AppStrings.Get("new_course.bad_address"));
            return;
        }
        var exam = StudyDate.Parse(examDate?.Trim());
        if (!string.IsNullOrWhiteSpace(examDate) && exam is null)
        {
            SetStatusAndRefresh(AppStrings.Get("new_course.invalid_date"));
            return;
        }
        // 文本规范化、切片与序列化可能在第一个异步文件操作前全部完成。文件选择留在 UI 线程。
        var selected = files.ToArray();
        await ReadMaterialsAsync((id, ct) => Task.Run<PreparedSources?>(async () =>
        {
            var sources = new List<SourceManifestPayload>();
            if (!string.IsNullOrWhiteSpace(seed))
            {
                var goal = seed.Trim();
                var title = goal.Split('\n', 2)[0].Trim();
                sources.Add(await _runtime.Ingest.CreateTopicSeedWithDifficultyAsync(id, "seed", title, goal, targetDifficulty, cancellationToken: ct));
            }
            if (!string.IsNullOrWhiteSpace(pasted))
                sources.Add(await _runtime.TextMaterials.PasteAsync(id, "paste", pasted, AppStrings.Get("new_course.paste"), ct));
            if (!string.IsNullOrWhiteSpace(webAddress))
            {
                try
                {
                    sources.Add(await _runtime.WebMaterials.ReadAsync(id, "web", webAddress, ct));
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && ex is HttpRequestException or InvalidDataException
                    or OperationCanceledException or IOException or ArgumentException)
                {
                    // 原地址或网络异常可能包含私有路径。只显示可操作的本地化提示。
                    throw new InvalidDataException(AppStrings.Get("new_course.web_error"), ex);
                }
            }
            sources.AddRange(await _runtime.Materials.ReadAsync(id, selected, sources.Count + 1,
                progress: (file, page, total) => ReportReadProgress(ct, file, page, total), cancellationToken: ct));
            return new(sources, ExamDate: exam);
        }, ct));
    }

    private async Task RecognizePageAsync(string sourceId, int pageNo, RecognitionMethod method, ReviewRegionKey? target = null)
    {
        if (_runtime is not { } runtime || ReviewCourseId is not { } id || IngestState is not { } review
            || review.SelectedSource is not { } source || source.SourceId != sourceId
            || review.SelectedPageNumber != pageNo || ActiveTabId != TabIngestReview) return;
        if (method == RecognitionMethod.Vision && !runtime.BuildVisualCapabilities().VisionAvailable) return;
        if (method == RecognitionMethod.Proofread && !runtime.HasTextModel) return;
        if (review.BeginRecognition(method, target) is not { } request) return;
        _workflowVersion.Value++;
        try
        {
            string text;
            IReadOnlyList<OcrLinePayload>? lines = null;
            if (request.Annotation is { } annotation)
            {
                text = method == RecognitionMethod.Vision
                    ? await runtime.Annotations.ReadImageAsync(id, sourceId, annotation, request.Token)
                    : await runtime.Annotations.SuggestAsync(annotation, request.Token);
            }
            else if (method == RecognitionMethod.Vision)
            {
                var png = await runtime.Ingest.ReadPagePngAsync(new(id, sourceId, request.Page.ImagePath!), request.Token);
                text = await runtime.Enhancers.TranscribePageAsync(png, request.Token) ?? throw new InvalidDataException();
            }
            else
            {
                lines = method == RecognitionMethod.Proofread
                    ? await runtime.OcrCorrection.SuggestAsync(source.Title, request.Page.Lines, request.Token)
                    : await runtime.Ingest.ReOcrRegionAsync(id, sourceId, pageNo, cancellationToken: request.Token);
                text = string.Join('\n', lines.Select(line => line.Text));
            }
            DispatchUi(() =>
            {
                if (review != IngestState || !review.IsRecognizing(request)) return;
                if (!review.OfferRecognition(request, text, lines))
                    _statusBanner.Value = AppStrings.Get("ingest.no_changes");
                _workflowVersion.Value++;
            });
        }
        catch (OperationCanceledException) when (request.Token.IsCancellationRequested) { }
        catch (Exception)
        {
            // 失败仍可使用原页。供应商响应可能包含材料内容，不将原始异常写入状态栏。
            DispatchUi(() =>
            {
                if (review != IngestState || !review.IsRecognizing(request)) return;
                review.DiscardRecognition();
                _statusBanner.Value = AppStrings.Get("ingest.recognition_failed");
                _workflowVersion.Value++;
            });
        }
    }

    private async Task GenerateCoverAsync(CourseCoverDraft draft)
    {
        if (_runtime is not { } runtime || ActiveTabId != TabOutline || OutlineEditor?.Cover != draft || _cooking is not null
            || !runtime.BuildVisualCapabilities().ImageGenerationAvailable || draft.Begin() is not { } request) return;
        _workflowVersion.Value++;
        CourseArtwork? image = null;
        try { image = await runtime.Enhancers.GenerateArtworkAsync(draft.Description, request.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            DispatchUi(() =>
            {
                draft.Complete(request, image);
                request.Dispose();
                if (OutlineEditor?.Cover == draft && ActiveTabId == TabOutline) _workflowVersion.Value++;
            });
        }
    }

    private void StopCook(bool pause)
    {
        if (_cooking is not { IsCancellationRequested: false }) return;
        _pauseRequested = pause;
        _panel?.MarkStopping();
        _cooking.Cancel();
        _workflowVersion.Value++;
    }

    /// <summary>交给宿主的批准快照包含原规划版本、标题和有序的主题，宿主复核后才会启动写作。</summary>
    public async Task RunCookAsync(bool approve)
    {
        if (_attachment is not null || MaterialsBusy || _runtime is not { } runtime || _panel is not { } panel || _draftCourseId is not { } id
            || _review is not { } review || _cooking is not null || panel.IsTerminal || !review.CanEnterPlanning()) return;
        if (approve && (OutlineEditor is null || OutlineEditor.Cover.Generating || OutlineEditor.Scale.Tier != OutlineEditor.SelectedScale || OutlineEditor.FirstIssue is not null)) return;
        if (!runtime.HasTextModel)
        {
            NavigateTo(TabSettings);
            SetStatusAndRefresh(AppStrings.Get("main.probe_tools_offline"));
            return;
        }
        var reviewing = _sourceReview;
        var editing = _outlineSession;
        var savedReview = editing is null ? SaveSourceReview(planning: true) : SaveOutline();
        var sources = review.Sources.ToArray();
        _outlineApproved = approve;
        var config = runtime.LlmConfig;
        var request = new CookPipelineRequest
        {
            RunId = panel.RunId, CourseId = id, Sources = sources, ScaleTier = OutlineEditor?.SelectedScale ?? _scaleTier.Value,
            ExamDate = _draftExamDate,
            CapabilitiesProvider = runtime.BuildCapabilitySnapshot, MaxOutputTokens = config.MaxOutputTokens,
            Approval = approve ? OutlineEditor!.Approve() : null,
            Cover = approve ? OutlineEditor!.Cover.Selected : null,
            ModelVersionDigest = runtime.UseFakeAi ? "fake-baseline-v1" :
                ReuseKeyCalculator.ComputeTextSha256($"{config.Protocol}|{config.Endpoint}|{config.Model}|{config.MaxOutputTokens}"),
            ReasoningEffort = config.ReasoningEffort, ConcurrencyProvider = () => Volatile.Read(ref _concurrency),
            PauseOnCancellation = () => _pauseRequested
        };
        var cancellation = _cooking = new CancellationTokenSource();
        _cookPresentationPending = false;
        _pauseRequested = false;
        if (approve) panel.RegisterOutlineTopics(OutlineEditor!.Draft);
        panel.Begin(Stages.Plan);
        panel.PauseRequested = () => StopCook(true);
        NavigateTo(TabCookPanel);
        var subscriptions = new List<IDisposable>();
        BudgetLedger? budget = null;
        void ShowUsage()
        {
            if (budget is null) return;
            panel.ShowUsage(budget.ReadTotals());
        }
        void Subscribe<T>(string channel, Func<T, bool> apply) =>
            subscriptions.Add(runtime.EventBus.Subscribe<T>(channel, evt => DispatchUi(() =>
            {
                if (ReferenceEquals(cancellation, _cooking) && ReferenceEquals(panel, _panel) && apply(evt))
                {
                    ShowUsage();
                    // 面板按 UI 时钟批量呈现。用户已经开始学习时，后台课程进度不能触发课文重建。
                    _cookPresentationPending = true;
                }
            })));
        try
        {
            Subscribe<CookProgressEventPayload>(LearnFastDomainConstants.EventChannels.CookProgress,
                evt => evt.RunId == panel.RunId && panel.ApplyProgressEvent(evt));
            foreach (var channel in LearnFastDomainConstants.EventChannels.CookStageChannels)
                Subscribe<CookStageEventPayload>(channel, evt => evt.RunId == panel.RunId && panel.ApplyStageEvent(evt));
            var keys = new List<string> { "plan" };
            foreach (var topic in OutlineEditor?.Draft.Topics ?? [])
                foreach (var lane in new[] { "lesson", "exercises", "cards" }) keys.Add(CookUnitId.ForTopic(topic.Id, lane));
            foreach (var key in keys)
                subscriptions.Add(runtime.EventBus.Subscribe<CookAgentEventPayload>(LearnFastDomainConstants.EventChannels.CookAgent(key),
                    evt =>
                    {
                        // 监视器只展示最近的工具。未校验的文本和工具结果留给事件日志，不逐字派发到 UI。
                        if (evt.RunId != panel.RunId || evt.Kind != "tool_call") return;
                        DispatchUi(() =>
                        {
                            if (cancellation == _cooking && panel == _panel && panel.ApplyAgentEvent(evt))
                                _cookPresentationPending = true;
                        });
                    }));

            // 资料已在 UI 线程取快照。序列化、重新验原件和规划均可同步命中缓存，不能阻塞面板首帧。
            // 即使一进入面板就点击取消，仍要让编排器读到令牌，保存恢复检查点和明确终态。
            var result = await Task.Run(async () =>
            {
                await savedReview.ConfigureAwait(false);
                // 有检查或大纲会话时，保存队列或编排器在写锁内核对原件。旧的无大纲检查点仍需提交资料。
                if (reviewing is null && editing is null)
                    foreach (var source in sources) await runtime.CourseRepository.SaveSourceAsync(id, source, CancellationToken.None);
                var date = CourseWorkspace.LocalDate(DateTimeOffset.UtcNow);
                budget = await BudgetLedger.OpenAsync(runtime.CourseRepository, config, id, request.RunId, date);
                var runner = runtime.CreateCookOrchestrator(sources, config);
                return await runner.RunAsync(request with
                {
                    Budget = budget, ExpectedSourceReview = reviewing?.SavedBookmark, ExpectedRunHash = editing?.SavedHash
                }, cancellation.Token);
            }).ConfigureAwait(false);
            DispatchUi(() =>
            {
                _sourceReview = null;
                _outlineSession = null;
                ShowUsage();
                if (result.Outline is { } outline)
                {
                    OutlineEditor = new(outline, result.OutlineRevision, CourseScaleProfile.Resolve(result.Checkpoint?.Record.ScaleTier ?? request.ScaleTier), sources, runtime.Validator,
                        result.EndReason == EndReasons.Completed ? null : request.Cover);
                    TrackOutline(result.Checkpoint);
                    panel.RegisterOutlineTopics(outline);
                }
                else OutlineEditor = null;
                panel.Finish(result.EndReason, result.PauseReason);
                if (result.EndReason == EndReasons.AwaitingOutlineApproval)
                {
                    _outlineApproved = false;
                    if (_activeTab.Value == TabCookPanel) NavigateTo(TabOutline);
                }
                else if (result.EndReason == EndReasons.Completed)
                {
                    _files.Clear();
                    _seed = string.Empty;
                    _pasted = _webAddress = string.Empty;
                    _usePaste = _useWeb = false;
                    _examDateInput = string.Empty;
                    _targetDifficulty = null;
                }
                RunUiAction(LoadLibraryAsync);
            });
        }
        catch (SourceOriginalChangedException changed)
        {
            DispatchUi(() =>
            {
                review.MarkOriginalUnavailable(changed.SourceId);
                OutlineEditor = null;
                _outlineSession = null;
                _outlineApproved = false;
                panel.Finish(EndReasons.Paused);
                NavigateTo(TabIngestReview);
            });
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            DispatchUi(() => panel.Finish(_pauseRequested ? EndReasons.Paused : EndReasons.Cancelled));
        }
        catch (Exception) when (reviewing is not null)
        {
            // 规划可能在接管 run.json 之后、发出首条事件之前失败。只有仍处于检查阶段时才能重试原保存队列。
            var current = await runtime.CourseRepository.LoadPendingRunAsync(id, panel.RunId).ConfigureAwait(false);
            DispatchUi(() =>
            {
                if (current is { SourceReview: null })
                {
                    _sourceReview = null;
                    RunUiAction(LoadLibraryAsync);
                }
                else if (ActiveTabId == TabCookPanel) NavigateTo(TabIngestReview);
            });
            throw;
        }
        finally
        {
            foreach (var subscription in subscriptions) subscription.Dispose();
            DispatchUi(() =>
            {
                if (panel.IsRunning) panel.Finish(EndReasons.Failed);
                panel.PauseRequested = null;
                _cookPresentationPending = false;
                _cooking = null;
                cancellation.Dispose();
                if (ActiveTabId is TabCookPanel or TabOutline or TabNewCourse or TabIngestReview) _workflowVersion.Value++;
            });
        }
    }
}
