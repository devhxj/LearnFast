using AwA.Arc;
using AwA.Arc.Motion;
using AwAUI;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Phase3;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// M1.5 桌面主壳：顶部五入口导航（今日/课程/复习/模拟考/导师）、暖纸/松墨双主题、
/// 首次启动五步向导（含示例课复制与麦克风检测）与完整设置视图。
/// </summary>
public sealed partial class MainPage : Component
{
    public const string TabToday = "today";
    public const string TabCourses = "courses";
    public const string TabCourseOverview = "course_overview";
    public const string TabReview = "review";
    public const string TabExam = "exam";
    public const string TabTutor = "tutor";
    public const string TabSettings = "settings";
    public const string TabOnboarding = "onboarding";
    public const string TabNewCourse = "new_course";
    public const string TabIngestReview = "ingest_review";
    public const string TabOutline = "outline";
    public const string TabCookPanel = "cook_panel";
    public const string TabStudy = "study";
    public const string TabSearch = "search";
    public const string TabCourseEdit = "course_edit";
    public const string TabMistakes = "mistakes";
    public const string TabStats = "stats";
    public const string TabShare = "share";
    public const string TabPhase3 = "phase3";

    private readonly State<string> _activeTab = new(TabToday);
    private readonly ScrollFrameSync _scrollFrames = new();
    private readonly WorkspaceScroll _workspaceScroll = new();
    private readonly State<string> _themeMode = new("warm_paper");
    private readonly State<int> _onboardingStep = new(1);
    private readonly State<string> _statusBanner = new(string.Empty);
    private readonly State<bool> _sampleCourseReady = new(false);
    private readonly State<double> _readingHeight = new(UiThemePayload.DefaultLineHeight);
    private readonly State<string> _motionLevel = new("system");
    private readonly State<string> _language = new("system");
    private readonly State<int> _micVersion = new(0);
    private readonly State<string> _scaleTier = new(CourseScaleProfile.Compact.Tier);
    private readonly State<bool> _topicSeedMode = new(false);
    private readonly State<int> _workflowVersion = new(0);
    private readonly State<ViewportMetrics> _viewport = new(ViewportMetrics.DesktopDefault);
    private readonly NavigationHistoryStack _navHistory = new(TabToday);

    private DesktopAppRuntime? _runtime;
    public OutlineEditorState? OutlineEditor { get; private set; }
    private FsrsFitResultPayload? _liveFsrsFit;
    private bool _studyTutorSidebarOpen;
    private bool _initialized;

    public bool SoftwareMode { get; init; }
    /// <summary>宿主可单独关闭高成本的背景取样，保留硬件合成、装饰动效和课件播放。</summary>
    public bool AllowBackdropBlur { get; init; } = true;
    /// <summary>仅影响跟随系统时的循环装饰。交互动效和课件仍按系统及用户的动效偏好播放。</summary>
    public bool PreferStaticDecorations { get; init; }
    public bool SystemPrefersReducedMotion { get; init; }
    private AwAUI.Platform.IReducedMotionPreference? _systemMotion;
    private ArcMotionLevel CurrentMotion => ArcMotionPolicy.Resolve(
        _motionLevel.Value, SystemPrefersReducedMotion || _systemMotion?.PrefersReducedMotion == true);
    private ArcMotionLevel DecorationMotion => ArcMotionPolicy.Decorations(_motionLevel.Value, CurrentMotion,
        SoftwareMode, PreferStaticDecorations);
    public DesktopAppRuntime? Runtime { get; init; }
    public ViewportMetrics Viewport { get; init; } = ViewportMetrics.DesktopDefault;
    public string InitialTab { get; init; } = TabToday;
    public string InitialThemeMode { get; init; } = "warm_paper";
    public string? InitialLanguage { get; init; }
    public IngestReviewState? IngestState { get => _attachment?.Review ?? _review ?? field; init; }
    public CookOutlinePayload? InitialOutline { get; init; }
    public CookPanelState? CookState { get => _panel ?? field; init; }
    public StudyPageState? StudyState { get => _course?.Study ?? field; init; }
    public ReviewSessionState? ReviewState { get => _course?.Review ?? field; init; }
    public ExamSessionState? ExamState { get => _course?.Exam ?? field; init; }
    public TutorPageState? TutorState { get => _course?.Tutor ?? field; init; }
    public IReadOnlyList<CourseEditPlanPayload>? EditPlans { get => _plans ?? field; init; }
    public IReadOnlyList<CourseCommitSummaryPayload>? CommitHistory { get => _history ?? field; init; }
    public CourseCommitDiffPayload? SelectedCommitDiff { get; init; }
    public IReadOnlyList<MistakeBookViewItemPayload>? MistakeItems { get => _course?.Mistakes(DateTimeOffset.UtcNow) ?? field; init; }
    public LearningStatsPayload? StatsSnapshot { get => _stats ?? field; init; }
    public EnhancersConfigPayload? EnhancersConfig { get; init; }
    public IReadOnlyList<CalendarEventPayload>? CalendarEvents { get => _calendar ?? field; init; }
    public FsrsFitResultPayload? FsrsFitResult { get; init; }
    public DailyPlanPayload? TodayPlan { get => _plan ?? field; init; }
    public IReadOnlyList<RetrievalHit>? SearchHits { get => _matches?.Sources ?? field; init; }
    public Action<string>? OnOpenReadyTopic { get; init; }
    public Action<string>? OnWindowTitleChanged { get; init; }
    /// <summary>宿主按需记录课程库加载后的首个实际呈现帧及切页帧。回调仅含页面标识与课程数。</summary>
    public Action<string, int>? OnPagePresented { get; init; }
    private bool _libraryLoaded;
    private (string Tab, int Courses)? _builtPage;
    private string? _presentedTab;

    public string ActiveTabId => _activeTab.Value;
    public bool CanGoBack => _navHistory.CanGoBack || _activeTab.Value != TabToday;
    public AdaptiveLayoutProfile CurrentLayout => AdaptiveLayoutProfile.Resolve(_viewport.Value);

    private void LeavePage()
    {
        _restoreVersion++;
        _examRequest++;
        _workspaceScroll.ChangePage();
        StopReading();
        LeaveInput();
        CancelMaterialRead();
        _searching?.Cancel();
        if (_activeTab.Value is TabSettings or TabOnboarding)
        {
            LeaveModels();
            LeaveSpeech();
        }
        if (_activeTab.Value == TabSettings)
        {
            _retrievalRequest?.Cancel();
            _embeddingDraft = null;
            _rerankDraft = null;
            _retrievalFeedback = null;
        }
        if (_activeTab.Value == TabCourses) _confirmDiscard = null;
        if (_activeTab.Value == TabExam && ExamState is { } session) session.ConfirmingAbandonment = false;
        _revealAnswer = null;
        if (_activeTab.Value == TabIngestReview)
        {
            IngestState?.DiscardRecognition();
            _ = SaveCourseDraft();
        }
        if (_activeTab.Value == TabOutline)
        {
            OutlineEditor?.Cover.Cancel();
            _ = SaveCourseDraft();
        }
        if (_activeTab.Value == TabStudy && _studySeconds > 0) SaveStudy();
        if (_activeTab.Value is TabStudy or TabTutor) CloseTutorInput();
    }

    /// <summary>切换到目标页面并记录到跨平台导航返回栈。</summary>
    public void NavigateTo(string tabId)
    {
        EnsureInitializedFromProps();
        if (_dataTask is not null) return;
        if (string.IsNullOrWhiteSpace(tabId))
        {
            return;
        }

        if (_activeTab.Value != tabId) LeavePage();
        if (tabId == TabSearch)
        {
            _searchFocus++;
            _workflowVersion.Value++;
        }
        if (tabId != TabCourseEdit) _confirmPlan = null;
        else LoadEditHistory();
        if (tabId is TabStats or TabToday or TabCourseOverview && _course is not null) RefreshPlan();
        _navHistory.Push(tabId);
        _activeTab.Value = tabId;
    }

    /// <summary>
    /// 处理 Android 系统返回键 / 边缘侧滑返回及移动顶栏返回按钮：
    /// 优先关闭当前页抽屉/侧栏与旁问，再按历史栈退回上一页；已在根页且无可关闭层时返回 <see langword="false"/>。
    /// </summary>
    public bool HandleBackNavigation()
    {
        EnsureInitializedFromProps();
        if (_dataTask is not null)
        {
            CloseDataTask();
            return true;
        }

        if (_activeTab.Value == TabStudy && StudyState is { ActiveCitationId: not null })
        {
            StudyState.ActiveCitationId = null;
            _workflowVersion.Value++;
            return true;
        }

        if (_activeTab.Value == TabStudy && _studyTutorSidebarOpen)
        {
            LeaveInput();
            CloseTutorInput();
            _studyTutorSidebarOpen = false;
            _workflowVersion.Value++;
            return true;
        }

        if (_activeTab.Value == TabTutor && TutorState is { PanelMode: TutorPanelMode.SideQuestion })
        {
            TutorState.CloseAndDiscardSideQuestion();
            _workflowVersion.Value++;
            return true;
        }

        if (_navHistory.TryPop(out var previous))
        {
            LeavePage();
            _activeTab.Value = previous;
            if (previous == TabCourseEdit) LoadEditHistory();
            if (previous is TabStats or TabToday or TabCourseOverview && _course is not null) RefreshPlan();
            return true;
        }

        if (_activeTab.Value != TabToday)
        {
            LeavePage();
            _navHistory.ResetTo(TabToday);
            _activeTab.Value = TabToday;
            if (_course is not null) RefreshPlan();
            return true;
        }

        return false;
    }

    /// <summary>在窗口缩放、Android 旋屏/分屏或软键盘弹出收起时更新视口度量，触发表单与导航壳层自适应重排。</summary>
    public void UpdateViewport(ViewportMetrics viewport)
    {
        ArgumentNullException.ThrowIfNull(viewport);
        _viewport.Value = viewport;
    }

    /// <summary>
    /// 统一处理桌面端全局快捷键（<c>Ctrl/⌘+1..5</c>、<c>Ctrl/⌘+K</c>、<c>Ctrl/⌘+N</c>、<c>Ctrl/⌘+,</c>
    /// 及复习页单键 <c>Space</c> / <c>1..4</c> / <c>Z</c>）。
    /// </summary>
    /// <remarks>
    /// 当输入框处于输入法组字（<c>IsComposing</c>）或当前焦点在文本框内时，单键复习快捷键不会抢占按键。
    /// </remarks>
    public bool HandleShortcut(string key, bool primaryModifier, bool isComposing = false, bool focusInTextInput = false, bool alt = false)
    {
        if (_dataTask is not null || isComposing || string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (alt)
        {
            return !primaryModifier && _activeTab.Value == TabExam && key is "ArrowLeft" or "ArrowRight"
                && HandleExamKey(key);
        }
        if (!primaryModifier && _runtime?.AsrConfig is { ProviderType: not "disabled" } input &&
            key.Equals(input.Hotkey, StringComparison.OrdinalIgnoreCase) && CaptureDictationTarget() is not null)
        {
            if (!_keyHeld) { _keyHeld = true; RunUiAction(DictateAsync); }
            return true;
        }
        if (primaryModifier)
        {
            string? next = null;
            if (key.Length == 1)
            {
                next = char.ToLowerInvariant(key[0]) switch
                {
                    '1' => TabToday,
                    '2' => TabCourses,
                    '3' => TabReview,
                    '4' => TabExam,
                    '5' => TabTutor,
                    'k' => TabSearch,
                    'n' => TabNewCourse,
                    ',' => TabSettings,
                    _ => null
                };
            }

            if (next is not null)
            {
                NavigateTo(next);
                return true;
            }

            return false;
        }

        if (focusInTextInput) return false;
        if (_activeTab.Value == TabStudy) return HandleStudyKey(key);
        if (_activeTab.Value == TabExam) return HandleExamKey(key);
        if (_activeTab.Value != TabReview || ReviewState is null)
        {
            return false;
        }

        if (key == " " || string.Equals(key, "space", StringComparison.OrdinalIgnoreCase))
        {
            ReviewState.Flip();
            _workflowVersion.Value++;
            return true;
        }

        if (key.Length == 1)
        {
            var ch = char.ToLowerInvariant(key[0]);
            if (ch is >= '1' and <= '4' && ReviewState.ShowingBack)
            {
                ReviewCard(ch - '0');
                return true;
            }

            if (ch == 'z')
            {
                ReviewCard(null);
                return true;
            }
        }

        return false;
    }

    private void EnsureInitializedFromProps()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _runtime = Runtime;
        if (InitialOutline is not null)
            OutlineEditor = new(InitialOutline, null, CourseScaleProfile.Resolve(_scaleTier.Value), IngestState?.Sources ?? [], _runtime?.Validator);
        _viewport.Value = Viewport;
        _navHistory.ResetTo(InitialTab);
        _activeTab.Value = InitialTab;
        if (_runtime is not null)
        {
            _runtime.Lifecycle.ActiveExam = ExamState;
            _runtime.Lifecycle.ActiveCookPanel = CookState;
        }
        _themeMode.Value = Runtime?.Theme.Mode is { Length: > 0 } m && InitialThemeMode == "warm_paper" ? m : InitialThemeMode;
        _onboardingStep.Value = Runtime?.Onboarding.CurrentStep ?? 1;
        _sampleCourseReady.Value = Runtime?.Onboarding.SampleCourseCopied ?? false;
        _readingHeight.Value = UiDesignTokens.ResolveReadingHeight(Runtime?.Theme.LineHeight ?? UiThemePayload.DefaultLineHeight);
        _motionLevel.Value = Runtime?.Theme.MotionLevel ?? "system";
        _language.Value = InitialLanguage ?? Runtime?.Theme.Language ?? LearnFast.Contracts.LearnFastDomainConstants.UiLocales.System;
    }

    private void OnShortcut(KeyEvent ev)
    {
        // 聚焦的按钮自行处理 Enter 和空格，不能让同一次按键再翻动复习卡。
        if (ev.DefaultPrevented || ev.Target is ButtonElement && ev.PhysicalKey is
            AwAUI.Platform.PhysicalKey.Enter or AwAUI.Platform.PhysicalKey.NumpadEnter or AwAUI.Platform.PhysicalKey.Space) return;
        if (ev.IsRepeat || ev.IsComposing || ev.Target is InputElement { IsComposing: true }) return;
        var key = ev.PhysicalKey == AwAUI.Platform.PhysicalKey.NumpadEnter ? "Enter" : ev.Key;
        if (!ev.HasPrimaryModifier && (ev.Modifiers & (AwAUI.Platform.KeyModifiers.Shift | AwAUI.Platform.KeyModifiers.AltGraph)) != 0)
            return;
        if (key == "Enter" && ev.Modifiers == AwAUI.Platform.KeyModifiers.None &&
            ev.Target is InputElement { IsMultiline: false } input && HandleAnswerEnter(input))
        {
            ev.PreventDefault();
            return;
        }
        if (HandleShortcut(key, ev.HasPrimaryModifier, ev.IsComposing, ev.Target is InputElement,
                ev.Modifiers.HasFlag(AwAUI.Platform.KeyModifiers.Alt)))
            ev.PreventDefault();
    }

    protected override void OnMount()
    {
        base.OnMount();
        LearnFastStyleSheet.EnsureRegistered();
        EnsureInitializedFromProps();
        if (Root is { } root && !Viewport.IsTouchPrimary)
            root.LayoutCompleted += OnDesktopLayout;
        if (Root?.Host is { } host)
        {
            host.FrameCompleted += OnCompletedFrame;
            _systemMotion = host.Window.GetFeature<AwAUI.Platform.IReducedMotionPreference>();
            if (_systemMotion is not null)
            {
                _systemMotion.PrefersReducedMotionChanged += OnSystemMotionChanged;
                if (_systemMotion.PrefersReducedMotion) OnSystemMotionChanged(true);
            }
        }
        if (_runtime is not null)
        {
            if (string.IsNullOrWhiteSpace(InitialLanguage)) SyncHostWindowTitle();
            _dispatcher = Root?.Host?.Dispatcher;
            if (_dispatcher is not null) StartClock();
            RunUiAction(LoadLibraryAsync);
        }
    }

    private void OnSystemMotionChanged(bool reduced)
    {
        // AwAUI 为 CSS 处理系统偏好。课件播放与 Arc 装饰由应用驱动，需同步重建。
        if (_motionLevel.Value == "system") Invalidate();
    }

    private void OnCompletedFrame(UIHost host)
    {
        _scrollFrames.Update(host);
        // 首次 Mount 只完成布局。仅统计课程库读完、页面已重建且渲染目标确实接收了输出的帧。
        if (!host.LastFrame.Rendered || _builtPage is not { } page || _presentedTab == page.Tab) return;
        _presentedTab = page.Tab;
        OnPagePresented?.Invoke(page.Tab, page.Courses);
    }

    private void OnDesktopLayout(UIRoot root)
    {
        // AwAUI 使用逻辑视口，窗口缩放与高 DPI 下都只在尺寸变动时重算布局。
        var size = root.ViewportSize;
        var current = _viewport.Value;
        if (size.Width > 0 && size.Height > 0 && (size.Width != current.WidthDp || size.Height != current.HeightDp))
            UpdateViewport(current with { WidthDp = size.Width, HeightDp = size.Height });
        // 无输入框焦点时，键盘事件仍需有目标才能沿着页面冒泡。
        RevealAnswer(root);
        if (root.FocusManager.FocusedElement is null)
            root.RootElement.FirstChild?.Focus();
    }

    // 将动效级别的闭包留在这里。直接在 Build 中捕获局部变量会让同一作用域内的页面回调
    // 也绑定到新闭包，AwAUI 比较 init 属性时就会替换搜索框，打断正在进行的输入。
    private void UseScrollMotion(ArcMotionLevel motionLevel)
    {
        UseEffect(() =>
        {
            // AwAUI 的平滑滚动独立于 CSS 动效。只在减少动效期间临时关闭，保留宿主原有的选择。
            if (motionLevel == ArcMotionLevel.Full || Root?.Host?.Pipeline is not { SmoothScrolling: true } pipeline)
                return null;
            _workspaceScroll.Stop();
            pipeline.SmoothScrolling = false;
            return () => pipeline.SmoothScrolling = true;
        }, [motionLevel]);
    }

    protected override Node Build()
    {
        _ = _workflowVersion.Value;
        LearnFastStyleSheet.EnsureRegistered();
        EnsureInitializedFromProps();
        using var cultureScope = !string.IsNullOrWhiteSpace(InitialLanguage) ? AppStrings.PushScopedCulture(_language.Value) : null;
        var palette = ThemePalette.Resolve(_themeMode.Value, disableBlur: SoftwareMode || !AllowBackdropBlur);
        var layout = AdaptiveLayoutProfile.Resolve(_viewport.Value);
        var motionLevel = CurrentMotion;
        UseScrollMotion(motionLevel);
        if (_dataTask is { } dataTask) return BuildDataDialog(palette, layout, dataTask);
        var decoration = DecorationMotion;
        var rootClass = ArcMotionPolicy.RootClassFor(motionLevel, palette.IsDark);
        var tab = _activeTab.Value;
        if (_libraryLoaded && OnPagePresented is not null) _builtPage = (tab, _library.Count);
        var spring = SpringSpec.FromVisual(0.28, 0.15);

        var body = _materialRead is not null || ((_savingAttachment || _discardingReview) && tab == TabIngestReview)
            ? BuildReadProgress(palette, layout) : tab switch
        {
            TabSettings => BuildSettingsView(palette, layout),
            TabOnboarding => BuildOnboardingView(palette, layout),
            TabNewCourse or TabOutline => BuildNewCourseOrOutline(palette, layout, includeOutline: tab == TabOutline),
            TabIngestReview => BuildIngestReview(palette, layout),
            TabCookPanel => BuildCookPanel(palette, layout),
            TabCourseOverview when _course is { } selected => new CourseOverviewView
            {
                Course = selected, Palette = palette, Layout = layout, Reader = _runtime?.Ingest,
                Stats = StatsSnapshot?.TopicStats ?? [], Revision = _workflowVersion.Value,
                Countdown = TodayPlan?.Exams.FirstOrDefault(e => e.CourseId == selected.Manifest.Id),
                OnNavigate = NavigateTo, OnSelect = SelectCourseLesson
            },
            TabStudy => BuildStudy(palette, layout, motionLevel),
            TabSearch => new GlobalSearchView { Hits = SearchHits ?? [], Palette = palette, Layout = layout,
                SourceReader = _runtime?.Ingest, Content = _matches?.Content ?? [], Skipped = _matches?.SkippedFiles ?? 0,
                Searching = _searching is not null, HasSearched = _matches is not null, FocusRequest = _searchFocus,
                OnOpen = item => RunUiAction(() => OpenCourseAsync(item.CourseId, TabStudy, item.TopicId, item.LessonId, item.StepIndex)),
                QueryText = _query.Value, OnQueryChanged = ChangeSearchQuery, OnSearchSubmit = text => RunUiAction(() => SearchAsync(text)) },
            TabCourseEdit => new CourseHistoryAndEditView
            {
                Palette = palette,
                Layout = layout,
                Plans = EditPlans ?? [],
                Commits = CommitHistory ?? [],
                SelectedDiff = _diff ?? SelectedCommitDiff,
                LastUndoConflicts = _conflicts,
                Instruction = _editInstruction.Value,
                OnInstructionChanged = ChangeInstruction,
                Topics = _course?.Topics ?? [],
                Manifest = _course?.Manifest ?? StudyState?.Manifest,
                DefaultTopicId = StudyState?.Topic.TopicId ?? _course?.Tutor.ActiveTopicId,
                DefaultLessonId = StudyState?.Lesson.Id,
                LocalRules = _runtime?.UseLocalEditRules == true,
                Busy = _planningCourse is not null && _planningCourse == _course,
                ConfirmingPlanId = _confirmPlan?.PlanId,
                OnOperationChanged = LeaveInput,
                OnCreatePlan = CreatePlan,
                CanRecheck = _runtime?.HasTextModel == true,
                AwaitingGeneration = _course is { } editing && (_pending.Any(item => item.Record.CourseId == editing.Manifest.Id && item.Record.ApprovedOutline is not null)
                    || _draftCourseId == editing.Manifest.Id && _cooking is not null),
                OnResolveExercise = ResolveExercise,
                OnApplyPlan = ApplyPlan,
                OnUndoPlan = id => ChangePlan(id, true),
                OnAbandonPlan = id => ChangePlan(id, false),
                OnSelectCommit = SelectCommit
            },
            TabMistakes => new MistakeBookView
            {
                Mistakes = MistakeItems ?? [], Palette = palette, Layout = layout,
                Topics = _course?.Manifest.Topics ?? [], TopicFilter = _mistakeTopic,
                OnChangeTopicFilter = id => { _mistakeTopic = id; _workflowVersion.Value++; },
                OnRetryExercise = id => Practice(_course?.RetryQuestions(DateTimeOffset.UtcNow, exerciseId: id), StudyActivity.Mistakes),
                OnRetryDue = () => Practice(_course?.RetryQuestions(DateTimeOffset.UtcNow, _mistakeTopic), StudyActivity.Mistakes)
            },
            TabStats => new LearningStatsView
            {
                Stats = StatsSnapshot ?? new LearningStatsPayload(0, 0, 0, 0, 0, [], []),
                Palette = palette,
                Layout = layout
            },
            TabShare => new EnhancersAndShareView
            {
                Config = EnhancersConfig ?? _runtime?.EnhancersConfig ?? new EnhancersConfigPayload(),
                Palette = palette,
                Layout = layout,
                StatusMessage = _statusBanner.Value,
                OnSaveProvider = SaveProvider,
                OnGenerate = _runtime?.BuildVisualCapabilities().ImageGenerationAvailable == true
                    ? prompt => RunUiAction(() => GenerateIllustrationAsync(prompt)) : null,
                OnToggleEnhancer = ToggleEnhancer,
                OnToggleConsent = ToggleEnhancerConsent,
                OnPreviewTts = () => RunUiAction(PreviewTtsAsync),
                OnTranscribeAudio = () => RunUiAction(TranscribeAudioAsync),
                OnExportLfpack = include => RunUiAction(() => ExportLfpackAsync(include)),
                OnImportLfpack = () => RunUiAction(ImportLfpackAsync)
            },
            TabPhase3 => new Phase3WorkspaceView
            {
                Palette = palette,
                Layout = layout,
                CalendarEvents = CalendarEvents ?? [],
                FitResult = _liveFsrsFit ?? FsrsFitResult,
                PersonalDecay = ReviewState?.PersonalDecay,
                StatusMessage = _statusBanner.Value,
                OnBrowseLms = LearnFast.Infrastructure.Lms.DesktopSchoolBrowser.Available
                    ? (platform, url) => RunUiAction(() => SyncLmsAsync(platform, url, interactive: true)) : null,
                OnSyncLms = (platform, url) => RunUiAction(() => SyncLmsAsync(platform, url)),
                OnExportIcs = () => RunUiAction(ExportIcsAsync),
                OnExportMarkdown = () => RunUiAction(ExportMarkdownAsync),
                OnExportExam = _course?.PrintableExam is not null ? () => RunUiAction(() => ExportExamHtmlAsync(false)) : null,
                OnExportExamWithAnswers = ExamState is { Instance.QuestionSnapshot: not null } printable &&
                    LearnFast.Core.Export.CourseExporter.CanExportAnswers(printable.Instance)
                    ? () => RunUiAction(() => ExportExamHtmlAsync(true)) : null,
                OnExportCsv = () => RunUiAction(() => ExportCardsAsync(anki: false)),
                OnExportAnki = () => RunUiAction(() => ExportCardsAsync(anki: true)),
                OnImportCsv = () => RunUiAction(ImportCsvAsync),
                OnFitFsrs = () => RunUiAction(FitFsrsWeightsAsync),
                OnResetFsrs = ResetFsrsWeights
            },
            TabCourses or TabCourseOverview => BuildCoursesView(palette, layout, decoration),
            TabReview => BuildReview(palette, layout, motionLevel, decoration),
            TabExam => BuildExam(palette, layout),
            TabTutor => BuildTutor(palette, layout),
            _ => BuildTodayView(palette, layout, spring, decoration)
        };

        // 同一页按属性更新，切页才重建内容。可变会话按 Revision 通知视图刷新，
        // 替换会话对象时则由 init 属性使旧页卸载，避免跨课程继承选区和输入状态。
        body.Key ??= tab;
        var stagedBody = new ArcSpringStage
        {
            TransitionKey = tab,
            IsPage = true,
            MotionLevel = motionLevel,
            SpringPreset = ArcSpring.Morph,
            SlideDistancePx = 10f,
            Child = body
        };

        var safe = layout.SafeArea;
        // 水彩纸面本身不透明并覆盖整个视口。再填一层纯色会让全屏重绘多写一次每个像素。
        var rootBaseStyle = $"position: relative; height: 100%; width: 100%; color: {palette.Ink}; scrollbar-color: {palette.MutedInk} {palette.Paper}; overflow: hidden; box-sizing: border-box;";
        var backdrop = new WatercolorAtmosphereBackdrop
        {
            Palette = palette, MotionLevel = decoration, SoftwareMode = SoftwareMode
        };
        var workspaceStyle = layout.NavigationChrome switch
        {
            NavigationChromeKind.BottomBar => $"width: 100%; padding: {layout.ContentPaddingVerticalPx}px {(int)(layout.ContentPaddingHorizontalPx + safe.Right)}px {layout.ContentPaddingVerticalPx}px {(int)(layout.ContentPaddingHorizontalPx + safe.Left)}px;",
            NavigationChromeKind.NavigationRail => $"padding: {(int)(layout.ContentPaddingVerticalPx + safe.Top)}px {(int)(layout.ContentPaddingHorizontalPx + safe.Right)}px {(int)(layout.ContentPaddingVerticalPx + safe.EffectiveBottom)}px {layout.ContentPaddingHorizontalPx}px;",
            _ => "width: 100%; padding: 24px 32px;"
        };
        var workspace = new Div
        {
            ScrollController = _workspaceScroll.Controller,
            Style = $"flex: 1; min-height: 0; overflow-y: auto; box-sizing: border-box; {workspaceStyle}",
            OnWheel = motionLevel == ArcMotionLevel.Full ? _workspaceScroll.OnWheel : null,
            Children =
            {
                new Div
                {
                    Style = UiDesignTokens.WorkspaceContainerStyle(layout),
                    Children = { stagedBody, BuildDictation(palette, layout), BuildStatusFooter(palette) }
                }
            }
        };

        if (layout.NavigationChrome == NavigationChromeKind.BottomBar)
        {
            // 手机紧凑形态：全屏淡淡水彩背景 + 浮层毛玻璃顶栏/底栏 + 居中工作区。
            return new Div
            {
                Class = rootClass, TabIndex = -1,
                Style = rootBaseStyle,
                OnKeyUpCapture = ev => ReleaseKey(ev.Key),
                OnKeyDown = OnShortcut,
                Children =
                {
                    backdrop,
                    new Div
                    {
                        Style = "position: relative; z-index: 1; display: flex; flex-direction: column; height: 100%; width: 100%; overflow: hidden;",
                        Children =
                        {
                            BuildPhoneTopHeader(palette, layout, tab, decoration),
                            workspace,
                            BuildPhoneBottomBar(palette, layout, tab)
                        }
                    }
                }
            };
        }

        if (layout.NavigationChrome == NavigationChromeKind.NavigationRail)
        {
            // 平板竖屏/横屏形态：全屏淡淡水彩背景 + 左侧毛玻璃导航轨 + 右侧居中工作区。
            return new Div
            {
                Class = rootClass, TabIndex = -1,
                Style = rootBaseStyle,
                OnKeyUpCapture = ev => ReleaseKey(ev.Key),
                OnKeyDown = OnShortcut,
                Children =
                {
                    backdrop,
                    new Div
                    {
                        Style = "position: relative; z-index: 1; display: flex; flex-direction: row; height: 100%; width: 100%; overflow: hidden;",
                        Children =
                        {
                            BuildTabletNavigationRail(palette, layout, tab, decoration),
                            workspace
                        }
                    }
                }
            };
        }

        return new Div
        {
            Class = rootClass, TabIndex = -1,
            Style = rootBaseStyle,
            OnKeyUpCapture = ev => ReleaseKey(ev.Key),
            OnKeyDown = OnShortcut,
            Children =
            {
                backdrop,
                new Div
                {
                    Style = "position: relative; z-index: 1; display: flex; flex-direction: column; height: 100%; width: 100%; overflow: hidden;",
                    Children =
                    {
                        BuildTopBar(palette, layout, tab, decoration),
                        workspace
                    }
                }
            }
        };
    }

    private Node BuildPhoneTopHeader(ThemePalette p, AdaptiveLayoutProfile layout, string activeTab, ArcMotionLevel motionLevel)
    {
        var safe = layout.SafeArea;
        var bar = new Div
        {
            Style = $"flex-shrink: 0; min-height: {(int)(UiDesignTokens.PhoneHeaderHeightPx + safe.Top)}px; display: flex; flex-direction: row; align-items: center; justify-content: space-between; padding: {(int)(8 + safe.Top)}px {(int)(12 + safe.Right)}px 8px {(int)(12 + safe.Left)}px; background-color: {p.ChromeGlass}; {p.BackdropBlur(14)} border-bottom: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowChrome}; gap: 8px; box-sizing: border-box;"
        };
        var titleLeft = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 8px; min-width: 0;" };
        if (_navHistory.CanGoBack)
        {
            titleLeft.Children.Add(UiPrimitives.Button(p, layout, "← " + AppStrings.Get("nav.back"), UiButtonVariant.Secondary, () => HandleBackNavigation(), compact: true));
        }
        else
        {
            titleLeft.Children.Add(new ArcLivingFloat
            {
                MotionLevel = motionLevel,
                Mode = LivingFloatMode.GentleBob,
                AmplitudePx = 1.8f,
                PeriodSeconds = 4.8,
                Child = WatercolorIllustrations.OwlMascot(p, sizePx: 30)
            });
        }

        titleLeft.Children.Add(new Text(AppStrings.Get("app.title")) { Style = $"font-size: 16px; font-weight: 700; color: {p.Ink}; white-space: nowrap;" });
        bar.Children.Add(titleLeft);

        var actions = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 6px; flex-shrink: 0;" };
        actions.Children.Add(BuildCompactHeaderPill(p, p.ModeId == "pine_ink" ? AppStrings.Get("nav.theme.warm") : AppStrings.Get("nav.theme.pine"), p.ModeId == "pine_ink" ? UiIconKind.Sun : UiIconKind.Moon, active: false, ToggleTheme));
        actions.Children.Add(BuildCompactHeaderPill(p, AppStrings.Get("nav.settings"), UiIconKind.Gear, active: activeTab == TabSettings, () => NavigateTo(TabSettings)));
        bar.Children.Add(actions);
        return bar;
    }

    private Node BuildPhoneBottomBar(ThemePalette p, AdaptiveLayoutProfile layout, string activeTab)
    {
        var safe = layout.SafeArea;
        (string Id, string Label, UiIconKind Icon, string Accent)[] navItems =
        [
            (TabToday, AppStrings.Get("nav.today"), UiIconKind.Sun, p.Cinnabar),
            (TabCourses, AppStrings.Get("nav.courses"), UiIconKind.Book, p.Indigo),
            (TabReview, AppStrings.Get("nav.review"), UiIconKind.Star, p.Ochre),
            (TabExam, AppStrings.Get("nav.exam"), UiIconKind.Trophy, p.Moss),
            (TabTutor, AppStrings.Get("nav.tutor"), UiIconKind.Owl, p.Lavender)
        ];

        var bar = new Div
        {
            Style = $"flex-shrink: 0; display: grid; grid-template-columns: repeat(5, minmax(0, 1fr)); padding: 4px {(int)safe.Right}px {(int)(4 + safe.EffectiveBottom)}px {(int)safe.Left}px; background-color: {p.ChromeGlass}; {p.BackdropBlur(14)} border-top: 1px solid {p.BorderSoft}; box-shadow: 0 -4px 18px rgba(100, 78, 42, 0.06); gap: 4px; box-sizing: border-box;"
        };

        foreach (var (id, label, icon, accent) in navItems)
        {
            var selected = IsPrimaryNavActive(id, activeTab);
            var activeBg = UiPrimitives.SoftHexBorder(accent, p.IsDark ? 0.20 : 0.14);
            bar.Children.Add(new Div
            {
                Class = "lf-nav-pill",
                Style = $"height: {layout.MinTouchTargetPx + 6}px; padding: 4px 2px; border-radius: 12px; cursor: pointer; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 3px; background-color: {(selected ? activeBg : "transparent")}; box-sizing: border-box;",
                OnClick = _ => NavigateTo(id),
                Children =
                {
                    WatercolorIllustrations.Icon(icon, selected ? accent : p.MutedInk, accent, 18),
                    new Text(label)
                    {
                        Style = $"font-size: 11px; font-weight: {(selected ? "700" : "500")}; color: {(selected ? p.Ink : p.MutedInk)}; white-space: nowrap;"
                    }
                }
            });
        }

        return bar;
    }

    private Node BuildTabletNavigationRail(ThemePalette p, AdaptiveLayoutProfile layout, string activeTab, ArcMotionLevel motionLevel)
    {
        var safe = layout.SafeArea;
        (string Id, string Label, UiIconKind Icon, string Accent)[] navItems =
        [
            (TabToday, AppStrings.Get("nav.today"), UiIconKind.Sun, p.Cinnabar),
            (TabCourses, AppStrings.Get("nav.courses"), UiIconKind.Book, p.Indigo),
            (TabReview, AppStrings.Get("nav.review"), UiIconKind.Star, p.Ochre),
            (TabExam, AppStrings.Get("nav.exam"), UiIconKind.Trophy, p.Moss),
            (TabTutor, AppStrings.Get("nav.tutor"), UiIconKind.Owl, p.Lavender)
        ];

        var rail = new Div
        {
            Style = $"flex-shrink: 0; width: {(int)(UiDesignTokens.TabletRailWidthPx + safe.Left)}px; padding: {(int)(14 + safe.Top)}px 8px {(int)(14 + safe.EffectiveBottom)}px {(int)(8 + safe.Left)}px; background-color: {p.ChromeGlass}; {p.BackdropBlur(14)} border-right: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowChrome}; display: flex; flex-direction: column; justify-content: space-between; align-items: stretch; gap: 12px; box-sizing: border-box;"
        };

        var top = new Div { Style = "display: flex; flex-direction: column; align-items: stretch; gap: 6px;" };
        top.Children.Add(new Div
        {
            Style = "display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 5px; padding: 4px 0 10px 0; border-bottom: 1px solid " + p.DividerSoft + ";",
            Children =
            {
                new ArcLivingFloat
                {
                    MotionLevel = motionLevel,
                    Mode = LivingFloatMode.GentleBob,
                    AmplitudePx = 2.0f,
                    PeriodSeconds = 4.8,
                    Child = WatercolorIllustrations.OwlMascot(p, sizePx: 36)
                },
                new Text(AppStrings.Get("app.title")) { Style = $"font-size: 13px; font-weight: 700; color: {p.Ink}; text-align: center;" }
            }
        });

        if (_navHistory.CanGoBack)
        {
            top.Children.Add(BuildRailItem(p, layout, "← " + AppStrings.Get("nav.back"), null, p.Indigo, selected: false, () => HandleBackNavigation()));
        }

        foreach (var (id, label, icon, accent) in navItems)
        {
            top.Children.Add(BuildRailItem(p, layout, label, icon, accent, selected: IsPrimaryNavActive(id, activeTab), () => NavigateTo(id)));
        }

        var bottom = new Div { Style = "display: flex; flex-direction: column; align-items: stretch; gap: 6px; padding-top: 8px; border-top: 1px solid " + p.DividerSoft + ";" };
        bottom.Children.Add(BuildRailItem(p, layout, p.ModeId == "pine_ink" ? AppStrings.Get("nav.theme.warm") : AppStrings.Get("nav.theme.pine"), p.ModeId == "pine_ink" ? UiIconKind.Sun : UiIconKind.Moon, p.Ochre, selected: false, ToggleTheme));
        bottom.Children.Add(BuildRailItem(p, layout, AppStrings.Get("nav.settings"), UiIconKind.Gear, p.Indigo, selected: activeTab == TabSettings, () => NavigateTo(TabSettings)));

        rail.Children.Add(top);
        rail.Children.Add(bottom);
        return rail;
    }

    private static bool IsPrimaryNavActive(string navId, string activeTab) =>
        string.Equals(navId, activeTab, StringComparison.Ordinal)
        || (navId == TabCourses && activeTab is TabCourseOverview or TabStudy or TabNewCourse or TabIngestReview or TabOutline or TabCookPanel or TabCourseEdit or TabMistakes or TabStats or TabShare or TabPhase3);

    private static Node BuildRailItem(ThemePalette p, AdaptiveLayoutProfile layout, string label, UiIconKind? icon, string accent, bool selected, Action onClick)
    {
        var activeBg = UiPrimitives.SoftHexBorder(accent, p.IsDark ? 0.22 : 0.14);
        var activeBorder = UiPrimitives.SoftHexBorder(accent, 0.36);
        var item = new Div
        {
            Class = "lf-nav-pill",
            Style = $"width: 100%; min-height: {layout.MinTouchTargetPx + 4}px; padding: 6px 4px; border-radius: 12px; cursor: pointer; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 4px; background-color: {(selected ? activeBg : "transparent")}; border: 1px solid {(selected ? activeBorder : "transparent")}; box-sizing: border-box;",
            OnClick = _ => onClick()
        };
        if (icon is { } kind)
        {
            item.Children.Add(WatercolorIllustrations.Icon(kind, selected ? accent : p.MutedInk, accent, 18));
        }

        item.Children.Add(new Text(label) { Style = $"font-size: 11px; font-weight: {(selected ? "700" : "500")}; color: {(selected ? p.Ink : p.MutedInk)}; white-space: nowrap; text-align: center;" });
        return item;
    }

    private static Node BuildCompactHeaderPill(ThemePalette p, string label, UiIconKind icon, bool active, Action onClick) => new Div
    {
        Class = "lf-btn",
        Style = $"height: 34px; padding: 0 11px; border-radius: 10px; background-color: {(active ? p.Indigo : p.CardGlass)}; border: 1px solid {(active ? p.Indigo : p.BorderSoft)}; cursor: pointer; display: flex; flex-direction: row; align-items: center; justify-content: center; gap: 5px; box-sizing: border-box;",
        OnClick = _ => onClick(),
        Children =
        {
            WatercolorIllustrations.Icon(icon, active ? p.TextOnAccent : p.Ink, active ? p.TextOnAccent : p.Ochre, 14),
            new Text(label) { Style = $"font-size: 12px; font-weight: {(active ? "600" : "500")}; color: {(active ? p.TextOnAccent : p.Ink)}; white-space: nowrap;" }
        }
    };

    private Node BuildTopBar(ThemePalette p, AdaptiveLayoutProfile layout, string activeTab, ArcMotionLevel motionLevel)
    {
        (string Id, string Label, UiIconKind Icon, string Accent)[] navItems =
        [
            (TabToday, AppStrings.Get("nav.today"), UiIconKind.Sun, p.Cinnabar),
            (TabCourses, AppStrings.Get("nav.courses"), UiIconKind.Book, p.Indigo),
            (TabReview, AppStrings.Get("nav.review"), UiIconKind.Star, p.Ochre),
            (TabExam, AppStrings.Get("nav.exam"), UiIconKind.Trophy, p.Moss),
            (TabTutor, AppStrings.Get("nav.tutor"), UiIconKind.Owl, p.Lavender)
        ];

        var bar = new Div
        {
            Style = $"flex-shrink: 0; min-height: {UiDesignTokens.TopBarHeightPx + 6}px; width: 100%; background-image: {p.ChromeSkyFade}; padding: 4px 32px 0 32px; display: flex; align-items: center; box-sizing: border-box;"
        };

        // 内层与工作区共用宽度上限。无障碍大字或较宽的回退字体可让操作区整体换行。
        var inner = new Div
        {
            Style = $"width: 100%; max-width: {UiDesignTokens.WorkspaceMaxWidthPx}px; margin: 0 auto; display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 8px;"
        };

        var leftGroup = new Div { Style = "display: flex; flex-direction: row; align-items: center; flex-wrap: wrap; max-width: 100%; gap: 3px;" };
        var brand = new Div
        {
            Style = "display: flex; flex-direction: row; align-items: center; gap: 8px; margin-right: 8px; cursor: pointer;",
            OnClick = _ => NavigateTo(TabToday),
            Children =
            {
                new ArcLivingFloat
                {
                    MotionLevel = motionLevel,
                    Mode = LivingFloatMode.GentleBob,
                    AmplitudePx = 2.0f,
                    PeriodSeconds = 4.6,
                    Child = WatercolorIllustrations.OwlMascot(p, sizePx: 34)
                },
                new Text(AppStrings.Get("app.title")) { Style = $"font-size: 17px; font-weight: 700; color: {p.Ink}; white-space: nowrap;" }
            }
        };
        leftGroup.Children.Add(brand);

        foreach (var item in navItems)
        {
            var isSelected = IsPrimaryNavActive(item.Id, activeTab);
            var activeBg = UiPrimitives.SoftHexBorder(item.Accent, p.IsDark ? 0.22 : 0.14);
            var pill = new Div
            {
                Class = "lf-nav-pill",
                Style = $"height: 36px; padding: 0 {(layout.Viewport.WidthDp < ViewportMetrics.DesktopDefault.WidthDp ? 4 : 8)}px; border-radius: 999px; cursor: pointer; display: flex; flex-direction: row; align-items: center; justify-content: center; gap: 6px; background-color: {(isSelected ? activeBg : "transparent")}; box-sizing: border-box;",
                OnClick = _ => NavigateTo(item.Id),
                Children =
                {
                    WatercolorIllustrations.Icon(item.Icon, isSelected ? item.Accent : p.MutedInk, item.Accent, 16),
                    new Text(item.Label)
                    {
                        Style = $"font-size: 14px; font-weight: {(isSelected ? "700" : "500")}; color: {(isSelected ? p.Ink : p.MutedInk)}; white-space: nowrap;"
                    }
                }
            };
            if (isSelected)
            {
                pill.Children.Add(new Div { Style = $"width: 6px; height: 6px; border-radius: 999px; background-color: {item.Accent};" });
            }

            leftGroup.Children.Add(pill);
        }

        // 顶栏按可用宽度分级收起次要文字，五个主导航入口始终展示完整标签。
        var compact = layout.Viewport.WidthDp < UiDesignTokens.WorkspaceMaxWidthPx + 2 * layout.ContentPaddingHorizontalPx;
        var rightGroup = new Div { Id = "desktop-actions", Style = "display: flex; flex-direction: row; align-items: center; gap: 8px; flex-shrink: 0;" };
        rightGroup.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("nav.search"), activeTab == TabSearch ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary, () => NavigateTo(TabSearch), compact: true, icon: UiIconKind.Search, iconOnly: compact));
        rightGroup.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("nav.new_course"), UiButtonVariant.Primary, () => NavigateTo(TabNewCourse), compact: true, icon: UiIconKind.Plus, iconOnly: layout.Viewport.WidthDp < ViewportMetrics.DesktopDefault.WidthDp));
        rightGroup.Children.Add(UiPrimitives.Button(p, layout, p.ModeId == "pine_ink" ? AppStrings.Get("nav.theme.warm") : AppStrings.Get("nav.theme.pine"), UiButtonVariant.Secondary, ToggleTheme, compact: true, icon: p.ModeId == "pine_ink" ? UiIconKind.Sun : UiIconKind.Moon, iconOnly: compact));
        rightGroup.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("nav.settings"), activeTab == TabSettings ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary, () => NavigateTo(TabSettings), compact: true, icon: UiIconKind.Gear, iconOnly: compact));

        inner.Children.Add(leftGroup);
        inner.Children.Add(rightGroup);
        bar.Children.Add(inner);
        return bar;
    }

    private Node BuildCoursesView(ThemePalette p, AdaptiveLayoutProfile layout, ArcMotionLevel motionLevel)
    {
        var wrap = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 4}px;" };
        wrap.Children.Add(UiPrimitives.PageHeader(
            p,
            layout,
            AppStrings.Get("today.my_courses_title"),
            subtitle: null,
            UiPrimitives.Button(p, layout, AppStrings.Get("nav.new_course"), UiButtonVariant.Primary, () => NavigateTo(TabNewCourse), icon: UiIconKind.Plus),
            leadingIcon: UiIconKind.Book,
            iconTone: UiTone.Info));

        foreach (var item in _pending)
            wrap.Children.Add(item.Record.SourceReview is not null
                ? BuildSourceReviewRow(p, layout, item.Record)
                : BuildPendingCookRow(p, layout, item));
        foreach (var input in _library)
        {
            var id = input.Manifest.Id;
            var row = new Div { Key = id, Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px; width:100%; align-items:center;" };
            row.Children.Add(UiPrimitives.Button(p, layout, input.Manifest.Title,
                ActiveCourseId == id ? UiButtonVariant.Success : UiButtonVariant.Secondary,
                () => RunUiAction(() => OpenCourseAsync(id)), icon: UiIconKind.Book, wrapLabel: true));
            row.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("course.overview"), UiButtonVariant.Secondary,
                () => RunUiAction(() => OpenCourseAsync(id, TabCourseOverview))));
            wrap.Children.Add(row);
        }

        // 无框晴空绘本课程封面主区（直接舒展于画卷天空留白，取消多余外框）
        var sampleCard = new Div
        {
            Style = $"padding: {(layout.IsCompactPhone ? "12px 4px" : "14px 6px 18px 6px")}; border-bottom: 1px solid {p.DividerSoft}; display: flex; flex-direction: {(layout.IsCompactPhone ? "column" : "row")}; align-items: {(layout.IsCompactPhone ? "flex-start" : "center")}; justify-content: space-between; gap: 18px; width: 100%; box-sizing: border-box;"
        };

        var coverLeft = new Div
        {
            Style = "display: flex; flex-direction: row; align-items: center; gap: 18px; flex: 1; min-width: 220px;",
            Children =
            {
                new ArcLivingFloat
                {
                    MotionLevel = motionLevel,
                    Mode = LivingFloatMode.GentleBob,
                    AmplitudePx = 2.8f,
                    PeriodSeconds = 5.4,
                    Child = WatercolorIllustrations.CourseCoverArt(p, sizePx: layout.IsCompactPhone ? 72 : 88)
                },
                new Div
                {
                    Style = "display: flex; flex-direction: column; gap: 6px; flex: 1; min-width: 0;",
                    Children =
                    {
                        new Text(AppStrings.Get(_sampleCourseReady.Value ? "courses.sample_ready" :
                            _library.Count > 0 ? "courses.sample_title" : "courses.empty_title"))
                        {
                            Style = $"font-size: {(layout.IsCompactPhone ? 16 : 19)}px; font-weight: 700; color: {p.Ink};"
                        },
                        WatercolorIllustrations.StarRow(p, filledCount: 4, totalCount: 5, starSizePx: 15),
                        new Text(AppStrings.Get(_library.Count == 0 ? "courses.empty_desc" : "courses.sample_desc"))
                        {
                            Style = $"font-size: 13px; color: {p.MutedInk}; line-height: 1.45;"
                        }
                    }
                }
            }
        };

        var coverActions = new Div
        {
            Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px; flex-shrink: 0;",
            Children =
            {
                UiPrimitives.Button(p, layout, AppStrings.Get("today.open_sample"), UiButtonVariant.Success, TriggerCopySample, icon: UiIconKind.Play),
                UiPrimitives.Button(p, layout, AppStrings.Get("nav.onboarding"), UiButtonVariant.Secondary, () => NavigateTo(TabOnboarding), icon: UiIconKind.Compass)
            }
        };

        sampleCard.Children.Add(coverLeft);
        sampleCard.Children.Add(coverActions);
        wrap.Children.Add(sampleCard);

        // 1. 生成课程的三个步骤（去外框卡片，直接轻透浮于画卷之上，告别盒中套盒）
        var flowCols = layout.IsCompactPhone ? 1 : 3;
        wrap.Children.Add(new Div
        {
            Style = "display: flex; flex-direction: column; gap: 10px; width: 100%;",
            Children =
            {
                new Text(AppStrings.Get("courses.workflow_heading"))
                {
                    Style = $"font-size: {UiDesignTokens.FontSizeSection}px; font-weight: 700; color: {p.Ink}; padding-left: 4px;"
                },
                UiPrimitives.EqualGrid(flowCols, 12,
                [
                    BuildWorkspaceTile(p, layout, "01", AppStrings.Get("nav.new_course"), UiIconKind.Plus, UiTone.Info, () => NavigateTo(TabNewCourse)),
                    BuildWorkspaceTile(p, layout, "02", AppStrings.Get("ingest.title"), UiIconKind.Camera, UiTone.Warning, () => NavigateTo(TabIngestReview)),
                    BuildWorkspaceTile(p, layout, "03", AppStrings.Get("cook.title"), UiIconKind.WaveChart, UiTone.Success, () => NavigateTo(TabCookPanel))
                ])
            }
        });

        // 2. 学习与管理工具（5 列轻透宣纸磁贴直接呼吸于画卷之上）
        var toolCols = layout.IsCompactPhone ? 2 : 5;
        wrap.Children.Add(new Div
        {
            Style = "display: flex; flex-direction: column; gap: 10px; width: 100%;",
            Children =
            {
                new Text(AppStrings.Get("courses.tools_heading"))
                {
                    Style = $"font-size: {UiDesignTokens.FontSizeSection}px; font-weight: 700; color: {p.Ink}; padding-left: 4px;"
                },
                UiPrimitives.EqualGrid(toolCols, 10,
                [
                    BuildWorkspaceTile(p, layout, null, AppStrings.Get("edit.title"), UiIconKind.Book, UiTone.Creative, () => NavigateTo(TabCourseEdit)),
                    BuildWorkspaceTile(p, layout, null, AppStrings.Get("nav.mistakes"), UiIconKind.Puzzle, UiTone.Danger, () => NavigateTo(TabMistakes)),
                    BuildWorkspaceTile(p, layout, null, AppStrings.Get("nav.stats"), UiIconKind.BarChart, UiTone.Info, () => NavigateTo(TabStats)),
                    BuildWorkspaceTile(p, layout, null, AppStrings.Get("nav.share"), UiIconKind.Sparkles, UiTone.Success, () => NavigateTo(TabShare)),
                    BuildWorkspaceTile(p, layout, null, AppStrings.Get("nav.phase3"), UiIconKind.Trophy, UiTone.Warning, () => NavigateTo(TabPhase3))
                ])
            }
        });

        return wrap;
    }

    private static Node BuildWorkspaceTile(ThemePalette p, AdaptiveLayoutProfile layout, string? stepCode, string title, UiIconKind icon, UiTone tone, Action onClick)
    {
        var (tintBg, accentBorder, fgColor) = UiPrimitives.ResolveToneSurface(p, tone);
        var minH = layout.IsTouchLayout ? 72 : 68;
        var tile = new Div
        {
            Class = "lf-interactive-card",
            Style = $"min-height: {minH}px; padding: 13px 15px; border-radius: 16px; background-color: {p.CardGlass}; {p.BackdropBlur(12)} border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; cursor: pointer; display: flex; flex-direction: row; align-items: center; gap: 12px; box-sizing: border-box;",
            OnClick = _ => onClick()
        };

        tile.Children.Add(WatercolorIllustrations.IconBadge(icon, tintBg, fgColor, accentBorder, boxSizePx: 38, iconSizePx: 19, borderHex: accentBorder));

        var right = new Div { Style = "display: flex; flex-direction: column; gap: 4px; flex: 1; min-width: 0;" };
        if (!string.IsNullOrEmpty(stepCode))
        {
            right.Children.Add(UiPrimitives.Badge(p, stepCode, tone));
        }

        right.Children.Add(new Text(title)
        {
            Style = $"font-size: 13px; font-weight: 600; color: {p.Ink}; line-height: 1.3;"
        });
        tile.Children.Add(right);
        return tile;
    }

    private Node BuildIngestReview(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        if (_attachment is null && _panel is { } panel && (_cooking is not null || panel.IsTerminal))
            return BuildEmptyCard(p, AppStrings.Get("ingest.title"), AppStrings.Get("ingest.review_closed"),
                AppStrings.Get("cook.title"), () => NavigateTo(TabCookPanel));
        var state = IngestState ?? new IngestReviewState([]);
        return new IngestReviewView
        {
            Revision = _workflowVersion.Value,
            Key = state, ReviewState = state,
            SourceReader = _runtime?.Ingest,
            CourseId = ReviewCourseId,
            AttachmentTitle = _attachment?.Course.Title,
            OnDiscardAttachment = () => { DiscardAttachment(); NavigateTo(TabShare); },
            Palette = p,
            Layout = layout,
            OnStateChanged = () => _workflowVersion.Value++,
            HasOutline = _attachment is null && OutlineEditor is not null,
            NeedsReplanning = _draftSession?.NeedsReplanning == true,
            OnProceedToOutline = () =>
            {
                if (_attachment is not null) RunUiAction(SaveCourseAudioAsync);
                else if (OutlineEditor is not null && _draftSession is { NeedsReplanning: false }) NavigateTo(TabOutline);
                else RunUiAction(() => RunCookAsync(false));
            },
            OnVisionPage = _runtime?.BuildVisualCapabilities().VisionAvailable == true
                ? (source, number, target) => RunUiAction(() => RecognizePageAsync(source, number, RecognitionMethod.Vision, target)) : null,
            OnProofreadPage = _runtime is { } runtime && runtime.HasTextModel
                ? (source, number, target) => RunUiAction(() => RecognizePageAsync(source, number, RecognitionMethod.Proofread, target)) : null,
            OnReOcrPage = (srcId, pageNo) => RunUiAction(() => RecognizePageAsync(srcId, pageNo, RecognitionMethod.Local))
        };
    }

    private Node BuildNewCourseOrOutline(ThemePalette p, AdaptiveLayoutProfile layout, bool includeOutline)
    {
        _ = _workflowVersion.Value;
        return new NewCourseAndOutlineView
        {
            Palette = p,
            Layout = layout,
            ScaleTier = includeOutline && OutlineEditor is { } editor ? editor.SelectedScale : _scaleTier.Value,
            TopicSeedMode = _topicSeedMode.Value,
            ExamDate = _examDateInput,
            OnExamDateChanged = text => _examDateInput = text,
            TargetDifficulty = _targetDifficulty,
            OnSelectDifficulty = value => { _targetDifficulty = value; _workflowVersion.Value++; },
            SeedText = _seed,
            PastedText = _usePaste ? _pasted : null,
            WebAddress = _useWeb ? _webAddress : null,
            OnPasteChanged = value => ChangeCourseText(ref _pasted, value),
            OnWebChanged = value => _webAddress = value,
            OnTogglePaste = () => { LeaveInput(); _usePaste = !_usePaste; _workflowVersion.Value++; },
            OnToggleWeb = () => { _useWeb = !_useWeb; _workflowVersion.Value++; },
            OnSeedChanged = text => ChangeCourseText(ref _seed, text),
            Files = _files.ToArray(),
            Reading = MaterialsBusy,
            OnAddFile = () => RunUiAction(PickMaterialAsync),
            OnDropFiles = files => { foreach (var file in files) AddFile(file); },
            OnRemoveFile = path => { _files.Remove(path); _workflowVersion.Value++; },
            Editor = includeOutline ? OutlineEditor : null,
            OnGenerateCover = includeOutline && _runtime?.BuildVisualCapabilities().ImageGenerationAvailable == true
                ? draft => RunUiAction(() => GenerateCoverAsync(draft)) : null,
            CourseId = _draftCourseId, SourceReader = _runtime?.Ingest, Revision = _workflowVersion.Value,
            OnEdit = () => _workflowVersion.Value++,
            OnReviewSources = includeOutline && _draftSession is not null && _cooking is null ? () => NavigateTo(TabIngestReview) : null,
            OnReplan = () => RunUiAction(() => RunCookAsync(false)),
            InputPricePerMillion = _runtime?.LlmConfig.InputPricePerMillion,
            OutputPricePerMillion = _runtime?.LlmConfig.OutputPricePerMillion,
            OnSelectScale = tier =>
            {
                if (includeOutline && OutlineEditor is { } current)
                {
                    current.SelectScale(tier);
                    _workflowVersion.Value++;
                }
                else _scaleTier.Value = tier;
            },
            OnToggleSeedMode = seed => { if (_topicSeedMode.Value != seed) LeaveInput(); _topicSeedMode.Value = seed; },
            OnCapturePhoto = _runtime?.MediaCapture.IsCameraCaptureAvailable == true ? () => RunUiAction(CapturePhotoForCourseAsync) : null,
            OnProceedToReview = () => RunUiAction(() => PrepareMaterialsAsync(_topicSeedMode.Value ? _seed : null,
                _topicSeedMode.Value ? [] : _files.ToArray(), _examDateInput, _topicSeedMode.Value ? _targetDifficulty : null,
                !_topicSeedMode.Value && _usePaste ? _pasted : null, !_topicSeedMode.Value && _useWeb ? _webAddress : null)),
            OnApproveOutlineAndCook = () => RunUiAction(() => RunCookAsync(true))
        };
    }

    private Node BuildCookPanel(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        if (CookState is not { } state)
            return BuildEmptyCard(p, AppStrings.Get("cook.title"), AppStrings.Get("cook.empty"),
                AppStrings.Get("nav.new_course"), () => NavigateTo(TabNewCourse));
        if (!state.IsRunning && state.EndReason is null)
            return BuildEmptyCard(p, AppStrings.Get("cook.title"), AppStrings.Get("ingest.blocked_hint"),
                AppStrings.Get("ingest.title"), () => NavigateTo(TabIngestReview));
        return new CookMonitorView
        {
            Revision = _workflowVersion.Value,
            PanelState = state,
            Palette = p,
            Layout = layout,
            OnLearnTopicNow = topicId =>
            {
                if (state.CanOpenTopicForEarlyStudy(topicId))
                {
                    _statusBanner.Value = AppStrings.Format("main.opened_ready_topic", topicId);
                    OnOpenReadyTopic?.Invoke(topicId);
                    if (_draftCourseId is { } courseId) RunUiAction(() => OpenCourseAsync(courseId, TabStudy, topicId));
                }
            },
            OnPause = () => StopCook(true),
            OnResume = () => { if (state.CanResume) RunUiAction(() => RunCookAsync(_outlineApproved)); },
            OnReviewOutline = OutlineEditor is null ? null : () => AmendOutline(state),
            Ending = _endingCook,
            OnCancel = () => EndFromMonitor(state),
            OnChangeConcurrency = c => { state.MaxWriteConcurrency = c; Volatile.Write(ref _concurrency, c); _workflowVersion.Value++; },
            OnRemoveFailedTopic = topicId => AmendOutline(state, topicId),
            OnReviewExercises = topicId =>
            {
                if (_panel == state && state.IsTerminal && _draftCourseId is { } id)
                    RunUiAction(() => OpenCourseAsync(id, TabCourseEdit, topicId));
            }
        };
    }

    private Node BuildStudy(ThemePalette p, AdaptiveLayoutProfile layout, ArcMotionLevel motionLevel)
    {
        _ = _workflowVersion.Value;
        if (_course is { } course && (course.Activity != StudyActivity.Lesson || course.Study is null))
            return new StudyActivityView
            {
                Key = (course, course.Activity), Revision = _workflowVersion.Value, Course = course, Palette = p,
                CanGradeWithModel = _runtime?.HasTextModel == true,
                SourceReader = _runtime?.Ingest, Layout = layout, OnSubmit = SubmitPractice, OnAnswerFocus = FocusStudyInput,
                BindAnswer = BindAnswer,
                OnNextVariant = course.HasVariants ? NextVariant : null,
                OnOverview = () => NavigateTo(TabCourseOverview),
                OnReturn = () => ChangeStudyTask(course.ReturnToLesson), OnReference = () => ChangeStudyTask(course.OpenReference),
                OnReview = () => NavigateTo(TabReview)
            };
        if (StudyState is null)
        {
            return BuildEmptyCard(p, AppStrings.Get("courses.empty_title"), AppStrings.Get("courses.empty_desc"), AppStrings.Get("today.open_sample"), TriggerCopySample);
        }

        return new StudyView
        {
            Revision = _workflowVersion.Value,
            State = StudyState,
            Cover = _course?.Cover,
            ReadingHeight = _readingHeight.Value,
            SourceReader = _runtime?.Ingest,
            Palette = p,
            Layout = layout,
            MotionLevel = motionLevel,
            EmbeddedTutorState = TutorState,
            TutorPanel = !_studyTutorSidebarOpen || TutorState is null ? null : BuildTutor(p, layout),
            OnToggleTutor = () =>
            {
                LeaveInput();
                _studyTutorSidebarOpen = !_studyTutorSidebarOpen;
                if (!_studyTutorSidebarOpen) CloseTutorInput();
                _tutorFocused = _studyTutorSidebarOpen;
                _workflowVersion.Value++;
            },
            ShowTutorSidebar = _studyTutorSidebarOpen,
            OnOpenSideQuestion = excerpt =>
            {
                _studyTutorSidebarOpen = true;
                if (TutorState is not null)
                {
                    FocusStudyInput(null);
                    TutorState.FocusInput(false);
                    if (TutorState.SideQuestionExcerpt != excerpt) TutorState.CloseAndDiscardSideQuestion();
                    TutorState.SideQuestionExcerpt = excerpt;
                    TutorState.PanelMode = TutorPanelMode.SideQuestion;
                    _workflowVersion.Value++;
                }
            },
            OnReadAloudStep = () => RunUiAction(ReadAloudCurrentStepAsync), ReadingAloud = _reading is not null, OnStopReading = StopReading,
            Course = _course, Stats = StatsSnapshot?.TopicStats ?? [],
            OnOverview = _course is null ? null : () => NavigateTo(TabCourseOverview),
            PracticeCards = _course?.Practice ?? [],
            Recommended = _course?.RecommendedPractice(DateTimeOffset.UtcNow),
            OnNextVariant = _course?.HasVariants == true ? NextVariant : null,
            OnReference = _course is { } active ? () => ChangeStudyTask(active.OpenReference) : null,
            OnAnsweredQuestion = RecordClassroomAnswer,
            BindAnswer = BindAnswer,
            OnAssisted = card => { _course?.MarkAssisted(card); SaveStudy(); },
            OnAnswerFocus = FocusStudyInput,
            CanGradeWithModel = _runtime?.HasTextModel == true,
            OnSubmitPractice = SubmitPractice,
            OnAskHint = TutorState is null ? null : card =>
            {
                card.UseTutorHint();
                _course?.MarkAssisted(card);
                SaveStudy();
                _studyTutorSidebarOpen = true;
                FocusStudyInput(null);
                TutorState.PanelMode = TutorPanelMode.MainChat;
                TutorState.FocusInput(false);
                TutorState.SetHintContext(card);
                _workflowVersion.Value++;
            },
            OnSelectLesson = SelectCourseLesson,
            OnStateChanged = SaveStudy
        };
    }

    private void CloseTutorInput()
    {
        if (TutorState is not { } state) return;
        state.CloseWebSearch();
        if (state.PanelMode == TutorPanelMode.SideQuestion) state.CloseAndDiscardSideQuestion();
        state.LocalChangeDraft = null;
        state.ConfirmingApproval = null;
    }

    /// <summary>目录和课末共用切课逻辑。先捕获旧课的检查状态，再保存新书签。同一课次沿用原题卡与草稿。</summary>
    private void SelectCourseLesson(string topicId, string? lessonId)
    {
        if (_course is not { } course) return;
        if (course.CurrentTopicId != topicId || course.Study?.Lesson.Id != lessonId)
        {
            var mode = course.Study?.Mode ?? StudyWalkMode.Guided;
            PersistStudy();
            ChangeStudyTask(() =>
            {
                course.SelectLesson(topicId, lessonId);
                if (course.Study is { } study) study.Mode = mode;
            });
            SaveStudy();
        }
        else if (course.Activity != StudyActivity.Lesson) ChangeStudyTask(course.ReturnToLesson);
        if (ActiveTabId == TabStudy) _workspaceScroll.ChangePage();
        else NavigateTo(TabStudy);
    }

    private void ChangeStudyTask(Action change)
    {
        StopReading();
        LeaveInput();
        _focusedAnswer = null;
        _studyTutorSidebarOpen = false;
        _tutorFocused = false;
        CloseTutorInput();
        change();
        _workflowVersion.Value++;
    }

    private void NextVariant()
    {
        if (_course?.NextVariant() != true) { SetStatusAndRefresh(AppStrings.Get("study.variant_limit")); return; }
        LeaveInput();
        _focusedAnswer = null;
        _workflowVersion.Value++;
    }

    private Node BuildReview(ThemePalette p, AdaptiveLayoutProfile layout, ArcMotionLevel motionLevel, ArcMotionLevel decoration)
    {
        _ = _workflowVersion.Value;
        if (ReviewState is null)
        {
            return BuildEmptyCard(p, AppStrings.Get("review.empty_title"), AppStrings.Get("review.empty_desc"), AppStrings.Get("nav.courses"), () => NavigateTo(TabCourses));
        }

        return new ReviewView
        {
            Revision = _workflowVersion.Value,
            State = ReviewState,
            Cover = _course?.Cover,
            CourseTitle = _course?.Manifest.Title,
            Manifest = _course?.Manifest ?? StudyState?.Manifest,
            SourceReader = _runtime?.Ingest,
            Library = _library,
            OnChooseCourse = id => RunUiAction(() => OpenCourseAsync(id, TabReview)),
            Palette = p,
            Layout = layout,
            MotionLevel = motionLevel,
            DecorationLevel = decoration,
            OnRate = r => ReviewCard(r),
            OnUndo = () => ReviewCard(null),
            OnDailyLimit = n =>
            {
                ReviewState.SetDailyLimit(n, DateTimeOffset.UtcNow);
                if (_course is { } course) RunBackgroundSave(() => course.SaveReviewAsync());
                _workflowVersion.Value++;
            },
            OnStateChanged = () => _workflowVersion.Value++
        };
    }

    private Node BuildExam(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        return new ExamView
        {
            Key = (_course, ExamState),
            DecorationMotion = DecorationMotion,
            Revision = _workflowVersion.Value,
            Session = ExamState,
            Preview = ExamState is null ? _course?.NextExam : null,
            History = _course?.ExamHistory ?? [],
            UnreadableExams = _course?.UnreadableExams ?? 0,
            OnOpenReport = entry => RunUiAction(() => OpenExamReportAsync(entry)),
            OnPreview = PreviewExam,
            Manifest = _course?.Manifest,
            SourceReader = _runtime?.Ingest,
            Topics = _course?.Manifest.Topics ?? [],
            Palette = p,
            Layout = layout,
            OnStartSampleExam = StartExam,
            OnSubmitExam = SubmitExam,
            OnAbandon = () => FinishExam(abandon: true),
            OnReload = () => { if (_course is { } course) RunUiAction(() => OpenCourseAsync(course.Manifest.Id, TabExam)); },
            CanGradeWithModel = _runtime?.HasTextModel == true,
            OnGrade = card => GradeOpenAnswer(card, ExamState),
            OnDraftChanged = SaveExam,
            OnPracticeWrong = () => Practice(ExamState?.GetWrongExercises()),
            OnOpenMistakes = id => { _mistakeTopic = id; NavigateTo(TabMistakes); },
            OnPracticeWeakTopics = () => Practice(ExamState?.GetWeakestTopicExercises())
        };
    }

    private Node BuildTutor(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        if (TutorState is null)
        {
            return BuildEmptyCard(p, AppStrings.Get("tutor.phase2_title"), AppStrings.Get("tutor.phase2_desc"), AppStrings.Get("nav.courses"), () => NavigateTo(TabCourses));
        }

        return new TutorView
        {
            Revision = _workflowVersion.Value,
            State = TutorState,
            SourceReader = _runtime?.Ingest,
            Palette = p,
            Layout = layout,
            OnInputFocus = () => { if (ActiveTabId == TabStudy) FocusStudyInput(null); _workflowVersion.Value++; },
            OnSendPrompt = prompt => RunUiAction(() => AskTutorAsync(prompt)),
            OnWebSearch = _runtime is null ? null : () => RunUiAction(SearchWebAsync),
            OnRequestExercise = prompt => RunUiAction(() => AskTutorAsync(prompt, requestExercise: true)),
            OnRequestChange = request => RunUiAction(() => RequestTutorChangeAsync(request)),
            CanGradeWithModel = _runtime?.HasTextModel == true,
            OnGradeOpenAnswer = card => GradeOpenAnswer(card, null, TutorState),
            OnAskSideQuestion = prompt => RunUiAction(() => AskTutorAsync(prompt, true)),
            OnRefreshMemoryPreview = () => RunUiAction(RefreshMemoryAsync),
            OnRequestBulkClearMemory = () => RunUiAction(RequestClearMemoryAsync),
            OnPromoteSideQuestion = () => RunUiAction(PromoteQuestionAsync),
            OnResolveApproval = (id, approve) => RunUiAction(() => ResolveApprovalAsync(id, approve)),
            OnStateChanged = () => _workflowVersion.Value++
        };
    }

    private Node BuildTodayView(ThemePalette p, AdaptiveLayoutProfile layout, SpringSpec spring, ArcMotionLevel motionLevel)
    {
        if (TodayPlan is not null)
        {
            return new TodayPlanView
            {
                Plan = TodayPlan,
                Palette = p,
                Layout = layout,
                MotionLevel = motionLevel,
                Study = StudyState,
                Cover = _course?.Cover,
                SampleCourseReady = _sampleCourseReady.Value,
                OnOpenItem = (item, tab) => RunUiAction(() => OpenCourseAsync(item.CourseId, tab, planItem: item)),
                OnChangeBudget = ChangeBudget,
                OnOpenSampleCourse = TriggerCopySample,
                OnNavigate = NavigateTo
            };
        }
        var modeText = SoftwareMode ? AppStrings.Get("main.render_software") : AppStrings.Get("main.render_gpu");
        var sampleText = _sampleCourseReady.Value ? AppStrings.Get("courses.sample_ready") : AppStrings.Get("today.empty_desc");

        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px;" };
        root.Children.Add(UiPrimitives.PageHeader(
            p,
            layout,
            AppStrings.Get("nav.today"),
            AppStrings.Get("app.tagline"),
            UiPrimitives.Button(p, layout, "+ " + AppStrings.Get("nav.new_course"), UiButtonVariant.Primary, () => NavigateTo(TabNewCourse))));

        root.Children.Add(UiPrimitives.EmptyPanel(
            p,
            layout,
            motionLevel,
            AppStrings.Get("today.empty_title"),
            sampleText,
            AppStrings.Get("today.open_sample"),
            TriggerCopySample,
            UiPrimitives.Button(p, layout, AppStrings.Get("nav.onboarding"), UiButtonVariant.Secondary, () => NavigateTo(TabOnboarding))));

        root.Children.Add(UiPrimitives.SectionCard(
            p,
            layout,
            title: AppStrings.Get("today.shortcuts_title"),
            children:
            [
                UiPrimitives.EqualGrid(layout.IsCompactPhone ? 2 : 4, 10,
                [
                    BuildWorkspaceTile(p, layout, null, AppStrings.Get("ingest.title"), UiIconKind.Camera, UiTone.Warning, () => NavigateTo(TabIngestReview)),
                    BuildWorkspaceTile(p, layout, null, AppStrings.Get("cook.title"), UiIconKind.WaveChart, UiTone.Success, () => NavigateTo(TabCookPanel)),
                    BuildWorkspaceTile(p, layout, null, AppStrings.Get("nav.mistakes"), UiIconKind.Puzzle, UiTone.Danger, () => NavigateTo(TabMistakes)),
                    BuildWorkspaceTile(p, layout, null, AppStrings.Get("nav.stats"), UiIconKind.BarChart, UiTone.Info, () => NavigateTo(TabStats))
                ]),
                new Text(AppStrings.Format("main.runtime_info", modeText, $"{spring.Stiffness:F1}", p.ModeId))
                {
                    Style = $"font-size: 12px; color: {p.MutedInk};"
                }
            ]));

        if (_runtime is not null)
        {
            _ = _micVersion.Value;
            root.Children.Add(new DictationMicButton
            {
                Controller = _runtime.Dictation,
                Palette = p,
                OnProbeRequested = ProbeMicrophone,
                OnUndoRequested = UndoDictation
            });
        }

        return root;
    }

    private Node BuildOnboardingView(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var step = Math.Clamp(_onboardingStep.Value, 1, 5);
        var stepTitle = step switch
        {
            1 => AppStrings.Get("onboarding.step1"),
            2 => AppStrings.Get("onboarding.step2"),
            3 => AppStrings.Get("onboarding.step3"),
            4 => AppStrings.Get("onboarding.step4"),
            _ => AppStrings.Get("onboarding.step5")
        };
        var stepDetail = step switch
        {
            1 => AppStrings.Format("main.onboarding_detail_1", _runtime?.DataDirectory ?? AppStrings.Get("common.default_location")),
            2 => AppStrings.Get("main.onboarding_detail_2"),
            3 => AppStrings.Get("main.onboarding_detail_3"),
            4 => AppStrings.Get("main.onboarding_detail_4"),
            _ => AppStrings.Get("main.onboarding_detail_5")
        };

        var focus = new Div
        {
            Style = UiDesignTokens.WorkspaceContainerStyle(layout, UiDesignTokens.FocusMaxWidthPx)
        };
        focus.Children.Add(UiPrimitives.PageHeader(
            p,
            layout,
            AppStrings.Get("onboarding.title"),
            AppStrings.Format("main.onboarding_step_progress", stepTitle, step)));
        focus.Children.Add(UiPrimitives.ProgressBar(p, step / 5.0, p.Indigo, heightPx: 6));

        var contentNodes = new List<Node>
        {
            new Text(stepDetail) { Style = $"font-size: 14px; color: {p.Ink}; line-height: 1.65;" }
        };

        if (step == 1 && _runtime?.FileDialogs.SupportsDirectorySelection == true)
        {
            contentNodes.Add(BuildDataActions(p, layout, onboarding: true));
        }
        else if (step == 2)
        {
            contentNodes.Add(BuildModelEditor(p, layout));
        }
        else if (step == 3)
        {
            if (_runtime is not null) contentNodes.Add(BuildLocalModels(p, layout, microphoneOnly: true));
            contentNodes.Add(BuildSpeechSettings(p, layout, true));
        }
        else if (step == 4)
        {
            contentNodes.Add(UiPrimitives.Button(p, layout, AppStrings.Get("onboarding.copy_sample"), UiButtonVariant.Success, TriggerCopySample));
        }

        focus.Children.Add(UiPrimitives.SectionCard(p, layout, title: stepTitle, children: contentNodes.ToArray()));

        var footer = new Div
        {
            Style = "display: flex; flex-direction: row; justify-content: space-between; align-items: center; gap: 12px; width: 100%;"
        };
        footer.Children.Add(step > 1
            ? UiPrimitives.Button(p, layout, "← " + AppStrings.Get("onboarding.prev"), UiButtonVariant.Secondary, () => SetOnboardingStep(step - 1))
            : new Div());

        footer.Children.Add(step < 5
            ? UiPrimitives.Button(p, layout, AppStrings.Get("onboarding.next") + " →", UiButtonVariant.Primary, () => SetOnboardingStep(step + 1))
            : UiPrimitives.Button(p, layout, AppStrings.Get("onboarding.finish"), UiButtonVariant.Success, FinishOnboarding));

        focus.Children.Add(footer);
        return focus;
    }

    private Node BuildSettingsView(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var sections = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 4}px;" };
        sections.Children.Add(UiPrimitives.PageHeader(
            p,
            layout,
            AppStrings.Get("settings.title"),
            trailing: UiPrimitives.Button(p, layout, AppStrings.Get("nav.onboarding"), UiButtonVariant.Secondary, () => NavigateTo(TabOnboarding), compact: true)));

        sections.Children.Add(BuildModelEditor(p, layout));

        // 2. 外观、语言与动效 —— 清晰的单选分段轨道，彻底消除双蓝并存歧义
        var currentLang = _language.Value;
        var themeSegments = new List<UiSegmentItem>
        {
            new(AppStrings.Get("nav.theme.warm"), p.ModeId == "warm_paper", () => SetTheme("warm_paper")),
            new(AppStrings.Get("nav.theme.pine"), p.ModeId == "pine_ink", () => SetTheme("pine_ink"))
        };

        var langSegments = new List<UiSegmentItem>
        {
            new(AppStrings.Get("settings.language.system"), currentLang == LearnFast.Contracts.LearnFastDomainConstants.UiLocales.System, () => SetLanguage(LearnFast.Contracts.LearnFastDomainConstants.UiLocales.System))
        };
        foreach (var opt in AppStrings.SupportedLanguages)
        {
            var code = opt.Code;
            langSegments.Add(new UiSegmentItem(opt.NativeLabel, string.Equals(currentLang, code, StringComparison.OrdinalIgnoreCase), () => SetLanguage(code)));
        }

        sections.Children.Add(UiPrimitives.SectionListCard(
            p,
            layout,
            title: AppStrings.Get("settings.section.appearance"),
            subtitle: null,
            headerRight: null,
            rows:
            [
                UiPrimitives.AlignedRow(p, layout, AppStrings.Get("nav.theme.warm") + " / " + AppStrings.Get("nav.theme.pine"), null, UiPrimitives.SegmentedControl(p, layout, themeSegments)),
                UiPrimitives.AlignedRow(p, layout, AppStrings.Get("settings.section.language"), null, UiPrimitives.SegmentedControl(p, layout, langSegments)),
                UiPrimitives.AlignedRow(p, layout, AppStrings.Get("settings.line_height"), null, UiPrimitives.SegmentedControl(p, layout,
                    UiDesignTokens.ReadingHeights.Select(height => new UiSegmentItem(UiDesignTokens.ReadingLineHeight(height),
                        _readingHeight.Value == height, () =>
                        {
                            _readingHeight.Value = height;
                            if (_runtime is { } runtime) RunBackgroundSave(() => runtime.SaveThemeAsync(runtime.Theme with { LineHeight = height }));
                        })).ToList())),
                UiPrimitives.AlignedRow(p, layout, AppStrings.Get("settings.motion"), null,
                    UiPrimitives.SegmentedControl(p, layout, ArcMotionPolicy.Options.Select(option =>
                        new UiSegmentItem(AppStrings.Get("settings.motion." + option),
                            _motionLevel.Value == option, () => SetMotionLevel(option))).ToList()))
            ]));

        // 3. 本地能力与数据（单层细线列表，彻底消除双重嵌套边框）
        if (_runtime is not null) sections.Children.Add(BuildLocalModels(p, layout, microphoneOnly: false));
        sections.Children.Add(BuildRetrievalSettings(p, layout));
        sections.Children.Add(BuildSpeechSettings(p, layout, true));
        sections.Children.Add(BuildSpeechSettings(p, layout, false));
        sections.Children.Add(new OcrSettingsView
        {
            Palette = p, Layout = layout, Settings = _runtime?.Settings ?? new(),
            OnMode = mode =>
            {
                if (_runtime is not { } runtime) return;
                RunBackgroundSave(() => runtime.SaveOcrModeAsync(mode));
                _workflowVersion.Value++;
            },
            OnEngine = engine =>
            {
                if (_runtime is not { } runtime) return;
                RunBackgroundSave(() => runtime.SaveOcrEngineAsync(engine));
                _workflowVersion.Value++;
            }
        });
        sections.Children.Add(UiPrimitives.SectionListCard(
            p,
            layout,
            title: AppStrings.Get("settings.section.data"),
            subtitle: null,
            headerRight: null,
            rows:
            [
                UiPrimitives.AlignedRow(p, layout, AppStrings.Get("settings.section.data"), AppStrings.Format("main.data_dir_label", _runtime?.DataDirectory ?? AppStrings.Get("common.default_location")), UiPrimitives.Button(p, layout, AppStrings.Get("settings.restore_sample"), UiButtonVariant.TintSuccess, TriggerCopySample, compact: true)),
                BuildDataActions(p, layout, onboarding: false)
            ]));

        return sections;
    }

    private Node BuildEmptyCard(ThemePalette p, string title, string desc, string ctaLabel, Action onCta) =>
        UiPrimitives.EmptyPanel(p, CurrentLayout, DecorationMotion, title, desc, ctaLabel, onCta);

    private Node BuildStatusFooter(ThemePalette p) =>
        string.IsNullOrWhiteSpace(_statusBanner.Value)
            ? new Div()
            : UiPrimitives.AlertBanner(p, _statusBanner.Value, UiTone.Info);

    private void ToggleTheme() => SetTheme(_themeMode.Value == "pine_ink" ? "warm_paper" : "pine_ink");

    private void SetTheme(string mode)
    {
        _themeMode.Value = mode;
        if (_runtime is not null)
        {
            RunBackgroundSave(() => _runtime.SaveThemeAsync(_runtime.Theme with { Mode = mode }));
        }
    }

    /// <summary>切换界面语言并即时同步宿主窗口标题（无需重启应用）。</summary>
    public void SetLanguage(string languageTag)
    {
        _language.Value = languageTag;
        AppStrings.SetCulture(languageTag);
        SyncHostWindowTitle();
        _workflowVersion.Value++;
        if (_runtime is not null)
        {
            RunBackgroundSave(() => _runtime.SaveThemeAsync(_runtime.Theme with { Language = languageTag }));
        }
    }

    private void SyncHostWindowTitle()
    {
        var title = AppStrings.Get("app.title");
        if (HostWindow is not null)
        {
            HostWindow.Title = title;
        }
        else if (WindowManager?.MainWindow is { } mainWindow)
        {
            mainWindow.Title = title;
        }

        OnWindowTitleChanged?.Invoke(title);
    }

    private void SetMotionLevel(string next)
    {
        if (_motionLevel.Value == next) return;
        _motionLevel.Value = next;
        if (_runtime is not null)
        {
            RunBackgroundSave(() => _runtime.SaveThemeAsync(_runtime.Theme with { MotionLevel = next }));
        }
    }

    private void ProbeMicrophone()
    {
        if (_runtime is null)
        {
            _statusBanner.Value = AppStrings.Get("main.runtime_not_ready");
            return;
        }

        var result = _runtime.Dictation.ProbeDevice();
        _micVersion.Value++;
        _workflowVersion.Value++;
        _inputFeedback = result.IsAvailable ? AppStrings.Get("speech.device_found") : DiagnosticLocalizer.Format(result.Diagnostic);
        _statusBanner.Value = _inputFeedback;
        RunBackgroundSave(() => _runtime.SaveOnboardingAsync(_runtime.Onboarding with { MicChecked = true, MicAvailable = result.IsAvailable }));
    }

    private void UndoDictation()
    {
        if (_runtime is not null && _undoCorrection?.TryUndoCorrection() == true && _runtime.Dictation.UndoLastCorrection() is not null)
        {
            _micVersion.Value++;
            ResetProofreading();
            _workflowVersion.Value++;
            _statusBanner.Value = DiagnosticLocalizer.Dictation(_runtime.Dictation);
        }
    }

    private void TriggerCopySample()
    {
        if (_runtime is null)
        {
            _sampleCourseReady.Value = true;
            _statusBanner.Value = AppStrings.Get("main.sample_demo_ready");
            return;
        }

        RunUiAction(CopySampleCourseAsync);
    }

    private async Task CopySampleCourseAsync()
    {
        if (_runtime is null)
        {
            return;
        }

        try
        {
            var manifest = await _runtime.OpenSampleCourseAsync();
            await OpenCourseAsync(manifest.Id);
            DispatchUi(() =>
            {
                _sampleCourseReady.Value = true;
                _statusBanner.Value = AppStrings.Format("main.sample_saved", manifest.Title);
                _workflowVersion.Value++;
            });
        }
        catch (Exception ex)
        {
            SetStatusAndRefresh(AppStrings.Format("main.sample_restore_failed", ex.Message));
        }
    }
}
