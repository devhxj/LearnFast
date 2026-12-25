using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 双泳道做熟监控面板（M1.6）：五阶段进度、每主题「课/练」双泳道卡片、渐进「可先学」入口、待确认区与暂停/续跑/并发控制。
/// </summary>
public sealed class CookMonitorView : Component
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
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };
        root.Children.Add(new Text(AppStrings.Get("cook.title")) { Style = $"font-size: 22px; font-weight: 700; color: {p.Ink};" });

        root.Children.Add(BuildStageStrip(p));
        root.Children.Add(BuildControlsBar(p));
        root.Children.Add(BuildTopicLanes(p));
        root.Children.Add(BuildPendingReviewSection(p));
        return root;
    }

    private Node BuildStageStrip(ThemePalette p)
    {
        (string Key, string Label)[] stages =
        [
            ("plan", AppStrings.Get("cook.stage.plan")),
            ("write", AppStrings.Get("cook.stage.write")),
            ("review", AppStrings.Get("cook.stage.review")),
            ("assemble", AppStrings.Get("cook.stage.assemble")),
            ("completed", AppStrings.Get("cook.stage.finalize"))
        ];

        var row = new Div { Style = "display: flex; flex-direction: row; gap: 8px; flex-wrap: wrap;" };
        foreach (var (key, label) in stages)
        {
            var active = string.Equals(PanelState.CurrentStage, key, StringComparison.OrdinalIgnoreCase);
            row.Children.Add(new Div
            {
                Style = $"padding: 6px 14px; border-radius: 999px; background-color: {(active ? p.Indigo : p.Card)}; border: 1px solid {(active ? p.Indigo : p.Border)};",
                Children = { new Text(label) { Style = $"font-size: 12px; color: {(active ? p.Card : p.MutedInk)};" } }
            });
        }

        return row;
    }

    private Node BuildControlsBar(ThemePalette p)
    {
        var costText = PanelState.HasUnknownPriceUsage || PanelState.KnownCostSpent is null
            ? AppStrings.Get("cook.cost_unknown")
            : AppStrings.Format("cook.cost_label", $"{PanelState.KnownCostSpent:F4}");

        var bar = new Div
        {
            Style = $"padding: 12px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: row; justify-content: space-between; align-items: center; flex-wrap: wrap; gap: 8px;"
        };

        var left = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px; align-items: center;" };
        left.Children.Add(Btn(p, AppStrings.Get("cook.pause"), p.Ochre, () => OnPause?.Invoke()));
        left.Children.Add(Btn(p, AppStrings.Get("cook.resume"), p.Moss, () => OnResume?.Invoke()));
        left.Children.Add(Btn(p, AppStrings.Get("cook.cancel"), p.Cinnabar, () => OnCancel?.Invoke()));
        left.Children.Add(new Text(AppStrings.Format("cook.concurrency_label", PanelState.MaxWriteConcurrency)) { Style = $"font-size: 12px; color: {p.Ink}; margin-left: 6px;" });
        left.Children.Add(Btn(p, "-", p.MutedInk, () => OnChangeConcurrency?.Invoke(Math.Max(1, PanelState.MaxWriteConcurrency - 1))));
        left.Children.Add(Btn(p, "+", p.MutedInk, () => OnChangeConcurrency?.Invoke(Math.Min(8, PanelState.MaxWriteConcurrency + 1))));

        bar.Children.Add(left);
        bar.Children.Add(new Text(AppStrings.Format("cook.ready_summary", PanelState.ReadyTopicCount, PanelState.Lanes.Count, (PanelState.TotalInputTokens + PanelState.TotalOutputTokens).ToString("N0"), costText))
        {
            Style = $"font-size: 12px; color: {p.MutedInk};"
        });
        return bar;
    }

    private Node BuildTopicLanes(ThemePalette p)
    {
        var wrap = new Div { Style = "display: flex; flex-direction: column; gap: 10px;" };
        foreach (var lane in PanelState.Lanes)
        {
            var card = new Div
            {
                Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {(lane.IsReadyToLearn ? p.Moss : p.Border)}; display: flex; flex-direction: column; gap: 8px;"
            };

            var header = new Div { Style = "display: flex; flex-direction: row; justify-content: space-between; align-items: center;" };
            header.Children.Add(new Text($"{lane.Title}（{lane.TopicId}）") { Style = $"font-size: 15px; font-weight: 600; color: {p.Ink};" });
            if (lane.IsReadyToLearn)
            {
                header.Children.Add(Btn(p, AppStrings.Get("cook.learn_now"), p.Moss, () => OnLearnTopicNow?.Invoke(lane.TopicId)));
            }
            else
            {
                header.Children.Add(new Text(lane.EndReason ?? lane.TopicStatus) { Style = $"font-size: 12px; color: {p.MutedInk};" });
            }

            card.Children.Add(header);

            var dual = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 10px;" };
            dual.Children.Add(LanePill(p, AppStrings.Get("cook.lane_lesson"), lane.LessonStatus));
            dual.Children.Add(LanePill(p, AppStrings.Get("cook.lane_exercise"), lane.ExerciseStatus));
            card.Children.Add(dual);

            if (!string.IsNullOrWhiteSpace(lane.LastToolCall))
            {
                card.Children.Add(new Text(AppStrings.Format("cook.last_tool", lane.LastToolCall)) { Style = $"font-size: 11px; color: {p.MutedInk};" });
            }

            wrap.Children.Add(card);
        }

        return wrap;
    }

    private Node BuildPendingReviewSection(ThemePalette p)
    {
        var box = new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;"
        };
        box.Children.Add(new Text($"{AppStrings.Get("cook.pending_title")}（{PanelState.PendingItems.Count}）") { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" });
        box.Children.Add(new Text(AppStrings.Get("cook.review_disclaimer")) { Style = $"font-size: 12px; color: {p.MutedInk};" });

        foreach (var item in PanelState.PendingItems)
        {
            var row = new Div { Style = "display: flex; flex-direction: row; justify-content: space-between; align-items: center;" };
            row.Children.Add(new Text($"{item.ItemId} · {item.Reason}") { Style = $"font-size: 12px; color: {p.Cinnabar};" });
            row.Children.Add(Btn(p, AppStrings.Get("cook.mark_resolved"), p.Indigo, () => OnResolvePending?.Invoke(item.ItemId)));
            box.Children.Add(row);
        }

        return box;
    }

    private static Node LanePill(ThemePalette p, string laneName, string status) => new Div
    {
        Style = $"flex: 1; padding: 6px 10px; border-radius: 6px; background-color: {p.Paper}; border: 1px solid {p.Border};",
        Children = { new Text($"{laneName}：{status}") { Style = $"font-size: 12px; color: {(status == "completed" ? p.Moss : status == "failed" ? p.Cinnabar : p.Ink)};" } }
    };

    private static Node Btn(ThemePalette p, string text, string bg, Action onClick) => new Div
    {
        Style = $"padding: 5px 10px; border-radius: 6px; background-color: {bg}; cursor: pointer;",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {p.Card};" } }
    };
}
