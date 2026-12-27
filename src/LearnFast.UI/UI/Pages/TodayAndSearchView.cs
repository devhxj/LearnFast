using AwA.Arc;
using AwAUI.UI;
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
public sealed class TodayPlanView : Component
{
    public required DailyPlanPayload Plan { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public ArcMotionLevel MotionLevel { get; init; } = ArcMotionLevel.Full;
    public LearningStatsPayload? Stats { get; init; }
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

        var progressRatio = Plan.BudgetMinutes > 0 ? Math.Clamp((double)Plan.PlannedMinutes / Plan.BudgetMinutes, 0.0, 1.0) : 0.0;
        var pctLabel = $"{progressRatio * 100:F0}%";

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
                UiPrimitives.Button(p, layout, AppStrings.Get("today.continue_cta"), UiButtonVariant.Success, () => OnNavigate?.Invoke(MainPage.TabStudy), icon: UiIconKind.Play)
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
            new(AppStrings.Get("today.budget_label"), AppStrings.Format("today.minutes_short", Plan.BudgetMinutes), UiTone.Info, Icon: UiIconKind.Clock),
            new(AppStrings.Get("stats.streak"), AppStrings.Format("stats.days_fmt", Stats?.CurrentStreakDays ?? 1), UiTone.Warning, Icon: UiIconKind.Flame),
            Stats is not null
                ? new(AppStrings.Get("stats.accuracy"), $"{Stats.AccuracyRatio * 100:F0}%", UiTone.Success, Icon: UiIconKind.Target)
                : new(AppStrings.Get("today.planned_label"), AppStrings.Format("today.minutes_short", Plan.PlannedMinutes), UiTone.Success, Icon: UiIconKind.Target),
            new(AppStrings.Get("today.task_count_label"), Plan.Items.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), UiTone.Danger, Icon: UiIconKind.Star)
        };
        root.Children.Add(UiPrimitives.MetricGrid(p, layout, metricItems));

        // 3. 主体双栏：左侧轻透宣纸闯关长卷，右侧绘本课程薄纱与去框化 2×2 水墨快捷索引
        var useTwoCol = layout.UseTwoColumnStudySidebar;
        var split = new Div
        {
            Style = $"display: flex; flex-direction: {(useTwoCol ? "row" : "column")}; align-items: flex-start; gap: 24px; width: 100%;"
        };

        var leftCol = new Div { Style = "flex: 1; min-width: 0; width: 100%; display: flex; flex-direction: column; gap: 10px;" };
        leftCol.Children.Add(BuildSectionHeading(p, AppStrings.Get("today.adventure_title"), UiIconKind.Sprout, p.Moss));

        if (Plan.Items.Count == 0)
        {
            leftCol.Children.Add(UiPrimitives.EmptyPanel(
                p,
                layout,
                AppStrings.Get("today.empty_title"),
                AppStrings.Get("today.empty_desc"),
                AppStrings.Get("today.open_sample"),
                () => OnOpenSampleCourse?.Invoke()));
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
                leftInfo.Children.Add(new Text(item.Title)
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
            Style = $"border-radius: {UiDesignTokens.RadiusLg + 6}px; background-color: {p.CardGlass}; backdrop-filter: blur(12px); border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: column; overflow: hidden; box-sizing: border-box;"
        };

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
                            Child = WatercolorIllustrations.CourseCoverArt(p, sizePx: 74)
                        },
                        new Div
                        {
                            Style = "display: flex; flex-direction: column; gap: 6px; flex: 1; min-width: 0;",
                            Children =
                            {
                                new Text(AppStrings.Get("courses.sample_ready"))
                                {
                                    Style = $"font-size: 15px; font-weight: 700; color: {p.Ink}; line-height: 1.3;"
                                },
                                WatercolorIllustrations.StarRow(p, filledCount: 4, totalCount: 5, starSizePx: 14),
                                UiPrimitives.ProgressBar(p, progressRatio, p.Moss, heightPx: 6)
                            }
                        }
                    }
                },
                UiPrimitives.Button(p, layout, AppStrings.Get("today.open_sample"), UiButtonVariant.Primary, () => OnOpenSampleCourse?.Invoke(), fullWidth: true, icon: UiIconKind.Book)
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

public sealed class GlobalSearchView : Component
{
    public required IReadOnlyList<RetrievalHit> Hits { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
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
            Value = QueryText,
            Placeholder = AppStrings.Get("search.placeholder"),
            Style = $"flex: 1; height: {UiDesignTokens.InputHeight(layout)}px; padding: 0 16px; border-radius: 999px; background-color: {p.CardGlass}; backdrop-filter: blur(10px); color: {p.Ink}; border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; font-size: 14px; box-sizing: border-box;",
            OnInput = ev => { QueryText = ev.Value ?? string.Empty; OnQueryChanged?.Invoke(QueryText); },
            OnSubmit = ev => OnSearchSubmit?.Invoke(ev.Value ?? QueryText)
        });
        searchBar.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("today.start_item"), UiButtonVariant.Primary, () => OnSearchSubmit?.Invoke(QueryText), icon: UiIconKind.Search));
        root.Children.Add(searchBar);

        if (Hits.Count == 0)
        {
            root.Children.Add(UiPrimitives.SectionCard(
                p,
                layout,
                children: [new Text(AppStrings.Get("search.empty")) { Style = $"font-size: 14px; color: {p.MutedInk};" }]));
            return root;
        }

        var rows = Hits.Select<RetrievalHit, Node>(h => new Div
        {
            Class = "lf-interactive-row",
            Style = $"padding: {(layout.IsCompactPhone ? "13px 15px" : "15px 20px")}; display: flex; flex-direction: column; gap: 6px;",
            Children =
            {
                new Div
                {
                    Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 8px;",
                    Children =
                    {
                        UiPrimitives.Badge(p, AppStrings.Format("study.source_label", h.SourceId, h.Locator.Page ?? h.Locator.Slide ?? 1), UiTone.Info),
                        new Text(h.HeadingPath) { Style = $"font-size: 12px; font-weight: 500; color: {p.MutedInk};" }
                    }
                },
                new Text(UiPrimitives.CleanInlineMarkdown(h.Text)) { Style = $"font-size: 14px; color: {p.Ink}; line-height: 1.55;" }
            }
        }).ToList();

        root.Children.Add(UiPrimitives.HairlineList(p, rows));
        return root;
    }
}
