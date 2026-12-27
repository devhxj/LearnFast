using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Cook;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 新建课程与大纲确认视图（M1.6）：分段切换来源/规模档位、细线大纲清单、等宽权重步进与费用预估横幅。
/// </summary>
public sealed partial class NewCourseAndOutlineView : Component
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
    public string SeedText { get; init; } = string.Empty;
    public IReadOnlyList<string> Files { get; init; } = [];
    public Action<string>? OnSeedChanged { get; init; }
    public Action? OnAddFile { get; init; }
    public Action<string>? OnRemoveFile { get; init; }
    public Action? OnProceedToReview { get; init; }
    public Action<string, int>? OnAdjustTopicWeight { get; init; }
    public Action? OnApproveOutlineAndCook { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var est = OutlineEstimateCalculator.Estimate(Outline, ScaleTier, InputPricePerMillion, OutputPricePerMillion);
        var costText = est.PriceKnown
            ? AppStrings.Format("outline.cost_estimate", $"{est.EstimatedCost:F4}", est.EstimatedTokens.ToString("N0"))
            : AppStrings.Get("outline.cost_unknown");

        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };
        root.Children.Add(UiPrimitives.PageHeader(
            p,
            layout,
            Outline is null ? AppStrings.Get("new_course.title") : AppStrings.Get("outline.title"),
            AppStrings.Format("outline.scale_estimate", est.EstimatedExercises, est.EstimatedCards, est.EstimatedMinutes, costText)));

        // 来源模式 + 课程规模档位（单层细线容器，无双重嵌套边框）
        root.Children.Add(UiPrimitives.HairlineList(p,
        [
            UiPrimitives.AlignedRow(
                p,
                layout,
                AppStrings.Get("new_course.mode_files") + " / " + AppStrings.Get("new_course.mode_seed"),
                null,
                UiPrimitives.SegmentedControl(p, layout,
                [
                    new(AppStrings.Get("new_course.mode_files"), !TopicSeedMode, () => OnToggleSeedMode?.Invoke(false)),
                    new(AppStrings.Get("new_course.mode_seed"), TopicSeedMode, () => OnToggleSeedMode?.Invoke(true))
                ])),
            UiPrimitives.AlignedRow(
                p,
                layout,
                AppStrings.Get("new_course.scale_standard"),
                null,
                UiPrimitives.SegmentedControl(p, layout,
                [
                    new(AppStrings.Get("new_course.scale_compact"), ScaleTier == "compact", () => OnSelectScale?.Invoke("compact")),
                    new(AppStrings.Get("new_course.scale_standard"), ScaleTier == "standard", () => OnSelectScale?.Invoke("standard")),
                    new(AppStrings.Get("new_course.scale_deep"), ScaleTier == "deep", () => OnSelectScale?.Invoke("deep"))
                ]))
        ]));

        if (Outline is null)
        {
            var nextActions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
            if (TopicSeedMode)
            {
                root.Children.Add(new TextArea
                {
                    Value = SeedText, Placeholder = AppStrings.Get("new_course.mode_seed"),
                    Style = $"min-height:120px; width:100%; padding:12px; border-radius:8px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border};",
                    OnInput = ev => OnSeedChanged?.Invoke(ev.Value ?? string.Empty)
                });
            }
            else
            {
                foreach (var path in Files)
                    root.Children.Add(UiPrimitives.Button(p, layout, Path.GetFileName(path) + " ×", UiButtonVariant.Secondary,
                        () => OnRemoveFile?.Invoke(path)));
                nextActions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("new_course.mode_files"),
                    UiButtonVariant.Secondary, () => OnAddFile?.Invoke()));
            }
            if (!TopicSeedMode && (layout.IsTouchLayout || OnCapturePhoto is not null))
            {
                nextActions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("new_course.capture_photo"), UiButtonVariant.Secondary, () => OnCapturePhoto?.Invoke()));
            }

            nextActions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("new_course.to_review") + " →", UiButtonVariant.Primary, () => OnProceedToReview?.Invoke()));
            root.Children.Add(nextActions);
            return root;
        }

        // 大纲主题清单（细线分隔 + 等宽方角步进按钮）
        var btnH = UiDesignTokens.ButtonHeight(layout, compact: true);
        var topicRows = Outline.Topics.Select<CookOutlineTopicPayload, Node>(topic =>
        {
            var stepper = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 6px; flex-shrink: 0;" };
            stepper.Children.Add(StepSquare(p, btnH, "-", () => OnAdjustTopicWeight?.Invoke(topic.Id, -1)));
            stepper.Children.Add(UiPrimitives.Badge(p, topic.Weight.ToString(System.Globalization.CultureInfo.InvariantCulture), UiTone.Info));
            stepper.Children.Add(StepSquare(p, btnH, "+", () => OnAdjustTopicWeight?.Invoke(topic.Id, +1)));

            return UiPrimitives.AlignedRow(
                p,
                layout,
                topic.Title,
                AppStrings.Format("outline.topic_row", topic.Title, topic.Weight, topic.EstimatedMinutes),
                stepper);
        }).ToList();

        root.Children.Add(UiPrimitives.SectionListCard(
            p,
            layout,
            title: AppStrings.Format("outline.course_title", Outline.CourseTitle, Outline.Topics.Count),
            subtitle: null,
            headerRight: UiPrimitives.Button(p, layout, AppStrings.Get("outline.start_cook") + " →", UiButtonVariant.Success, () => OnApproveOutlineAndCook?.Invoke()),
            rows: topicRows));

        return root;
    }

    private static Node StepSquare(ThemePalette p, int sizePx, string glyph, Action onClick) => new Div
    {
        Style = $"width: {sizePx}px; height: {sizePx}px; border-radius: 6px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer; display: flex; align-items: center; justify-content: center; box-sizing: border-box;",
        OnClick = _ => onClick(),
        Children = { new Text(glyph) { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" } }
    };
}
