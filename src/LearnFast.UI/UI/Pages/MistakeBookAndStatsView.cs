using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>错题本视图（二期 M2.3）：按 1/3/7/16/35 天阶段展示到期错题、错次与主题筛选。</summary>
public sealed class MistakeBookView : Component
{
    public required IReadOnlyList<MistakeBookViewItemPayload> Mistakes { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public string? TopicFilter { get; init; }
    public Action<string>? OnRetryExercise { get; init; }
    public Action<string?>? OnChangeTopicFilter { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 12px;" };
        root.Children.Add(new Text(AppStrings.Get("mistakes.title")) { Style = $"font-size: 20px; font-weight: 700; color: {p.Ink};" });

        var visible = string.IsNullOrWhiteSpace(TopicFilter)
            ? Mistakes
            : Mistakes.Where(m => string.Equals(m.TopicId, TopicFilter, StringComparison.Ordinal)).ToList();

        if (visible.Count == 0)
        {
            root.Children.Add(new Div
            {
                Style = $"padding: 20px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border};",
                Children = { new Text(AppStrings.Get("mistakes.empty")) { Style = $"font-size: 13px; color: {p.MutedInk};" } }
            });
            return root;
        }

        foreach (var item in visible)
        {
            var badgeColor = item.IsDue ? p.Cinnabar : p.Indigo;
            root.Children.Add(new Div
            {
                Style = $"padding: 12px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {badgeColor}; display: flex; flex-direction: row; justify-content: space-between; align-items: center; gap: 12px;",
                Children =
                {
                    new Div
                    {
                        Style = "display: flex; flex-direction: column; gap: 4px; flex: 1;",
                        Children =
                        {
                            new Text(AppStrings.Format("mistakes.entry_meta", item.TopicId, item.StageIndex + 1, item.IntervalDays, item.WrongCount))
                            {
                                Style = $"font-size: 11px; font-weight: 600; color: {badgeColor};"
                            },
                            new Text(item.PromptPreview) { Style = $"font-size: 13px; color: {p.Ink};" }
                        }
                    },
                    new Div
                    {
                        Style = $"padding: 6px 12px; border-radius: 6px; background-color: {p.Indigo}; cursor: pointer;",
                        OnClick = _ => OnRetryExercise?.Invoke(item.ExerciseId),
                        Children = { new Text(AppStrings.Get("mistakes.retry")) { Style = $"font-size: 12px; color: {p.Card};" } }
                    }
                }
            });
        }

        return root;
    }
}

/// <summary>学习统计视图（二期 M2.3）：学习时长、连续天数、正确率、分主题掌握度与连续学习热力图。</summary>
public sealed class LearningStatsView : Component
{
    public required LearningStatsPayload Stats { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx}px;" };
        root.Children.Add(new Text(AppStrings.Get("stats.title")) { Style = $"font-size: {layout.HeadingFontSizePx}px; font-weight: 700; color: {p.Ink};" });

        // 指标总览行（手机端自动 2x2 折行，平板与桌面 4 列并排）
        var metrics = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 10px;" };
        metrics.Children.Add(MetricCard(p, layout, AppStrings.Get("stats.total_time"), AppStrings.Format("stats.minutes_fmt", Stats.TotalStudySeconds / 60)));
        metrics.Children.Add(MetricCard(p, layout, AppStrings.Get("stats.streak"), AppStrings.Format("stats.days_fmt", Stats.CurrentStreakDays)));
        metrics.Children.Add(MetricCard(p, layout, AppStrings.Get("stats.accuracy"), $"{Stats.AccuracyRatio * 100:F0}%"));
        metrics.Children.Add(MetricCard(p, layout, AppStrings.Get("stats.due_mistakes"), $"{Stats.DueMistakes} / {Stats.TotalMistakes}"));
        root.Children.Add(metrics);

        // 分主题掌握度
        var topicsCard = new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;",
            Children = { new Text(AppStrings.Get("stats.topic_mastery_heading")) { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" } }
        };
        foreach (var t in Stats.TopicStats)
        {
            topicsCard.Children.Add(new Text(AppStrings.Format("stats.topic_mastery_row", t.Title, $"{t.MeanMastery * 100:F0}", t.Level))
            {
                Style = $"font-size: 12px; color: {p.MutedInk};"
            });
        }

        root.Children.Add(topicsCard);

        // 连续学习热力图（水彩低饱和色阶，无霓虹色）
        var heatCard = new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;",
            Children = { new Text(AppStrings.Format("stats.heatmap_heading", Stats.HeatmapDays.Count)) { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" } }
        };
        var grid = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 4px;" };
        foreach (var d in Stats.HeatmapDays)
        {
            var bg = d.IntensityLevel switch
            {
                0 => p.Paper,
                1 => p.Border,
                2 => p.Ochre,
                3 => p.Indigo,
                _ => p.Moss
            };
            grid.Children.Add(new Div
            {
                Style = $"width: 14px; height: 14px; border-radius: 3px; background-color: {bg}; border: 1px solid {p.Border};"
            });
        }

        heatCard.Children.Add(grid);
        root.Children.Add(heatCard);
        return root;
    }

    private static Node MetricCard(ThemePalette p, AdaptiveLayoutProfile layout, string label, string value) => new Div
    {
        Style = $"flex: 1; min-width: {(layout.IsCompactPhone ? "140px" : "0px")}; padding: 12px 14px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 4px;",
        Children =
        {
            new Text(label) { Style = $"font-size: 11px; color: {p.MutedInk};" },
            new Text(value) { Style = $"font-size: 18px; font-weight: 700; color: {p.Indigo};" }
        }
    };
}
