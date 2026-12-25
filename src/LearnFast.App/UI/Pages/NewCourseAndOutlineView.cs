using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Cook;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 新建课程与大纲确认视图（M1.6）：支持资料/零资料主题模式、三档课程规模、费用预估（未知单价显示「未知」）及主题增删调权。
/// </summary>
public sealed class NewCourseAndOutlineView : Component
{
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public required string ScaleTier { get; init; }
    public required bool TopicSeedMode { get; init; }
    public CookOutlinePayload? Outline { get; init; }
    public decimal? InputPricePerMillion { get; init; }
    public decimal? OutputPricePerMillion { get; init; }
    public Action<string>? OnSelectScale { get; init; }
    public Action<bool>? OnToggleSeedMode { get; init; }
    public Action? OnCapturePhoto { get; init; }
    public Action? OnProceedToReview { get; init; }
    public Action<string, int>? OnAdjustTopicWeight { get; init; }
    public Action? OnApproveOutlineAndCook { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var est = OutlineEstimateCalculator.Estimate(Outline, ScaleTier, InputPricePerMillion, OutputPricePerMillion);
        var costText = est.PriceKnown
            ? AppStrings.Format("outline.cost_estimate", $"{est.EstimatedCost:F4}", est.EstimatedTokens.ToString("N0"))
            : AppStrings.Get("outline.cost_unknown");

        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };
        root.Children.Add(new Text(Outline is null ? AppStrings.Get("new_course.title") : AppStrings.Get("outline.title"))
        {
            Style = $"font-size: 22px; font-weight: 700; color: {p.Ink};"
        });

        // 来源模式 + 课程规模档位
        var configCard = new Div
        {
            Style = $"padding: 16px 20px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 10px;"
        };

        var modeRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        modeRow.Children.Add(Pill(p, AppStrings.Get("new_course.mode_files"), !TopicSeedMode, () => OnToggleSeedMode?.Invoke(false)));
        modeRow.Children.Add(Pill(p, AppStrings.Get("new_course.mode_seed"), TopicSeedMode, () => OnToggleSeedMode?.Invoke(true)));
        configCard.Children.Add(modeRow);

        var scaleRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        scaleRow.Children.Add(Pill(p, AppStrings.Get("new_course.scale_compact"), ScaleTier == "compact", () => OnSelectScale?.Invoke("compact")));
        scaleRow.Children.Add(Pill(p, AppStrings.Get("new_course.scale_standard"), ScaleTier == "standard", () => OnSelectScale?.Invoke("standard")));
        scaleRow.Children.Add(Pill(p, AppStrings.Get("new_course.scale_deep"), ScaleTier == "deep", () => OnSelectScale?.Invoke("deep")));
        configCard.Children.Add(scaleRow);

        configCard.Children.Add(new Text(AppStrings.Format("outline.scale_estimate", est.EstimatedExercises, est.EstimatedCards, est.EstimatedMinutes, costText))
        {
            Style = $"font-size: 13px; color: {p.MutedInk};"
        });
        root.Children.Add(configCard);

        if (Outline is null)
        {
            var nextActions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 10px;" };
            if (!TopicSeedMode && (Layout.IsTouchLayout || OnCapturePhoto is not null))
            {
                nextActions.Children.Add(ActionBtn(p, AppStrings.Get("new_course.capture_photo"), p.Moss, () => OnCapturePhoto?.Invoke()));
            }

            nextActions.Children.Add(ActionBtn(p, AppStrings.Get("new_course.to_review"), p.Indigo, () => OnProceedToReview?.Invoke()));
            root.Children.Add(nextActions);
            return root;
        }

        // 大纲主题清单（调权与确认启动）
        var outlineCard = new Div
        {
            Style = $"padding: 16px 20px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 10px;"
        };
        outlineCard.Children.Add(new Text(AppStrings.Format("outline.course_title", Outline.CourseTitle, Outline.Topics.Count))
        {
            Style = $"font-size: 15px; font-weight: 600; color: {p.Ink};"
        });

        foreach (var topic in Outline.Topics)
        {
            var row = new Div
            {
                Style = $"padding: 10px 12px; border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border}; display: flex; flex-direction: row; justify-content: space-between; align-items: center;"
            };
            row.Children.Add(new Text(AppStrings.Format("outline.topic_row", topic.Title, topic.Weight, topic.EstimatedMinutes))
            {
                Style = $"font-size: 13px; color: {p.Ink};"
            });

            var weightBtns = new Div { Style = "display: flex; flex-direction: row; gap: 6px;" };
            weightBtns.Children.Add(Pill(p, "-", false, () => OnAdjustTopicWeight?.Invoke(topic.Id, -1)));
            weightBtns.Children.Add(Pill(p, "+", false, () => OnAdjustTopicWeight?.Invoke(topic.Id, +1)));
            row.Children.Add(weightBtns);
            outlineCard.Children.Add(row);
        }

        outlineCard.Children.Add(ActionBtn(p, AppStrings.Get("outline.start_cook"), p.Moss, () => OnApproveOutlineAndCook?.Invoke()));
        root.Children.Add(outlineCard);
        return root;
    }

    private static Node Pill(ThemePalette p, string text, bool active, Action onClick) => new Div
    {
        Style = $"padding: 6px 12px; border-radius: 6px; cursor: pointer; background-color: {(active ? p.Indigo : p.Paper)}; border: 1px solid {(active ? p.Indigo : p.Border)};",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {(active ? p.Card : p.Ink)};" } }
    };

    private static Node ActionBtn(ThemePalette p, string text, string bg, Action onClick) => new Div
    {
        Style = $"padding: 8px 16px; border-radius: 8px; background-color: {bg}; cursor: pointer; align-self: flex-start;",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 13px; color: {p.Card};" } }
    };
}
