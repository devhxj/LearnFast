using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 双泳道做熟监控面板（套色版画课表风格）：5 列等宽阶段进度条、友好中文状态标签、对称课/练双泳道与整齐并发步进。
/// </summary>
public sealed partial class CookMonitorView : Component
{
    public required CookPanelState PanelState { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action<string>? OnLearnTopicNow { get; init; }
    public Action? OnPause { get; init; }
    public Action? OnResume { get; init; }
    public Action? OnCancel { get; init; }
    public Action<int>? OnChangeConcurrency { get; init; }
    public Action<string>? OnResolvePending { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };

        var costText = PanelState.HasUnknownPriceUsage || PanelState.KnownCostSpent is null
            ? AppStrings.Get("cook.cost_unknown")
            : AppStrings.Format("cook.cost_label", $"{PanelState.KnownCostSpent:F4}");

        var summaryText = AppStrings.Format(
            "cook.ready_summary",
            PanelState.ReadyTopicCount,
            PanelState.Lanes.Count,
            (PanelState.TotalInputTokens + PanelState.TotalOutputTokens).ToString("N0"),
            costText);

        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("cook.title"), summaryText, leadingIcon: UiIconKind.WaveChart, iconTone: UiTone.Success));
        root.Children.Add(BuildStageStrip(p, layout));
        root.Children.Add(BuildControlsBar(p, layout));
        root.Children.Add(BuildTopicLanes(p, layout));
        root.Children.Add(BuildPendingReviewSection(p, layout));
        return root;
    }

    private Node BuildStageStrip(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        (string Key, string StepNo, string Label)[] stages =
        [
            ("plan", "01", AppStrings.Get("cook.stage.plan")),
            ("write", "02", AppStrings.Get("cook.stage.write")),
            ("review", "03", AppStrings.Get("cook.stage.review")),
            ("assemble", "04", AppStrings.Get("cook.stage.assemble")),
            ("completed", "05", AppStrings.Get("cook.stage.finalize"))
        ];

        var activeIdx = Array.FindIndex(stages, s => string.Equals(s.Key, PanelState.CurrentStage, StringComparison.OrdinalIgnoreCase));
        var nodes = new List<Node>(stages.Length);
        for (var i = 0; i < stages.Length; i++)
        {
            var (_, stepNo, label) = stages[i];
            var isCur = i == activeIdx;
            var isDone = activeIdx > i;
            var bg = isCur ? p.IndigoTint : isDone ? p.MossTint : p.CardGlass;
            var border = isCur ? UiPrimitives.SoftHexBorder(p.Indigo, 0.45) : isDone ? UiPrimitives.SoftHexBorder(p.Moss, 0.45) : p.BorderSoft;
            var fg = isCur ? p.Indigo : isDone ? p.MossText : p.MutedInk;

            nodes.Add(new Div
            {
                Class = "lf-interactive-card",
                Style = $"height: {(layout.IsTouchLayout ? 44 : 42)}px; padding: 0 12px; border-radius: 12px; background-color: {bg}; backdrop-filter: blur(10px); border: 1px solid {border}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: row; align-items: center; justify-content: center; gap: 6px; box-sizing: border-box;",
                Children =
                {
                    isDone
                        ? WatercolorIllustrations.Icon(UiIconKind.Check, fg, border, 14)
                        : new Text(stepNo) { Style = $"font-size: 11px; font-weight: 700; color: {fg}; font-variant-numeric: tabular-nums;" },
                    new Text(label) { Style = $"font-size: 12px; font-weight: {(isCur ? "700" : "500")}; color: {fg}; white-space: nowrap;" }
                }
            });
        }

        return UiPrimitives.EqualGrid(layout.IsCompactPhone ? 2 : 5, 8, nodes);
    }

    private Node BuildControlsBar(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var bar = new Div
        {
            Style = $"padding: 10px 4px; border-bottom: 1px solid {p.DividerSoft}; display: flex; flex-direction: row; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 12px; width: 100%; box-sizing: border-box;"
        };

        var left = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px; align-items: center;" };
        left.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("cook.pause"), UiButtonVariant.TintWarning, () => OnPause?.Invoke(), compact: true));
        left.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("cook.resume"), UiButtonVariant.Success, () => OnResume?.Invoke(), compact: true, icon: UiIconKind.Play));
        left.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("cook.cancel"), UiButtonVariant.TintDanger, () => OnCancel?.Invoke(), compact: true));

        var stepBtnH = UiDesignTokens.ButtonHeight(layout, compact: true);
        var stepper = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 8px;" };
        stepper.Children.Add(new Text(AppStrings.Format("cook.concurrency_label", PanelState.MaxWriteConcurrency))
        {
            Style = $"font-size: 12px; font-weight: 600; color: {p.Ink}; font-variant-numeric: tabular-nums; white-space: nowrap;"
        });
        stepper.Children.Add(SquareStepButton(p, stepBtnH, "-", () => OnChangeConcurrency?.Invoke(Math.Max(1, PanelState.MaxWriteConcurrency - 1))));
        stepper.Children.Add(SquareStepButton(p, stepBtnH, "+", () => OnChangeConcurrency?.Invoke(Math.Min(8, PanelState.MaxWriteConcurrency + 1))));

        bar.Children.Add(left);
        bar.Children.Add(stepper);
        return bar;
    }

    private Node BuildTopicLanes(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var wrap = new Div { Style = "display: flex; flex-direction: column; gap: 10px; width: 100%;" };
        var idx = 0;
        foreach (var lane in PanelState.Lanes)
        {
            idx++;
            var headerRight = lane.IsReadyToLearn
                ? UiPrimitives.Button(p, layout, AppStrings.Get("cook.learn_now"), UiButtonVariant.Success, () => OnLearnTopicNow?.Invoke(lane.TopicId), compact: true, icon: UiIconKind.Play)
                : UiPrimitives.Badge(p, UiPrimitives.LocalizeStatus(lane.EndReason ?? lane.TopicStatus), UiTone.Neutral);

            var children = new List<Node>
            {
                UiPrimitives.EqualGrid(layout.IsCompactPhone ? 1 : 2, 10,
                [
                    LaneSlot(p, AppStrings.Get("cook.lane_lesson"), UiIconKind.Book, lane.LessonStatus),
                    LaneSlot(p, AppStrings.Get("cook.lane_exercise"), UiIconKind.Sparkles, lane.ExerciseStatus)
                ])
            };

            if (!string.IsNullOrWhiteSpace(lane.LastToolCall))
            {
                children.Add(new Text(AppStrings.Format("cook.last_tool", lane.LastToolCall))
                {
                    Style = $"font-size: 11px; color: {p.MutedInk};"
                });
            }

            wrap.Children.Add(UiPrimitives.SectionCard(
                p,
                layout,
                title: $"{idx:D2} · {lane.Title}",
                headerRight: headerRight,
                borderColor: lane.IsReadyToLearn ? p.Moss : p.Border,
                children: children.ToArray()));
        }

        return wrap;
    }

    private Node BuildPendingReviewSection(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var children = new List<Node>();
        if (PanelState.PendingItems.Count > 0)
        {
            var rows = PanelState.PendingItems.Select<PendingReviewItem, Node>(item =>
                UiPrimitives.AlignedRow(
                    p,
                    layout,
                    item.ItemId,
                    item.Reason,
                    UiPrimitives.Button(p, layout, AppStrings.Get("cook.mark_resolved"), UiButtonVariant.Secondary, () => OnResolvePending?.Invoke(item.ItemId), compact: true)))
                .ToList();
            children.Add(UiPrimitives.HairlineList(p, rows));
        }

        return UiPrimitives.SectionCard(
            p,
            layout,
            title: $"{AppStrings.Get("cook.pending_title")} ({PanelState.PendingItems.Count})",
            subtitle: AppStrings.Get("cook.review_disclaimer"),
            children: children.ToArray());
    }

    private static Node LaneSlot(ThemePalette p, string laneName, UiIconKind icon, string status)
    {
        var tone = status switch
        {
            "completed" => UiTone.Success,
            "running" => UiTone.Info,
            "failed" => UiTone.Danger,
            _ => UiTone.Neutral
        };
        var (_, accentBorder, fgColor) = UiPrimitives.ResolveToneSurface(p, tone);
        return new Div
        {
            Style = $"height: 40px; padding: 0 13px; border-radius: 11px; background-color: {p.SurfaceSubtleGlass}; border: 1px solid {p.BorderSoft}; display: flex; flex-direction: row; align-items: center; justify-content: space-between; gap: 8px; box-sizing: border-box;",
            Children =
            {
                new Div
                {
                    Style = "display: flex; flex-direction: row; align-items: center; gap: 6px;",
                    Children =
                    {
                        WatercolorIllustrations.Icon(icon, fgColor, accentBorder, 15),
                        new Text(laneName) { Style = $"font-size: 13px; font-weight: 600; color: {p.Ink};" }
                    }
                },
                UiPrimitives.Badge(p, UiPrimitives.LocalizeStatus(status), tone)
            }
        };
    }

    private static Node SquareStepButton(ThemePalette p, int sizePx, string glyph, Action onClick) => new Div
    {
        Class = "lf-btn",
        Style = $"width: {sizePx}px; height: {sizePx}px; border-radius: 9px; background-color: {p.SurfaceSubtleGlass}; border: 1px solid {p.BorderSoft}; cursor: pointer; display: flex; align-items: center; justify-content: center; box-sizing: border-box;",
        OnClick = _ => onClick(),
        Children = { new Text(glyph) { Style = $"font-size: 14px; font-weight: 700; color: {p.Ink};" } }
    };
}
