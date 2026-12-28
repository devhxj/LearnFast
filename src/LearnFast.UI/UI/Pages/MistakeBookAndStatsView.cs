using AwAUI.UI;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>错题本视图（二期 M2.3）：单层细线列表、语义到期徽章与对齐重练入口。</summary>
public sealed partial class MistakeBookView : Component
{
    public required IReadOnlyList<MistakeBookViewItemPayload> Mistakes { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public string? TopicFilter { get; init; }
    public IReadOnlyList<LearnFast.Contracts.Course.TopicSummaryPayload> Topics { get; init; } = [];
    public Action<string>? OnRetryExercise { get; init; }
    public Action? OnRetryDue { get; init; }
    public Action<string?>? OnChangeTopicFilter { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };
        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("mistakes.title"), leadingIcon: UiIconKind.Puzzle, iconTone: UiTone.Danger));

        var visible = string.IsNullOrWhiteSpace(TopicFilter)
            ? Mistakes
            : Mistakes.Where(m => string.Equals(m.TopicId, TopicFilter, StringComparison.Ordinal)).ToList();
        var names = Topics.ToDictionary(t => t.Id, t => t.Title, StringComparer.Ordinal);
        var filters = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
        if (OnChangeTopicFilter is not null && (Mistakes.Count > 0 || TopicFilter is not null))
        {
            filters.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("mistakes.all"),
                TopicFilter is null ? UiButtonVariant.Primary : UiButtonVariant.Secondary, () => OnChangeTopicFilter(null), compact: true));
            foreach (var topic in Mistakes.Select(m => m.TopicId).Distinct(StringComparer.Ordinal))
                filters.Children.Add(UiPrimitives.Button(p, layout, names.GetValueOrDefault(topic, topic),
                    TopicFilter == topic ? UiButtonVariant.Primary : UiButtonVariant.Secondary, () => OnChangeTopicFilter(topic), compact: true));
        }
        if (OnRetryDue is not null && visible.Any(m => m.IsDue))
            filters.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("mistakes.retry_due"), UiButtonVariant.Success, OnRetryDue));
        if (filters.Children.Count > 0) root.Children.Add(filters);

        if (visible.Count == 0)
        {
            root.Children.Add(UiPrimitives.SectionCard(
                p,
                layout,
                children: [new Text(AppStrings.Get("mistakes.empty")) { Style = $"font-size: 14px; color: {p.MutedInk};" }]));
            return root;
        }

        var rows = visible.Select<MistakeBookViewItemPayload, Node>(item =>
            UiPrimitives.AlignedRow(
                p,
                layout,
                UiPrimitives.CleanInlineMarkdown(item.PromptPreview),
                AppStrings.Format("mistakes.entry_meta", names.GetValueOrDefault(item.TopicId, item.TopicId), item.StageIndex + 1, item.IntervalDays, item.WrongCount),
                new Div
                {
                    Style = "display: flex; flex-direction: row; align-items: center; gap: 8px; flex-shrink: 0;",
                    Children =
                    {
                        UiPrimitives.Badge(p, $"{item.StageIndex + 1}/5", item.IsDue ? UiTone.Danger : UiTone.Info),
                        UiPrimitives.Button(p, layout, AppStrings.Get("mistakes.retry"), UiButtonVariant.Primary, () => OnRetryExercise?.Invoke(item.ExerciseId), compact: true, icon: UiIconKind.Play)
                    }
                })).ToList();

        root.Children.Add(UiPrimitives.HairlineList(p, rows));
        return root;
    }
}

/// <summary>学习统计视图（套色版画成长榜）：四列顶部色带图标指标 + 金星掌握度条 + 整齐打卡花田。</summary>
public sealed partial class LearningStatsView : Component
{
    public required LearningStatsPayload Stats { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };
        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("stats.title"), leadingIcon: UiIconKind.BarChart, iconTone: UiTone.Info));

        // 指标总览行（4 列等宽带彩色版画图标）
        root.Children.Add(UiPrimitives.MetricGrid(p, layout,
        [
            new(AppStrings.Get("stats.total_time"), AppStrings.Format("stats.minutes_fmt", Stats.TotalStudySeconds / 60), UiTone.Info, Icon: UiIconKind.Clock),
            new(AppStrings.Get("stats.streak"), AppStrings.Format("stats.days_fmt", Stats.CurrentStreakDays), UiTone.Warning, Icon: UiIconKind.Flame),
            new(AppStrings.Get("stats.accuracy"), $"{Stats.AccuracyRatio * 100:F0}%", UiTone.Success, Icon: UiIconKind.Target),
            new(AppStrings.Get("stats.due_mistakes"), $"{Stats.DueMistakes} / {Stats.TotalMistakes}", Stats.DueMistakes > 0 ? UiTone.Danger : UiTone.Success, Icon: UiIconKind.Puzzle)
        ]));

        // 分主题掌握度（金星等级 + 中文状态徽章 + 圆润进度条）
        var topicRows = Stats.TopicStats.Select<TopicMasteryStatPayload, Node>(t =>
        {
            var tone = t.MeanMastery >= 0.8 ? UiTone.Success : t.MeanMastery >= 0.6 ? UiTone.Warning : UiTone.Danger;
            var fill = t.MeanMastery >= 0.8 ? p.Moss : t.MeanMastery >= 0.6 ? p.Ochre : p.Cinnabar;
            var stars = Math.Clamp((int)Math.Round(t.MeanMastery * 5.0), 1, 5);
            return new Div
            {
                Class = "lf-interactive-row",
                Style = "padding: 15px 20px; display: flex; flex-direction: column; gap: 8px; width: 100%; box-sizing: border-box;",
                Children =
                {
                    new Div
                    {
                        Style = "display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 8px;",
                        Children =
                        {
                            new Text(t.Title) { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" },
                            new Div
                            {
                                Style = "display: flex; flex-direction: row; align-items: center; gap: 8px;",
                                Children =
                                {
                                    WatercolorIllustrations.StarRow(p, stars, 5, starSizePx: 14),
                                    UiPrimitives.Badge(p, $"{t.MeanMastery * 100:F0}% · {UiPrimitives.LocalizeStatus(t.Level)}", tone)
                                }
                            }
                        }
                    },
                    UiPrimitives.ProgressBar(p, t.MeanMastery, fill, heightPx: 6)
                }
            };
        }).ToList();

        root.Children.Add(UiPrimitives.SectionListCard(
            p,
            layout,
            title: AppStrings.Get("stats.topic_mastery_heading"),
            subtitle: null,
            headerRight: null,
            rows: topicRows));

        // 连续学习打卡热力图（朝气套色块，清晰有序）
        var grid = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 6px;" };
        foreach (var d in Stats.HeatmapDays)
        {
            var bg = d.IntensityLevel switch
            {
                0 => p.SurfaceSubtle,
                1 => p.OchreTint,
                2 => p.IndigoTint,
                3 => p.MossTint,
                _ => p.Moss
            };
            var border = d.IntensityLevel switch
            {
                1 => p.Ochre,
                2 => p.Indigo,
                >= 3 => p.Moss,
                _ => p.Border
            };
            grid.Children.Add(new Div
            {
                Class = "lf-pill-chip",
                Style = $"width: 20px; height: 20px; border-radius: 6px; background-color: {bg}; border: 1px solid {UiPrimitives.SoftHexBorder(border, 0.42)}; box-sizing: border-box;"
            });
        }

        root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Format("stats.heatmap_heading", Stats.HeatmapDays.Count), children: [grid]));
        return root;
    }
}
