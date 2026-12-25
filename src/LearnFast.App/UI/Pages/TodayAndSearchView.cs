using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 今日计划与全局搜索视图（M1.7）。
/// </summary>
public sealed class TodayPlanView : Component
{
    public required DailyPlanPayload Plan { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action<int>? OnChangeBudget { get; init; }
    public Action? OnOpenSampleCourse { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };

        var header = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 8px;" };
        header.Children.Add(new Text(AppStrings.Format("today.plan_heading", Plan.PlannedMinutes, Plan.BudgetMinutes))
        {
            Style = $"font-size: 20px; font-weight: 700; color: {p.Ink};"
        });

        var budgetRow = new Div { Style = "display: flex; flex-direction: row; gap: 6px;" };
        foreach (var mins in new[] { 15, 30, 45, 60 })
        {
            var active = Plan.BudgetMinutes == mins;
            budgetRow.Children.Add(new Div
            {
                Style = $"padding: 4px 10px; border-radius: 6px; cursor: pointer; background-color: {(active ? p.Indigo : p.Card)}; border: 1px solid {(active ? p.Indigo : p.Border)};",
                OnClick = _ => OnChangeBudget?.Invoke(mins),
                Children = { new Text($"{mins}m") { Style = $"font-size: 12px; color: {(active ? p.Card : p.Ink)};" } }
            });
        }

        header.Children.Add(budgetRow);
        root.Children.Add(header);

        if (Plan.Items.Count == 0)
        {
            root.Children.Add(new Div
            {
                Style = $"padding: 20px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 10px;",
                Children =
                {
                    new Text(AppStrings.Get("today.empty_title")) { Style = $"font-size: 16px; font-weight: 600; color: {p.Ink};" },
                    new Text(AppStrings.Get("today.empty_desc")) { Style = $"font-size: 13px; color: {p.MutedInk};" }
                }
            });
            return root;
        }

        foreach (var item in Plan.Items)
        {
            root.Children.Add(new Div
            {
                Style = $"padding: 12px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: row; justify-content: space-between; align-items: center;",
                Children =
                {
                    new Text(item.Title) { Style = $"font-size: 14px; color: {p.Ink};" },
                    new Text(AppStrings.Format("today.minutes_short", item.EstimatedMinutes)) { Style = $"font-size: 12px; color: {p.Indigo};" }
                }
            });
        }

        return root;
    }
}

public sealed class GlobalSearchView : Component
{
    public required IReadOnlyList<RetrievalHit> Hits { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public string QueryText { get; set; } = string.Empty;
    public Action<string>? OnSearchSubmit { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 12px;" };
        root.Children.Add(new Text(AppStrings.Get("search.title")) { Style = $"font-size: 22px; font-weight: 700; color: {p.Ink};" });

        root.Children.Add(new Input
        {
            Value = QueryText,
            Placeholder = AppStrings.Get("search.placeholder"),
            Style = $"padding: 10px 12px; border-radius: 8px; background-color: {p.Card}; color: {p.Ink}; border: 1px solid {p.Border}; font-size: 14px;",
            OnInput = ev => QueryText = ev.Value ?? string.Empty,
            OnSubmit = ev => OnSearchSubmit?.Invoke(ev.Value ?? QueryText)
        });

        if (Hits.Count == 0)
        {
            root.Children.Add(new Text(AppStrings.Get("search.empty")) { Style = $"font-size: 14px; color: {p.MutedInk};" });
            return root;
        }

        foreach (var h in Hits)
        {
            root.Children.Add(new Div
            {
                Style = $"padding: 12px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 4px;",
                Children =
                {
                    new Text(AppStrings.Format("study.source_label", h.SourceId, h.Locator.Page ?? h.Locator.Slide ?? 1) + $" · {h.HeadingPath}") { Style = $"font-size: 12px; color: {p.Indigo};" },
                    new Text(h.Text) { Style = $"font-size: 13px; color: {p.Ink};" }
                }
            });
        }

        return root;
    }
}
