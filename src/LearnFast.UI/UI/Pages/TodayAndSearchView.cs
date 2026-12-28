using AwA.Arc;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 今日计划与全局搜索视图（画中浮墨 · 无框诗卷排版）：
/// 打破传统多盒子仪表盘，让欢迎语、学习时长胶囊与进度圆环直接舒展于水印木刻的晴空留白之上；
/// 下方以通栏水墨细线指标带 + 轻透宣纸闯关长卷 + 无框水墨索引格与底层白桦湖光有机融为一体。
/// </summary>
public sealed partial class TodayPlanView : Component
{
    public required DailyPlanPayload Plan { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public ArcMotionLevel MotionLevel { get; init; } = ArcMotionLevel.Full;
    public StudyPageState? Study { get; init; }
    public PagePreviewPixels? Cover { get; init; }
    public bool SampleCourseReady { get; init; }
    public Action<int>? OnChangeBudget { get; init; }
    public Action<DailyPlanItemPayload, string>? OnOpenItem { get; init; }
    public Action? OnOpenSampleCourse { get; init; }
    public Action<string>? OnNavigate { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {(layout.IsCompactPhone ? 18 : 26)}px; width: 100%;" };

        // 1. 无框晴空欢迎层：直接漂浮在水印木刻的大片天空留白中（零外框、零割裂！）
        var budgetItems = new[] { 15, 30, 45, 60 }
            .Select(mins => new UiSegmentItem($"{mins}m", Plan.BudgetMinutes == mins, () => OnChangeBudget?.Invoke(mins)))
            .ToList();

        var progressRatio = Plan.BudgetMinutes > 0 ? Math.Clamp(Plan.Study.SecondsToday / (60.0 * Plan.BudgetMinutes), 0.0, 1.0) : 0.0;
        var pctLabel = $"{Math.Floor(progressRatio * 100)}%";

        var heroLeft = new Div
        {
            Style = $"display: flex; flex-direction: {(layout.IsCompactPhone ? "column" : "row")}; align-items: {(layout.IsCompactPhone ? "flex-start" : "center")}; gap: {(layout.IsCompactPhone ? 12 : 22)}px; flex: 1; min-width: 0;",
            Children =
            {
                new ArcLivingFloat
                {
                    MotionLevel = MotionLevel,
                    Mode = LivingFloatMode.GentleBob,
                    AmplitudePx = 3.2f,
                    PeriodSeconds = 5.4,
                    Child = WatercolorIllustrations.MorningSunBookArt(p, layout.IsCompactPhone ? 112 : 148, layout.IsCompactPhone ? 74 : 98)
                },
                new Div
                {
                    Style = "display: flex; flex-direction: column; gap: 12px; flex: 1; min-width: 0; width: 100%;",
                    Children =
                    {
                        new Text(AppStrings.Format("today.welcome_greeting", Plan.BudgetMinutes))
                        {
                            Style = $"font-size: {(layout.IsCompactPhone ? 20 : 26)}px; font-weight: 700; color: {p.Ink}; line-height: 1.25; letter-spacing: 0.3px;"
                        },
                        UiPrimitives.SegmentedControl(p, layout, budgetItems, stretch: layout.IsCompactPhone)
                    }
                }
            }
        };

        var heroRight = new Div
        {
            Style = $"display: flex; flex-direction: row; align-items: center; gap: 16px; flex-shrink: 0;{(layout.IsCompactPhone ? " width: 100%; justify-content: space-between;" : string.Empty)}",
            Children =
            {
                WatercolorIllustrations.ProgressRing(p, progressRatio, p.Moss, pctLabel, sizePx: layout.IsCompactPhone ? 58 : 68),
                UiPrimitives.Button(p, layout, AppStrings.Get(Study is null ? "nav.courses" : "today.continue_cta"),
                    UiButtonVariant.Success, () => OnNavigate?.Invoke(Study is null ? MainPage.TabCourses : MainPage.TabStudy),
                    icon: Study is null ? UiIconKind.Book : UiIconKind.Play)
            }
        };

        root.Children.Add(new Div
        {
            Style = $"padding: {(layout.IsCompactPhone ? "8px 4px" : "14px 6px 8px 6px")}; display: flex; flex-direction: {(layout.IsCompactPhone ? "column" : "row")}; align-items: {(layout.IsCompactPhone ? "stretch" : "center")}; justify-content: space-between; gap: 18px; width: 100%; box-sizing: border-box;",
            Children = { heroLeft, heroRight }
        });

        // 2. 通栏轻透水墨细线指标带（取代 4 个独立白框仪表盘卡片，让空气感与艺术画卷贯通全局）
        var metricItems = new List<UiMetricItem>
        {
            new(AppStrings.Get("today.studied"), AppStrings.Format("today.minutes_short", Plan.Study.SecondsToday / 60), UiTone.Info, Icon: UiIconKind.Clock),
            new(AppStrings.Get("stats.streak"), AppStrings.Format("stats.days_fmt", Plan.Study.CurrentStreakDays), UiTone.Warning, Icon: UiIconKind.Flame),
            Plan.Study.AccuracyRatio is { } accuracy
                ? new(AppStrings.Get("stats.accuracy"), $"{accuracy * 100:F0}%", UiTone.Success, Icon: UiIconKind.Target)
                : new(AppStrings.Get("today.planned_label"), AppStrings.Format("today.minutes_short", Plan.PlannedMinutes), UiTone.Success, Icon: UiIconKind.Target),
            new(AppStrings.Get("today.task_count_label"), Plan.Items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), UiTone.Danger, Icon: UiIconKind.Star)
        };
        root.Children.Add(UiPrimitives.MetricGrid(p, layout, metricItems));
        if (Plan.Exams.Count > 0)
        {
            var dates = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px; width:100%;" };
            foreach (var exam in Plan.Exams)
            {
                var date = exam.DaysLeft == 0 ? AppStrings.Format("today.exam_now", exam.Title)
                    : AppStrings.Format("today.exam_days", exam.Title, exam.DaysLeft);
                dates.Children.Add(UiPrimitives.Badge(p, $"{date} · {exam.LocalDate}", exam.DaysLeft <= 2 ? UiTone.Warning : UiTone.Info));
            }
            root.Children.Add(dates);
        }

        // 3. 主体双栏：左侧轻透宣纸闯关长卷，右侧绘本课程薄纱与去框化 2×2 水墨快捷索引
        var useTwoCol = layout.UseTwoColumnStudySidebar;
        var split = new Div
        {
            Style = $"display: flex; flex-direction: {(useTwoCol ? "row" : "column")}; align-items: flex-start; gap: 24px; width: 100%;"
        };

        var leftCol = new Div { Style = "flex: 1; min-width: 0; width: 100%; display: flex; flex-direction: column; gap: 10px;" };
        leftCol.Children.Add(BuildSectionHeading(p, AppStrings.Format("today.plan_heading", Plan.PlannedMinutes, Plan.BudgetMinutes), UiIconKind.Sprout, p.Moss));

        if (Plan.Items.Count == 0)
        {
            leftCol.Children.Add(Study is null
                ? UiPrimitives.EmptyPanel(p, layout, MotionLevel, AppStrings.Get("today.empty_title"), AppStrings.Get("today.empty_desc"),
                    AppStrings.Get("nav.new_course"), () => OnNavigate?.Invoke(MainPage.TabNewCourse))
                : UiPrimitives.EmptyPanel(p, layout, MotionLevel, AppStrings.Get("today.empty_title"), AppStrings.Get("today.no_due"),
                    AppStrings.Get("nav.review"), () => OnNavigate?.Invoke(MainPage.TabReview),
                    UiPrimitives.Button(p, layout, AppStrings.Get("nav.stats"), UiButtonVariant.Secondary, () => OnNavigate?.Invoke(MainPage.TabStats))));
        }
        else
        {
            var rows = new List<Node>(Plan.Items.Count);
            for (var i = 0; i < Plan.Items.Count; i++)
            {
                var item = Plan.Items[i];
                var (targetTab, kindIcon, tone) = item.Kind switch
                {
                    "review" => (MainPage.TabReview, UiIconKind.Star, UiTone.Warning),
                    "mock_exam" or "exam" => (MainPage.TabExam, UiIconKind.Trophy, UiTone.Danger),
                    "mistakes" => (MainPage.TabMistakes, UiIconKind.Puzzle, UiTone.Danger),
                    "practice" => (MainPage.TabStudy, UiIconKind.Sparkles, UiTone.Success),
                    _ => (MainPage.TabStudy, UiIconKind.Compass, UiTone.Info)
                };
                var (tintBg, accentBorder, fgColor) = UiPrimitives.ResolveToneSurface(p, tone);
                var idxLabel = (i + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture);

                void OpenItem()
                {
                    if (OnOpenItem is not null) OnOpenItem(item, targetTab);
                    else OnNavigate?.Invoke(targetTab);
                }
                var row = new Div
                {
                    // 开始按钮和任务说明各自可访问。整行点击只是同一动作的扩展命中区域。
                    Role = Role.Group,
                    Class = "lf-interactive-row",
                    Style = $"padding: {(layout.IsCompactPhone ? "13px 15px" : "16px 20px")}; display: flex; flex-direction: row; align-items: center; justify-content: space-between; gap: 12px; width: 100%; box-sizing: border-box; cursor: pointer;",
                    OnClick = _ => OpenItem()
                };

                var leftInfo = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 12px; flex: 1; min-width: 0;" };
                if (!layout.IsCompactPhone)
                {
                    leftInfo.Children.Add(WatercolorIllustrations.RedSealStamp(p, idxLabel, solid: false, sizePx: 28));
                }

                leftInfo.Children.Add(WatercolorIllustrations.IconBadge(kindIcon, tintBg, fgColor, accentBorder, boxSizePx: 38, iconSizePx: 20, borderHex: accentBorder));
                var title = item.Kind switch
                {
                    "review" or "mistakes" when item.Count is { } count => AppStrings.Format("today." + item.Kind, item.Title, count),
                    "diagnostic" or "mock_exam" or "formula_review" or "lesson" => AppStrings.Format("today." + item.Kind, item.Title),
                    _ => item.Title
                };
                leftInfo.Children.Add(new Text(title)
                {
                    Style = $"font-size: 14px; font-weight: 600; color: {p.Ink}; line-height: 1.35; flex: 1; min-width: 0;"
                });

                var rightMeta = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 10px; flex-shrink: 0;" };
                rightMeta.Children.Add(UiPrimitives.Badge(p, AppStrings.Format("today.minutes_short", item.EstimatedMinutes), UiTone.Neutral));
                rightMeta.Children.Add(UiPrimitives.Button(
                    p,
                    layout,
                    AppStrings.Get("today.start_item"),
                    UiButtonVariant.TintInfo,
                    OpenItem,
                    compact: true,
                    icon: UiIconKind.Play));

                row.Children.Add(leftInfo);
                row.Children.Add(rightMeta);
                rows.Add(row);
            }

            leftCol.Children.Add(UiPrimitives.HairlineList(p, rows));
        }

        split.Children.Add(leftCol);

        // 右栏：单一轻透宣纸课程薄纱 + 内部十字细线分隔的快捷索引（告别 4 个零碎小方块！）
        var rightCol = new Div
        {
            Style = $"{(useTwoCol ? "width: 344px; flex-shrink: 0;" : "width: 100%;")} display: flex; flex-direction: column; gap: 10px;"
        };
        rightCol.Children.Add(BuildSectionHeading(p, AppStrings.Get("today.my_courses_title"), UiIconKind.Book, p.Indigo));

        var courseFolio = new Div
        {
            Style = $"border-radius: {UiDesignTokens.RadiusLg + 6}px; background-color: {p.CardGlass}; {p.BackdropBlur(12)} border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: column; overflow: hidden; box-sizing: border-box;"
        };

        var details = new Div
        {
            Style = "display:flex; flex-direction:column; gap:6px; flex:1; min-width:0;",
            Children =
            {
                new Text(Study?.Manifest.Title ?? AppStrings.Get(SampleCourseReady ? "courses.sample_ready" : "courses.sample_title"))
                {
                    Style = $"font-size:15px; font-weight:700; color:{p.Ink}; line-height:1.3;"
                }
            }
        };
        // 右栏表示当前课节位置。计划用时属于跨课预算，只在页首展示。
        if (Study is { } study && study.Lesson.Steps.Count > 0)
        {
            var count = study.Lesson.Steps.Count;
            var position = study.CurrentStepIndex + 1;
            details.Children.Add(new Text(AppStrings.Format("study.step_progress", study.Lesson.Title, position, count))
                { Style = $"font-size:13px; color:{p.MutedInk};" });
            details.Children.Add(UiPrimitives.ProgressBar(p, (double)position / count, p.Moss, heightPx: 6));
        }
        else
            details.Children.Add(new Text(Study?.Lesson.Title ?? AppStrings.Get("courses.sample_desc"))
                { Style = $"font-size:13px; color:{p.MutedInk};" });

        var courseTop = new Div
        {
            Style = $"padding: 18px; border-bottom: 1px solid {p.DividerSoft}; display: flex; flex-direction: column; gap: 14px;",
            Children =
            {
                new Div
                {
                    Style = "display: flex; flex-direction: row; align-items: center; gap: 14px;",
                    Children =
                    {
                        new ArcLivingFloat
                        {
                            MotionLevel = MotionLevel,
                            Mode = LivingFloatMode.GentleBob,
                            AmplitudePx = 2.4f,
                            PeriodSeconds = 6.0,
                            PhaseOffset = 1.2,
                            Child = CourseArtworkView.Cover(p, Cover, 74)
                        },
                        details
                    }
                },
                UiPrimitives.Button(p, layout, AppStrings.Get(Study is null ? "today.open_sample" : "nav.courses"),
                    UiButtonVariant.Primary, () =>
                    {
                        if (Study is null) OnOpenSampleCourse?.Invoke();
                        else OnNavigate?.Invoke(MainPage.TabCourses);
                    }, fullWidth: true, icon: UiIconKind.Book)
            }
        };

        var quickIndex = new Div
        {
            Style = "display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); width: 100%; box-sizing: border-box;",
            Children =
            {
                BuildIndexCell(p, layout, AppStrings.Get("ingest.title"), UiIconKind.Camera, UiTone.Warning, isRightCol: false, isBottomRow: false, () => OnNavigate?.Invoke(MainPage.TabIngestReview)),
                BuildIndexCell(p, layout, AppStrings.Get("cook.title"), UiIconKind.WaveChart, UiTone.Success, isRightCol: true, isBottomRow: false, () => OnNavigate?.Invoke(MainPage.TabCookPanel)),
                BuildIndexCell(p, layout, AppStrings.Get("nav.mistakes"), UiIconKind.Puzzle, UiTone.Danger, isRightCol: false, isBottomRow: true, () => OnNavigate?.Invoke(MainPage.TabMistakes)),
                BuildIndexCell(p, layout, AppStrings.Get("nav.stats"), UiIconKind.BarChart, UiTone.Info, isRightCol: true, isBottomRow: true, () => OnNavigate?.Invoke(MainPage.TabStats))
            }
        };

        courseFolio.Children.Add(courseTop);
        courseFolio.Children.Add(quickIndex);
        rightCol.Children.Add(courseFolio);

        split.Children.Add(rightCol);
        root.Children.Add(split);
        return root;
    }

    private static Node BuildSectionHeading(ThemePalette p, string title, UiIconKind icon, string accentHex) => new Div
    {
        Style = "display: flex; flex-direction: row; align-items: center; gap: 7px; padding-left: 4px;",
        Children =
        {
            WatercolorIllustrations.Icon(icon, accentHex, accentHex, 18),
            new Text(title) { Style = $"font-size: {UiDesignTokens.FontSizeSection}px; font-weight: 700; color: {p.Ink}; letter-spacing: 0.2px;" }
        }
    };

    private static Node BuildIndexCell(ThemePalette p, AdaptiveLayoutProfile layout, string label, UiIconKind icon, UiTone tone, bool isRightCol, bool isBottomRow, Action onClick)
    {
        var (tintBg, accentBorder, fgColor) = UiPrimitives.ResolveToneSurface(p, tone);
        var leftRule = isRightCol ? $"border-left: 1px solid {p.DividerSoft};" : string.Empty;
        var topRule = isBottomRow ? $"border-top: 1px solid {p.DividerSoft};" : string.Empty;
        return new Div
        {
            Class = "lf-interactive-row",
            Style = $"min-height: {(layout.IsTouchLayout ? 56 : 52)}px; padding: 11px 13px; {leftRule} {topRule} cursor: pointer; display: flex; flex-direction: row; align-items: center; gap: 9px; box-sizing: border-box;",
            OnClick = _ => onClick(),
            Children =
            {
                WatercolorIllustrations.IconBadge(icon, tintBg, fgColor, accentBorder, boxSizePx: 30, iconSizePx: 16, borderHex: accentBorder),
                new Text(label) { Style = $"font-size: 13px; font-weight: 600; color: {p.Ink}; flex: 1; min-width: 0;" }
            }
        };
    }
}

public sealed partial class GlobalSearchView : Component
{
    public required IReadOnlyList<RetrievalHit> Hits { get; set; }
    public ISourcePageReader? SourceReader { get; init; }
    private RetrievalHit? _openHit;
    private readonly Ref<Element> _input = new();
    public int FocusRequest { get; set; }
    public IReadOnlyList<CourseContentMatch> Content { get; set; } = [];
    public int Skipped { get; set; }
    public bool Searching { get; set; }
    public bool HasSearched { get; set; }
    public Action<CourseContentMatch>? OnOpen { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public string QueryText { get; set; } = string.Empty;
    public Action<string>? OnQueryChanged { get; init; }
    public Action<string>? OnSearchSubmit { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx}px; width: 100%;" };
        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("search.title"), leadingIcon: UiIconKind.Search, iconTone: UiTone.Info));

        var searchBar = new Div
        {
            Style = "display: flex; flex-direction: row; align-items: center; gap: 10px; width: 100%;"
        };
        searchBar.Children.Add(new Input
        {
            Ref = _input, AriaLabel = AppStrings.Get("search.title"), Value = QueryText,
            Placeholder = AppStrings.Get("search.placeholder"),
            Style = $"flex: 1; height: {UiDesignTokens.InputHeight(layout)}px; padding: 0 16px; border-radius: 999px; background-color: {p.CardGlass}; {p.BackdropBlur(10)} color: {p.Ink}; border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; font-size: 14px; box-sizing: border-box;",
            OnInput = ev =>
            {
                _openHit = null;
                OnQueryChanged?.Invoke(ev.Value ?? string.Empty);
            },
            OnSubmit = ev => OnSearchSubmit?.Invoke(ev.Value ?? QueryText)
        });
        searchBar.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("nav.search"), UiButtonVariant.Primary, () => OnSearchSubmit?.Invoke(QueryText), icon: UiIconKind.Search));
        root.Children.Add(searchBar);

        // Ctrl+K 的请求只聚焦一次。异步结果或展开出处导致的重绘不抢占后续焦点。
        UseEffect(() =>
        {
            _input.Current?.Focus();
            return null;
        }, [FocusRequest]);
        if (Skipped > 0)
            root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Format("search.partial", Skipped), UiTone.Warning));
        if (Content.Count > 0)
        {
            var targets = new List<Node>();
            foreach (var match in Content)
            {
                var title = string.Join(" · ", new[] { match.CourseTitle, match.TopicTitle, match.LessonTitle }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
                if (match.StepIndex is { } step) title += AppStrings.Format("search.step", step + 1);
                var row = new Div
                {
                    Key = (match.CourseId, match.TopicId, match.LessonId, match.StepIndex),
                    AriaLabel = title,
                    Style = "padding:14px 18px; display:flex; flex-direction:column; gap:6px; cursor:pointer;",
                    OnClick = _ => OnOpen?.Invoke(match)
                };
                row.Children.Add(new Text(title) { Style = $"font-weight:600; color:{p.Indigo}; font-size:14px;" });
                if (match.Excerpt is not null)
                    row.Children.Add(new Text(UiPrimitives.CleanInlineMarkdown(match.Excerpt)) { Style = $"color:{p.Ink}; font-size:14px; line-height:1.5;" });
                targets.Add(row);
            }
            root.Children.Add(UiPrimitives.HairlineList(p, targets));
        }
        if (Content.Count == 0 && Hits.Count == 0)
        {
            root.Children.Add(UiPrimitives.SectionCard(
                p,
                layout,
                children: [new Text(AppStrings.Get(Searching ? "search.running" : HasSearched ? "search.empty" : "search.help")) { Style = $"font-size: 14px; color: {p.MutedInk};" }]));
            return root;
        }

        var rows = new List<Node>();
        if (Hits.Count == 0) return root;
        foreach (var hit in Hits)
        {
            var row = new Div
            {
                Key = (hit.CourseId, hit.ChunkId),
                Style = $"padding: {(layout.IsCompactPhone ? "13px 15px" : "15px 20px")}; display:flex; flex-direction:column; gap:8px;"
            };
            var label = SourceLabel.Format(hit.SourceId, hit.Locator);
            var header = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; align-items:center; gap:8px;" };
            header.Children.Add(hit.CourseId is null ? UiPrimitives.Badge(p, label, UiTone.Info)
                : UiPrimitives.Button(p, layout, label, UiButtonVariant.TintInfo, () =>
                {
                    _openHit = _openHit == hit ? null : hit;
                    Invalidate();
                }, compact: true));
            header.Children.Add(new Text(hit.HeadingPath) { Style = $"font-size:12px; font-weight:500; color:{p.MutedInk};" });
            row.Children.Add(header);
            if (hit.CourseId is { } courseId && hit == _openHit)
                row.Children.Add(new SourceCitationView
                {
                    Key = (courseId, hit.ChunkId), CourseId = courseId, Reader = SourceReader, Palette = p, Layout = layout,
                    Citation = new() { SourceId = hit.SourceId, Locator = hit.Locator, Quote = hit.Text },
                    OnClose = () => { _openHit = null; Invalidate(); }
                });
            else row.Children.Add(new Text(UiPrimitives.CleanInlineMarkdown(hit.Text))
                { Style = $"font-size:14px; color:{p.Ink}; line-height:1.55;" });
            rows.Add(row);
        }

        root.Children.Add(UiPrimitives.HairlineList(p, rows));
        return root;
    }
}
