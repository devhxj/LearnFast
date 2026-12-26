using AwA.Arc.Motion;
using AwAUI;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Phase3;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;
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
    private readonly State<string> _themeMode = new("warm_paper");
    private readonly State<int> _onboardingStep = new(1);
    private readonly State<string> _statusBanner = new(string.Empty);
    private readonly State<bool> _sampleCourseReady = new(false);
    private readonly State<string> _selectedProtocol = new("chat_completions");
    private readonly State<string> _motionLevel = new("system");
    private readonly State<string> _language = new("system");
    private readonly State<int> _micVersion = new(0);
    private readonly State<string> _scaleTier = new("compact");
    private readonly State<bool> _topicSeedMode = new(false);
    private readonly State<int> _workflowVersion = new(0);
    private readonly State<ViewportMetrics> _viewport = new(ViewportMetrics.DesktopDefault);
    private readonly NavigationHistoryStack _navHistory = new(TabToday);

    private DesktopAppRuntime? _runtime;
    private CookOutlinePayload? _editableOutline;
    private FsrsFitResultPayload? _liveFsrsFit;
    private bool _studyTutorSidebarOpen;
    private bool _initialized;

    public bool SoftwareMode { get; init; }
    public DesktopAppRuntime? Runtime { get; init; }
    public ViewportMetrics Viewport { get; init; } = ViewportMetrics.DesktopDefault;
    public string InitialTab { get; init; } = TabToday;
    public string InitialThemeMode { get; init; } = "warm_paper";
    public string? InitialLanguage { get; init; }
    public IngestReviewState? IngestState { get; init; }
    public CookOutlinePayload? InitialOutline { get; init; }
    public CookPanelState? CookState { get; init; }
    public StudyPageState? StudyState { get; init; }
    public ReviewSessionState? ReviewState { get; init; }
    public ExamSessionState? ExamState { get; init; }
    public TutorPageState? TutorState { get; init; }
    public IReadOnlyList<CourseEditPlanPayload>? EditPlans { get; init; }
    public IReadOnlyList<CourseCommitSummaryPayload>? CommitHistory { get; init; }
    public CourseCommitDiffPayload? SelectedCommitDiff { get; init; }
    public IReadOnlyList<MistakeBookViewItemPayload>? MistakeItems { get; init; }
    public LearningStatsPayload? StatsSnapshot { get; init; }
    public EnhancersConfigPayload? EnhancersConfig { get; init; }
    public IReadOnlyList<CalendarEventPayload>? CalendarEvents { get; init; }
    public FsrsFitResultPayload? FsrsFitResult { get; init; }
    public DailyPlanPayload? TodayPlan { get; init; }
    public IReadOnlyList<RetrievalHit>? SearchHits { get; init; }
    public Action<string>? OnOpenReadyTopic { get; init; }

    public string ActiveTabId => _activeTab.Value;
    public bool CanGoBack => _navHistory.CanGoBack || _activeTab.Value != TabToday;
    public AdaptiveLayoutProfile CurrentLayout => AdaptiveLayoutProfile.Resolve(_viewport.Value);

    /// <summary>切换到目标页面并记录到跨平台导航返回栈。</summary>
    public void NavigateTo(string tabId)
    {
        EnsureInitializedFromProps();
        if (string.IsNullOrWhiteSpace(tabId))
        {
            return;
        }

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

        if (_activeTab.Value == TabStudy && StudyState is { ActiveCitationId: not null })
        {
            StudyState.ActiveCitationId = null;
            _workflowVersion.Value++;
            return true;
        }

        if (_activeTab.Value == TabStudy && _studyTutorSidebarOpen)
        {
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
            _activeTab.Value = previous;
            return true;
        }

        if (_activeTab.Value != TabToday)
        {
            _navHistory.ResetTo(TabToday);
            _activeTab.Value = TabToday;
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
    public bool HandleShortcut(string key, bool primaryModifier, bool isComposing = false, bool focusInTextInput = false)
    {
        if (isComposing || string.IsNullOrEmpty(key))
        {
            return false;
        }

        if (primaryModifier)
        {
            var next = key.ToLowerInvariant() switch
            {
                "1" => TabToday,
                "2" => TabCourses,
                "3" => TabReview,
                "4" => TabExam,
                "5" => TabTutor,
                "k" => TabSearch,
                "n" => TabNewCourse,
                "," => TabSettings,
                _ => null
            };

            if (next is not null)
            {
                NavigateTo(next);
                return true;
            }

            return false;
        }

        if (focusInTextInput || _activeTab.Value != TabReview || ReviewState is null)
        {
            return false;
        }

        switch (key.ToLowerInvariant())
        {
            case " ":
            case "space":
                ReviewState.Flip();
                _workflowVersion.Value++;
                return true;
            case "1":
            case "2":
            case "3":
            case "4":
                ReviewState.RateCurrent(int.Parse(key, System.Globalization.CultureInfo.InvariantCulture), DateTimeOffset.UtcNow);
                _workflowVersion.Value++;
                return true;
            case "z":
                ReviewState.UndoLast(DateTimeOffset.UtcNow);
                _workflowVersion.Value++;
                return true;
            default:
                return false;
        }
    }

    private void EnsureInitializedFromProps()
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        _runtime = Runtime;
        _editableOutline = InitialOutline;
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
        _selectedProtocol.Value = Runtime?.LlmConfig.Protocol ?? "chat_completions";
        _motionLevel.Value = Runtime?.Theme.MotionLevel ?? "system";
        _language.Value = InitialLanguage ?? Runtime?.Theme.Language ?? LearnFast.Contracts.LearnFastDomainConstants.UiLocales.System;
    }

    protected override void OnMount()
    {
        base.OnMount();
        EnsureInitializedFromProps();
    }

    protected override Node Build()
    {
        EnsureInitializedFromProps();
        using var cultureScope = !string.IsNullOrWhiteSpace(InitialLanguage) ? AppStrings.PushScopedCulture(_language.Value) : null;
        var palette = ThemePalette.Resolve(_themeMode.Value);
        var layout = AdaptiveLayoutProfile.Resolve(_viewport.Value);
        var tab = _activeTab.Value;
        var spring = SpringSpec.FromVisual(0.28, 0.15);

        var body = tab switch
        {
            TabSettings => BuildSettingsView(palette, layout),
            TabOnboarding => BuildOnboardingView(palette, layout),
            TabNewCourse or TabOutline => BuildNewCourseOrOutline(palette, layout, includeOutline: tab == TabOutline),
            TabIngestReview => BuildIngestReview(palette, layout),
            TabCookPanel => BuildCookPanel(palette, layout),
            TabStudy => BuildStudy(palette, layout),
            TabSearch => new GlobalSearchView { Hits = SearchHits ?? [], Palette = palette, Layout = layout },
            TabCourseEdit => new CourseHistoryAndEditView
            {
                Palette = palette,
                Layout = layout,
                Plans = EditPlans ?? [],
                Commits = CommitHistory ?? [],
                SelectedDiff = SelectedCommitDiff
            },
            TabMistakes => new MistakeBookView { Mistakes = MistakeItems ?? [], Palette = palette, Layout = layout },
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
                StatusMessage = _statusBanner.Value,
                OnSyncLms = SyncLmsNotice,
                OnExportIcs = () => RunUiAction(ExportIcsAsync),
                OnExportMarkdown = () => RunUiAction(ExportMarkdownAsync),
                OnExportExam = () => RunUiAction(ExportExamHtmlAsync),
                OnExportAnki = () => RunUiAction(ExportAnkiCsvAsync),
                OnImportCsv = () => RunUiAction(ImportCsvAsync),
                OnFitFsrs = () => RunUiAction(FitFsrsWeightsAsync),
                OnResetFsrs = ResetFsrsWeights
            },
            TabCourses => BuildCoursesView(palette, layout),
            TabReview => BuildReview(palette, layout),
            TabExam => BuildExam(palette, layout),
            TabTutor => BuildTutor(palette, layout),
            _ => BuildTodayView(palette, layout, spring)
        };

        var safe = layout.SafeArea;
        if (layout.NavigationChrome == NavigationChromeKind.BottomBar)
        {
            // 手机紧凑形态：精简顶栏 + 全宽内容区 + 底部 5 入口导航栏（避让手势栏与软键盘）。
            return new Div
            {
                Style = $"display: flex; flex-direction: column; min-height: 100%; background-color: {palette.Paper}; color: {palette.Ink};",
                OnKeyDown = ev => HandleShortcut(ev.Key, ev.HasPrimaryModifier, ev.IsComposing, ev.Target is InputElement),
                Children =
                {
                    BuildPhoneTopHeader(palette, layout, tab),
                    new Div
                    {
                        Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx}px; padding: {layout.ContentPaddingVerticalPx}px {(int)(layout.ContentPaddingHorizontalPx + safe.Right)}px {layout.ContentPaddingVerticalPx}px {(int)(layout.ContentPaddingHorizontalPx + safe.Left)}px; flex: 1;",
                        Children =
                        {
                            body,
                            BuildStatusFooter(palette)
                        }
                    },
                    BuildPhoneBottomBar(palette, layout, tab)
                }
            };
        }

        if (layout.NavigationChrome == NavigationChromeKind.NavigationRail)
        {
            // 平板竖屏/横屏形态：左侧竖排导航轨 + 右侧主工作区（释放垂直学习空间并避让安全区）。
            return new Div
            {
                Style = $"display: flex; flex-direction: row; min-height: 100%; background-color: {palette.Paper}; color: {palette.Ink};",
                OnKeyDown = ev => HandleShortcut(ev.Key, ev.HasPrimaryModifier, ev.IsComposing, ev.Target is InputElement),
                Children =
                {
                    BuildTabletNavigationRail(palette, layout, tab),
                    new Div
                    {
                        Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx}px; padding: {(int)(layout.ContentPaddingVerticalPx + safe.Top)}px {(int)(layout.ContentPaddingHorizontalPx + safe.Right)}px {(int)(layout.ContentPaddingVerticalPx + safe.EffectiveBottom)}px {layout.ContentPaddingHorizontalPx}px; flex: 1;",
                        Children =
                        {
                            body,
                            BuildStatusFooter(palette)
                        }
                    }
                }
            };
        }

        return new Div
        {
            Style = $"display: flex; flex-direction: column; min-height: 100%; background-color: {palette.Paper}; color: {palette.Ink};",
            OnKeyDown = ev => HandleShortcut(ev.Key, ev.HasPrimaryModifier, ev.IsComposing, ev.Target is InputElement),
            Children =
            {
                BuildTopBar(palette, tab),
                new Div
                {
                    Style = "display: flex; flex-direction: column; gap: 16px; padding: 24px 32px; flex: 1;",
                    Children =
                    {
                        body,
                        BuildStatusFooter(palette)
                    }
                }
            }
        };
    }

    private Node BuildPhoneTopHeader(ThemePalette p, AdaptiveLayoutProfile layout, string activeTab)
    {
        var safe = layout.SafeArea;
        var bar = new Div
        {
            Style = $"display: flex; flex-direction: row; align-items: center; justify-content: space-between; padding: {(int)(8 + safe.Top)}px {(int)(12 + safe.Right)}px 8px {(int)(12 + safe.Left)}px; background-color: {p.Card}; border-bottom: 1px solid {p.Border}; gap: 8px;"
        };
        var titleLeft = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 8px;" };
        if (_navHistory.CanGoBack)
        {
            titleLeft.Children.Add(new Div
            {
                Style = $"{ResponsiveLayoutStyle.PillMetrics(layout)} border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer;",
                OnClick = _ => HandleBackNavigation(),
                Children = { new Text("← " + AppStrings.Get("nav.back")) { Style = $"font-size: 12px; color: {p.Indigo};" } }
            });
        }

        titleLeft.Children.Add(new Text(AppStrings.Get("app.title")) { Style = $"font-size: 16px; font-weight: 700; color: {p.Ink};" });
        bar.Children.Add(titleLeft);

        var actions = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 6px;" };
        actions.Children.Add(new Div
        {
            Style = $"{ResponsiveLayoutStyle.PillMetrics(layout)} border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer;",
            OnClick = _ => ToggleTheme(),
            Children = { new Text(p.ModeId == "pine_ink" ? AppStrings.Get("nav.theme.warm") : AppStrings.Get("nav.theme.pine")) { Style = $"font-size: 12px; color: {p.Ink};" } }
        });
        actions.Children.Add(new Div
        {
            Style = $"{ResponsiveLayoutStyle.PillMetrics(layout)} border-radius: 8px; background-color: {(activeTab == TabSettings ? p.Indigo : p.Paper)}; border: 1px solid {p.Border}; cursor: pointer;",
            OnClick = _ => NavigateTo(TabSettings),
            Children = { new Text(AppStrings.Get("nav.settings")) { Style = $"font-size: 12px; color: {(activeTab == TabSettings ? p.Card : p.Ink)};" } }
        });
        bar.Children.Add(actions);
        return bar;
    }

    private Node BuildPhoneBottomBar(ThemePalette p, AdaptiveLayoutProfile layout, string activeTab)
    {
        var safe = layout.SafeArea;
        (string Id, string Label)[] navItems =
        [
            (TabToday, AppStrings.Get("nav.today")),
            (TabCourses, AppStrings.Get("nav.courses")),
            (TabReview, AppStrings.Get("nav.review")),
            (TabExam, AppStrings.Get("nav.exam")),
            (TabTutor, AppStrings.Get("nav.tutor"))
        ];

        var bar = new Div
        {
            Style = $"display: flex; flex-direction: row; align-items: stretch; justify-content: space-around; padding: 4px {(int)(4 + safe.Right)}px {(int)(4 + safe.EffectiveBottom)}px {(int)(4 + safe.Left)}px; background-color: {p.Card}; border-top: 1px solid {p.Border}; gap: 2px;"
        };

        foreach (var (id, label) in navItems)
        {
            var selected = activeTab == id;
            bar.Children.Add(new Div
            {
                Style = $"flex: 1; min-height: {layout.MinTouchTargetPx}px; padding: 6px 4px; border-radius: 8px; cursor: pointer; display: flex; align-items: center; justify-content: center; background-color: {(selected ? p.Paper : p.Card)}; border-top: 2px solid {(selected ? p.Indigo : p.Card)};",
                OnClick = _ => NavigateTo(id),
                Children =
                {
                    new Text(label)
                    {
                        Style = $"font-size: 12px; font-weight: {(selected ? "700" : "400")}; color: {(selected ? p.Indigo : p.MutedInk)};"
                    }
                }
            });
        }

        return bar;
    }

    private Node BuildTabletNavigationRail(ThemePalette p, AdaptiveLayoutProfile layout, string activeTab)
    {
        var safe = layout.SafeArea;
        (string Id, string Label)[] navItems =
        [
            (TabToday, AppStrings.Get("nav.today")),
            (TabCourses, AppStrings.Get("nav.courses")),
            (TabReview, AppStrings.Get("nav.review")),
            (TabExam, AppStrings.Get("nav.exam")),
            (TabTutor, AppStrings.Get("nav.tutor"))
        ];

        var rail = new Div
        {
            Style = $"width: 88px; padding: {(int)(12 + safe.Top)}px 8px {(int)(12 + safe.EffectiveBottom)}px {(int)(8 + safe.Left)}px; background-color: {p.Card}; border-right: 1px solid {p.Border}; display: flex; flex-direction: column; justify-content: space-between; gap: 12px;"
        };

        var top = new Div { Style = "display: flex; flex-direction: column; gap: 6px;" };
        top.Children.Add(new Text(AppStrings.Get("app.title")) { Style = $"font-size: 14px; font-weight: 700; color: {p.Ink}; padding: 4px 2px;" });
        if (_navHistory.CanGoBack)
        {
            top.Children.Add(new Div
            {
                Style = $"min-height: 44px; padding: 6px; border-radius: 8px; cursor: pointer; display: flex; align-items: center; justify-content: center; background-color: {p.Paper}; border: 1px solid {p.Border};",
                OnClick = _ => HandleBackNavigation(),
                Children = { new Text("← " + AppStrings.Get("nav.back")) { Style = $"font-size: 11px; color: {p.Indigo};" } }
            });
        }
        foreach (var (id, label) in navItems)
        {
            var selected = activeTab == id;
            top.Children.Add(new Div
            {
                Style = $"min-height: {layout.MinTouchTargetPx}px; padding: 8px 6px; border-radius: 8px; cursor: pointer; display: flex; align-items: center; justify-content: center; background-color: {(selected ? p.Paper : p.Card)}; border: 1px solid {(selected ? p.Indigo : p.Border)};",
                OnClick = _ => NavigateTo(id),
                Children =
                {
                    new Text(label) { Style = $"font-size: 12px; font-weight: {(selected ? "700" : "400")}; color: {(selected ? p.Indigo : p.Ink)};" }
                }
            });
        }

        var bottom = new Div { Style = "display: flex; flex-direction: column; gap: 6px;" };
        bottom.Children.Add(new Div
        {
            Style = $"min-height: 44px; padding: 6px; border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer; display: flex; align-items: center; justify-content: center;",
            OnClick = _ => ToggleTheme(),
            Children = { new Text(p.ModeId == "pine_ink" ? AppStrings.Get("nav.theme.warm") : AppStrings.Get("nav.theme.pine")) { Style = $"font-size: 11px; color: {p.Ink};" } }
        });
        bottom.Children.Add(new Div
        {
            Style = $"min-height: 44px; padding: 6px; border-radius: 8px; background-color: {(activeTab == TabSettings ? p.Indigo : p.Paper)}; border: 1px solid {p.Border}; cursor: pointer; display: flex; align-items: center; justify-content: center;",
            OnClick = _ => NavigateTo(TabSettings),
            Children = { new Text(AppStrings.Get("nav.settings")) { Style = $"font-size: 11px; color: {(activeTab == TabSettings ? p.Card : p.Ink)};" } }
        });

        rail.Children.Add(top);
        rail.Children.Add(bottom);
        return rail;
    }

    private Node BuildTopBar(ThemePalette p, string activeTab)
    {
        (string Id, string Label, string Hint)[] navItems =
        [
            (TabToday, AppStrings.Get("nav.today"), "Ctrl+1"),
            (TabCourses, AppStrings.Get("nav.courses"), "Ctrl+2"),
            (TabReview, AppStrings.Get("nav.review"), "Ctrl+3"),
            (TabExam, AppStrings.Get("nav.exam"), "Ctrl+4"),
            (TabTutor, AppStrings.Get("nav.tutor"), "Ctrl+5")
        ];

        var bar = new Div
        {
            Style = $"display: flex; flex-direction: row; align-items: center; justify-content: space-between; padding: 12px 24px; background-color: {p.Card}; border-bottom: 1px solid {p.Border}; gap: 16px;"
        };

        var leftGroup = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 12px;" };
        leftGroup.Children.Add(new Text(AppStrings.Get("app.title")) { Style = $"font-size: 18px; font-weight: 700; color: {p.Ink}; margin-right: 8px;" });

        foreach (var item in navItems)
        {
            var isSelected = activeTab == item.Id;
            leftGroup.Children.Add(new Div
            {
                Style = $"padding: 6px 12px; border-radius: 8px; cursor: pointer; background-color: {(isSelected ? p.Paper : p.Card)}; border: 1px solid {(isSelected ? p.Indigo : p.Border)};",
                OnClick = _ => _activeTab.Value = item.Id,
                Children =
                {
                    new Text(item.Label)
                    {
                        Style = $"font-size: 14px; font-weight: {(isSelected ? "600" : "400")}; color: {(isSelected ? p.Indigo : p.Ink)};"
                    }
                }
            });
        }

        var rightGroup = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 8px;" };
        rightGroup.Children.Add(new Div
        {
            Style = $"padding: 6px 10px; border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer;",
            OnClick = _ => ToggleTheme(),
            Children =
            {
                new Text(p.ModeId == "pine_ink" ? AppStrings.Get("nav.theme.warm") : AppStrings.Get("nav.theme.pine"))
                {
                    Style = $"font-size: 13px; color: {p.Ink};"
                }
            }
        });

        rightGroup.Children.Add(new Div
        {
            Style = $"padding: 6px 10px; border-radius: 8px; background-color: {(activeTab == TabOnboarding ? p.Paper : p.Card)}; border: 1px solid {p.Border}; cursor: pointer;",
            OnClick = _ => _activeTab.Value = TabOnboarding,
            Children = { new Text(AppStrings.Get("nav.onboarding")) { Style = $"font-size: 13px; color: {p.MutedInk};" } }
        });

        rightGroup.Children.Add(new Div
        {
            Style = $"padding: 6px 12px; border-radius: 8px; background-color: {(activeTab == TabSettings ? p.Indigo : p.Paper)}; border: 1px solid {p.Border}; cursor: pointer;",
            OnClick = _ => _activeTab.Value = TabSettings,
            Children =
            {
                new Text(AppStrings.Get("nav.settings"))
                {
                    Style = $"font-size: 13px; color: {(activeTab == TabSettings ? p.Card : p.Ink)};"
                }
            }
        });

        bar.Children.Add(leftGroup);
        bar.Children.Add(rightGroup);
        return bar;
    }

    private Node BuildCoursesView(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var wrap = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx}px;" };
        wrap.Children.Add(BuildEmptyCard(p, AppStrings.Get("courses.empty_title"), AppStrings.Get("courses.empty_desc"), AppStrings.Get("today.open_sample"), TriggerCopySample));
        var row = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 10px;" };
        row.Children.Add(BuildActionButton(p, AppStrings.Get("nav.new_course"), p.Indigo, () => NavigateTo(TabNewCourse)));
        row.Children.Add(BuildActionButton(p, AppStrings.Get("ingest.title"), p.MutedInk, () => NavigateTo(TabIngestReview)));
        row.Children.Add(BuildActionButton(p, AppStrings.Get("cook.title"), p.Moss, () => NavigateTo(TabCookPanel)));
        row.Children.Add(BuildActionButton(p, AppStrings.Get("edit.title"), p.Ochre, () => NavigateTo(TabCourseEdit)));
        row.Children.Add(BuildActionButton(p, AppStrings.Get("nav.mistakes"), p.Cinnabar, () => NavigateTo(TabMistakes)));
        row.Children.Add(BuildActionButton(p, AppStrings.Get("nav.stats"), p.Indigo, () => NavigateTo(TabStats)));
        row.Children.Add(BuildActionButton(p, AppStrings.Get("nav.share"), p.MutedInk, () => NavigateTo(TabShare)));
        row.Children.Add(BuildActionButton(p, AppStrings.Get("nav.phase3"), p.Indigo, () => NavigateTo(TabPhase3)));
        wrap.Children.Add(row);
        return wrap;
    }

    private Node BuildIngestReview(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        var state = IngestState ?? new IngestReviewState([]);
        return new IngestReviewView
        {
            ReviewState = state,
            Palette = p,
            Layout = layout,
            OnStateChanged = () => _workflowVersion.Value++,
            OnProceedToOutline = () => _activeTab.Value = TabOutline,
            OnReOcrPage = (srcId, pageNo) => _statusBanner.Value = AppStrings.Format("main.reocr_queued", srcId, pageNo)
        };
    }

    private Node BuildNewCourseOrOutline(ThemePalette p, AdaptiveLayoutProfile layout, bool includeOutline)
    {
        _ = _workflowVersion.Value;
        return new NewCourseAndOutlineView
        {
            Palette = p,
            Layout = layout,
            ScaleTier = _scaleTier.Value,
            TopicSeedMode = _topicSeedMode.Value,
            Outline = includeOutline ? _editableOutline : null,
            InputPricePerMillion = _runtime?.LlmConfig.InputPricePerMillion,
            OutputPricePerMillion = _runtime?.LlmConfig.OutputPricePerMillion,
            OnSelectScale = tier => _scaleTier.Value = tier,
            OnToggleSeedMode = seed => _topicSeedMode.Value = seed,
            OnCapturePhoto = () => RunUiAction(CapturePhotoForCourseAsync),
            OnProceedToReview = () => NavigateTo(TabIngestReview),
            OnAdjustTopicWeight = (topicId, delta) =>
            {
                if (_editableOutline is null) return;
                var topics = _editableOutline.Topics.Select(t =>
                    t.Id == topicId ? t with { Weight = Math.Clamp(t.Weight + delta, 1, 10) } : t).ToList();
                _editableOutline = _editableOutline with { Topics = topics };
                _workflowVersion.Value++;
            },
            OnApproveOutlineAndCook = () => _activeTab.Value = TabCookPanel
        };
    }

    private Node BuildCookPanel(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        var state = CookState ?? new CookPanelState();
        return new CookMonitorView
        {
            PanelState = state,
            Palette = p,
            Layout = layout,
            OnLearnTopicNow = topicId =>
            {
                if (state.CanOpenTopicForEarlyStudy(topicId))
                {
                    _statusBanner.Value = AppStrings.Format("main.opened_ready_topic", topicId);
                    OnOpenReadyTopic?.Invoke(topicId);
                }
            },
            OnPause = () => { state.IsPaused = true; state.PauseReason = AppStrings.Get("cook.pause"); _workflowVersion.Value++; },
            OnResume = () => { state.IsPaused = false; state.PauseReason = null; _workflowVersion.Value++; },
            OnCancel = () => { state.IsRunning = false; state.IsPaused = true; _workflowVersion.Value++; },
            OnChangeConcurrency = c => { state.MaxWriteConcurrency = c; _workflowVersion.Value++; },
            OnResolvePending = id => { state.ResolvePendingItem(id); _workflowVersion.Value++; }
        };
    }

    private Node BuildStudy(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        if (StudyState is null)
        {
            return BuildEmptyCard(p, AppStrings.Get("courses.empty_title"), AppStrings.Get("courses.empty_desc"), AppStrings.Get("today.open_sample"), TriggerCopySample);
        }

        return new StudyView
        {
            State = StudyState,
            Palette = p,
            Layout = layout,
            EmbeddedTutorState = TutorState,
            ShowTutorSidebar = _studyTutorSidebarOpen,
            OnOpenSideQuestion = excerpt =>
            {
                _studyTutorSidebarOpen = true;
                if (TutorState is not null)
                {
                    TutorState.SideQuestionExcerpt = excerpt;
                    TutorState.PanelMode = TutorPanelMode.SideQuestion;
                    _workflowVersion.Value++;
                }
            },
            OnReadAloudStep = () => RunUiAction(ReadAloudCurrentStepAsync),
            OnStateChanged = () => _workflowVersion.Value++
        };
    }

    private Node BuildReview(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        if (ReviewState is null)
        {
            return BuildEmptyCard(p, AppStrings.Get("review.empty_title"), AppStrings.Get("review.empty_desc"), AppStrings.Get("nav.courses"), () => _activeTab.Value = TabCourses);
        }

        return new ReviewView
        {
            State = ReviewState,
            Palette = p,
            Layout = layout,
            OnRate = r => { ReviewState.RateCurrent(r, DateTimeOffset.UtcNow); _workflowVersion.Value++; },
            OnUndo = () => { ReviewState.UndoLast(DateTimeOffset.UtcNow); _workflowVersion.Value++; },
            OnFreeReview = () => { ReviewState.StartFreeReview(10); _workflowVersion.Value++; },
            OnStateChanged = () => _workflowVersion.Value++
        };
    }

    private Node BuildExam(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        return new ExamView
        {
            Session = ExamState,
            Palette = p,
            Layout = layout,
            OnStartSampleExam = TriggerCopySample,
            OnSubmitExam = () =>
            {
                if (ExamState is not null && _runtime is not null)
                {
                    ExamState.Submit(_runtime.Grading);
                    _workflowVersion.Value++;
                }
            },
            OnPracticeWeakTopics = () => _activeTab.Value = TabCourses
        };
    }

    private Node BuildTutor(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        _ = _workflowVersion.Value;
        if (TutorState is null)
        {
            return BuildEmptyCard(p, AppStrings.Get("tutor.phase2_title"), AppStrings.Get("tutor.phase2_desc"), AppStrings.Get("nav.courses"), () => _activeTab.Value = TabCourses);
        }

        return new TutorView
        {
            State = TutorState,
            Palette = p,
            Layout = layout,
            OnStateChanged = () => _workflowVersion.Value++
        };
    }

    private Node BuildTodayView(ThemePalette p, AdaptiveLayoutProfile layout, SpringSpec spring)
    {
        if (TodayPlan is not null)
        {
            return new TodayPlanView { Plan = TodayPlan, Palette = p, Layout = layout, OnOpenSampleCourse = TriggerCopySample };
        }
        var modeText = SoftwareMode ? AppStrings.Get("main.render_software") : AppStrings.Get("main.render_gpu");
        var sampleText = _sampleCourseReady.Value ? AppStrings.Get("courses.sample_ready") : AppStrings.Get("today.empty_desc");

        var card = BuildEmptyCard(
            p,
            AppStrings.Get("today.empty_title"),
            sampleText,
            AppStrings.Get("today.open_sample"),
            TriggerCopySample);

        var info = new Div
        {
            Style = $"padding: 16px 20px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 6px;",
            Children =
            {
                new Text(AppStrings.Get("app.tagline")) { Style = $"font-size: 14px; color: {p.Ink};" },
                new Text(AppStrings.Format("main.runtime_info", modeText, $"{spring.Stiffness:F1}", p.ModeId)) { Style = $"font-size: 12px; color: {p.MutedInk};" }
            }
        };

        var root = new Div { Style = "display: flex; flex-direction: column; gap: 16px;" };
        root.Children.Add(card);
        root.Children.Add(info);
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

        var panel = new Div
        {
            Style = $"padding: {layout.CardPaddingPx}px; border-radius: 12px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: {layout.SectionGapPx}px;",
            Children =
            {
                new Text(AppStrings.Get("onboarding.title")) { Style = $"font-size: {layout.HeadingFontSizePx}px; font-weight: 700; color: {p.Ink};" },
                new Text(AppStrings.Format("main.onboarding_step_progress", stepTitle, step)) { Style = $"font-size: 16px; font-weight: 600; color: {p.Indigo};" },
                new Text(stepDetail) { Style = $"font-size: 14px; color: {p.MutedInk};" }
            }
        };

        if (step == 3)
        {
            panel.Children.Add(BuildActionButton(p, AppStrings.Get("onboarding.probe_mic"), p.Indigo, ProbeMicrophone));
        }
        else if (step == 4)
        {
            panel.Children.Add(BuildActionButton(p, AppStrings.Get("onboarding.copy_sample"), p.Moss, TriggerCopySample));
        }

        var controls = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 10px; margin-top: 8px;" };
        if (step > 1)
        {
            controls.Children.Add(BuildActionButton(p, AppStrings.Get("onboarding.prev"), p.MutedInk, () => _onboardingStep.Value = step - 1));
        }

        if (step < 5)
        {
            controls.Children.Add(BuildActionButton(p, AppStrings.Get("onboarding.next"), p.Indigo, () => _onboardingStep.Value = step + 1));
        }
        else
        {
            controls.Children.Add(BuildActionButton(p, AppStrings.Get("onboarding.finish"), p.Moss, () => _activeTab.Value = TabToday));
        }

        panel.Children.Add(controls);
        return panel;
    }

    private Node BuildSettingsView(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var urlPreview = _runtime?.PreviewLlmRequestUri() ?? "https://api.deepseek.com/v1/chat/completions";
        var sections = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx}px;" };
        sections.Children.Add(new Text(AppStrings.Get("settings.title")) { Style = $"font-size: {layout.HeadingFontSizePx}px; font-weight: 700; color: {p.Ink};" });

        // 1. 文本模型（五协议）
        var protoRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        foreach (var proto in new[] { "chat_completions", "responses", "anthropic_messages", "google_interactions", "google_generate_content" })
        {
            var isCur = _selectedProtocol.Value == proto;
            protoRow.Children.Add(new Div
            {
                Style = $"padding: 4px 10px; border-radius: 6px; cursor: pointer; background-color: {(isCur ? p.Indigo : p.Paper)}; border: 1px solid {p.Border};",
                OnClick = _ => _selectedProtocol.Value = proto,
                Children = { new Text(proto) { Style = $"font-size: 12px; color: {(isCur ? p.Card : p.Ink)};" } }
            });
        }

        sections.Children.Add(BuildSettingsCard(p, AppStrings.Get("settings.section.llm"),
            new Text($"{AppStrings.Get("settings.preview_url")}：{urlPreview}") { Style = $"font-size: 12px; color: {p.MutedInk};" },
            protoRow,
            BuildActionButton(p, AppStrings.Get("settings.probe_tools"), p.Indigo, () => _statusBanner.Value = AppStrings.Get("main.probe_tools_offline"))));

        // 2. 检索与重排 / OCR / 口述
        sections.Children.Add(BuildSettingsCard(p, AppStrings.Get("settings.section.retrieval"),
            new Text(AppStrings.Get("main.retrieval_baseline_note")) { Style = $"font-size: 13px; color: {p.MutedInk};" }));

        sections.Children.Add(BuildSettingsCard(p, AppStrings.Get("settings.section.ocr"),
            new Text(AppStrings.Get("main.ocr_baseline_note")) { Style = $"font-size: 13px; color: {p.MutedInk};" }));

        var speechProbeMsg = _runtime?.Dictation.StatusMessage ?? AppStrings.Get("mic.hold_hint");
        sections.Children.Add(BuildSettingsCard(p, AppStrings.Get("settings.section.speech"),
            new Text(speechProbeMsg) { Style = $"font-size: 13px; color: {p.MutedInk};" },
            BuildActionButton(p, AppStrings.Get("onboarding.probe_mic"), p.Indigo, ProbeMicrophone)));

        // 3. 外观、语言与动效 + 示例课恢复
        var appearRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        appearRow.Children.Add(BuildActionButton(p, AppStrings.Get("nav.theme.warm"), p.Indigo, () => SetTheme("warm_paper")));
        appearRow.Children.Add(BuildActionButton(p, AppStrings.Get("nav.theme.pine"), p.Indigo, () => SetTheme("pine_ink")));
        appearRow.Children.Add(BuildActionButton(p, $"{AppStrings.Get("settings.motion")}: {_motionLevel.Value}", p.MutedInk, CycleMotionLevel));
        var langRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        var currentLang = _language.Value;
        langRow.Children.Add(BuildActionButton(
            p,
            AppStrings.Get("settings.language.system"),
            currentLang == LearnFast.Contracts.LearnFastDomainConstants.UiLocales.System ? p.Indigo : p.MutedInk,
            () => SetLanguage(LearnFast.Contracts.LearnFastDomainConstants.UiLocales.System)));
        foreach (var opt in AppStrings.SupportedLanguages)
        {
            var code = opt.Code;
            langRow.Children.Add(BuildActionButton(
                p,
                opt.NativeLabel,
                string.Equals(currentLang, code, StringComparison.OrdinalIgnoreCase) ? p.Indigo : p.MutedInk,
                () => SetLanguage(code)));
        }

        sections.Children.Add(BuildSettingsCard(p, AppStrings.Get("settings.section.appearance"),
            appearRow,
            new Text(AppStrings.Get("settings.section.language")) { Style = $"font-size: 13px; color: {p.MutedInk};" },
            langRow));

        sections.Children.Add(BuildSettingsCard(p, AppStrings.Get("settings.section.data"),
            new Text(AppStrings.Format("main.data_dir_label", _runtime?.DataDirectory ?? AppStrings.Get("common.default_location"))) { Style = $"font-size: 12px; color: {p.MutedInk};" },
            BuildActionButton(p, AppStrings.Get("settings.restore_sample"), p.Moss, TriggerCopySample)));

        return sections;
    }

    private static Node BuildSettingsCard(ThemePalette p, string title, params Node[] contents)
    {
        var card = new Div
        {
            Style = $"padding: 16px 20px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 10px;",
            Children = { new Text(title) { Style = $"font-size: 15px; font-weight: 600; color: {p.Ink};" } }
        };

        foreach (var node in contents)
        {
            card.Children.Add(node);
        }

        return card;
    }

    private static Node BuildEmptyCard(ThemePalette p, string title, string desc, string ctaLabel, Action onCta) => new Div
    {
        Style = $"padding: 28px; border-radius: 12px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 12px;",
        Children =
        {
            new Text(title) { Style = $"font-size: 20px; font-weight: 600; color: {p.Ink};" },
            new Text(desc) { Style = $"font-size: 14px; color: {p.MutedInk};" },
            BuildActionButton(p, ctaLabel, p.Indigo, onCta)
        }
    };

    private static Node BuildActionButton(ThemePalette p, string label, string bgHex, Action onClick) => new Div
    {
        Style = $"padding: 8px 16px; border-radius: 8px; background-color: {bgHex}; color: {p.Card}; cursor: pointer; align-self: flex-start;",
        OnClick = _ => onClick(),
        Children = { new Text(label) { Style = $"font-size: 13px; color: {p.Card};" } }
    };

    private Node BuildStatusFooter(ThemePalette p) =>
        string.IsNullOrWhiteSpace(_statusBanner.Value)
            ? new Div()
            : new Div
            {
                Style = $"padding: 10px 14px; border-radius: 8px; background-color: {p.Card}; border: 1px solid {p.Indigo};",
                Children = { new Text(_statusBanner.Value) { Style = $"font-size: 13px; color: {p.Ink};" } }
            };

    private void ToggleTheme() => SetTheme(_themeMode.Value == "pine_ink" ? "warm_paper" : "pine_ink");

    private void SetTheme(string mode)
    {
        _themeMode.Value = mode;
        if (_runtime is not null)
        {
            RunBackgroundSave(() => _runtime.SaveThemeAsync(_runtime.Theme with { Mode = mode }));
        }
    }

    private void SetLanguage(string languageTag)
    {
        _language.Value = languageTag;
        AppStrings.SetCulture(languageTag);
        _workflowVersion.Value++;
        if (_runtime is not null)
        {
            RunBackgroundSave(() => _runtime.SaveThemeAsync(_runtime.Theme with { Language = languageTag }));
        }
    }

    private void CycleMotionLevel()
    {
        var next = _motionLevel.Value switch
        {
            "system" => "full",
            "full" => "reduced",
            "reduced" => "off",
            _ => "system"
        };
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

        var result = _runtime.Dictation.RefreshAvailability();
        _micVersion.Value++;
        _statusBanner.Value = _runtime.Dictation.StatusMessage;
        RunBackgroundSave(() => _runtime.SaveOnboardingAsync(_runtime.Onboarding with { MicChecked = true, MicAvailable = result.IsAvailable }));
    }

    private void UndoDictation()
    {
        if (_runtime?.Dictation.UndoLastCorrection() is not null)
        {
            _micVersion.Value++;
            _statusBanner.Value = _runtime.Dictation.StatusMessage;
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
            var manifest = await _runtime.EnsureOrRestoreSampleCourseAsync();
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
