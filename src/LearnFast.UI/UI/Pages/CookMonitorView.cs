using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;
using Stages = LearnFast.Contracts.LearnFastDomainConstants.CookStages;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 生成阶段、预算及课、练、卡和独立审题的实时进度。待处理项必须通过实际重试或编辑解决。
/// </summary>
public sealed partial class CookMonitorView : Component
{
    public required CookPanelState PanelState { get; init; }
    public required ThemePalette Palette { get; init; }
    /// <summary>同一课程生成任务的事件版本。订阅回调捕获本次面板，随属性一起更新。</summary>
    public int Revision { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action<string>? OnLearnTopicNow { get; set; }
    public Action? OnPause { get; init; }
    public Action? OnResume { get; set; }
    public Action? OnReviewOutline { get; init; }
    public bool Ending { get; set; }
    public Action? OnCancel { get; set; }
    public Action<int>? OnChangeConcurrency { get; set; }
    public Action<string>? OnRemoveFailedTopic { get; init; }
    public Action<string>? OnReviewExercises { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };

        var costText = PanelState.KnownCostSpent is null
            ? AppStrings.Get("cook.cost_unknown")
            : AppStrings.Format("cook.cost_label", $"{PanelState.KnownCostSpent:F4}");

        var summaryText = AppStrings.Format(
            "cook.ready_summary",
            PanelState.ReadyTopicCount,
            PanelState.Lanes.Count,
            (PanelState.TotalInputTokens + PanelState.TotalOutputTokens).ToString("N0"),
            costText);

        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("cook.title"), summaryText, leadingIcon: UiIconKind.WaveChart, iconTone: UiTone.Success));
        var budget = PanelState.Budget;
        var limits = new List<string>();
        static string Amount(decimal? value) => value?.ToString("F4") ?? AppStrings.Get("common.unknown");
        if (budget.RemainingTokens is { } tokens) limits.Add(AppStrings.Format("cook.remaining_tokens", tokens.ToString("N0")));
        if (budget.RunLimit is { } run) limits.Add(AppStrings.Format("cook.remaining_cost", Amount(budget.RemainingCost), Amount(run)));
        if (budget.DailyLimit is { } daily) limits.Add(AppStrings.Format("cook.remaining_daily", Amount(budget.RemainingDailyCost), Amount(daily)));
        if (limits.Count != 0)
            root.Children.Add(new Text(string.Join("  ·  ", limits)) { Style = $"font-size: 13px; color: {p.MutedInk};" });
        root.Children.Add(BuildStageStrip(p, layout));
        if (PanelState.EndReason is { } reason)
        {
            var message = reason switch
            {
                EndReasons.Completed => AppStrings.Get("cook.finished"),
                EndReasons.Cancelled => AppStrings.Get("cook.cancelled"),
                EndReasons.AwaitingOutlineApproval => AppStrings.Get("outline.title"),
                EndReasons.RateLimited => AppStrings.Get("cook.rate_limited"),
                EndReasons.Paused => AppStrings.Get("cook.paused"),
                EndReasons.MaxIterations or EndReasons.Timeout when PanelState.PendingItems.Count > 0 => AppStrings.Get("cook.partial"),
                EndReasons.MaxIterations => AppStrings.Get("cook.max_iterations"),
                EndReasons.Timeout => AppStrings.Get("cook.timeout"),
                _ => AppStrings.Get("cook.interrupted")
            };
            if (PanelState.CanResume && !string.IsNullOrWhiteSpace(PanelState.PauseReason))
                message += " " + PanelState.PauseReason;
            root.Children.Add(UiPrimitives.AlertBanner(p, message, reason == EndReasons.Completed ? UiTone.Success : UiTone.Info));
        }
        if (PanelState.IsStopping || Ending) root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("cook.stopping"), UiTone.Info));
        else if (!PanelState.IsTerminal) root.Children.Add(BuildControlsBar(p, layout));
        if (PanelState.PendingItems.Count > 0) root.Children.Add(BuildPendingReviewSection(p, layout));
        root.Children.Add(BuildTopicLanes(p, layout));
        if (PanelState.PendingItems.Count == 0) root.Children.Add(BuildPendingReviewSection(p, layout));
        return root;
    }

    private Node BuildStageStrip(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        (string Key, string StepNo, string Label)[] stages =
        [
            (Stages.Plan, "01", AppStrings.Get("cook.stage.plan")),
            (Stages.Write, "02", AppStrings.Get("cook.stage.write")),
            (Stages.Review, "03", AppStrings.Get("cook.stage.review")),
            (Stages.Assemble, "04", AppStrings.Get("cook.stage.assemble")),
            (Stages.FinalizeCourse, "05", AppStrings.Get("cook.stage.finalize"))
        ];

        var activeIdx = PanelState.EndReason == EndReasons.Completed ? stages.Length
            : Array.FindIndex(stages, s => s.Key == PanelState.CurrentStage);
        var nodes = new List<Node>(stages.Length);
        for (var i = 0; i < stages.Length; i++)
        {
            var (_, stepNo, label) = stages[i];
            var isCur = i == activeIdx && PanelState.IsRunning;
            var isDone = activeIdx > i;
            var bg = isCur ? p.IndigoTint : isDone ? p.MossTint : p.CardGlass;
            var border = isCur ? UiPrimitives.SoftHexBorder(p.Indigo, 0.45) : isDone ? UiPrimitives.SoftHexBorder(p.Moss, 0.45) : p.BorderSoft;
            var fg = isCur ? p.Indigo : isDone ? p.MossText : p.MutedInk;

            nodes.Add(new Div
            {
                Class = "lf-interactive-card",
                Style = $"height: {(layout.IsTouchLayout ? 44 : 42)}px; padding: 0 12px; border-radius: 12px; background-color: {bg}; {p.BackdropBlur(10)} border: 1px solid {border}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: row; align-items: center; justify-content: center; gap: 6px; box-sizing: border-box;",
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
        if (PanelState.IsRunning)
            left.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("cook.pause"), UiButtonVariant.TintWarning, () => OnPause?.Invoke(), compact: true));
        else if (PanelState.CanResume)
        {
            var resume = PanelState.PendingItems.Count == 0 ? "cook.resume" : "cook.retry_units";
            left.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(resume), UiButtonVariant.Success, () => OnResume?.Invoke(), compact: true, icon: UiIconKind.Play));
            if (OnReviewOutline is not null)
                left.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("cook.revise_outline"), UiButtonVariant.Secondary, OnReviewOutline, compact: true));
        }
        else if (PanelState.EndReason == EndReasons.AwaitingOutlineApproval)
            left.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("outline.title"), UiButtonVariant.Success, () => OnReviewOutline?.Invoke(), compact: true));

        if (OnCancel is not null)
            left.Children.Add(new EndGenerationAction
            {
                Key = (PanelState.RunId, PanelState.EndReason), Palette = p, Layout = layout, Confirm = OnCancel
            });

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
            var status = PanelState.EndReason switch
            {
                EndReasons.Cancelled => AppStrings.Get("status.cancelled"),
                EndReasons.Paused or EndReasons.RateLimited => AppStrings.Get("status.paused"),
                _ => UiPrimitives.LocalizeStatus(lane.TopicStatus)
            };
            var headerRight = lane.IsReadyToLearn
                ? UiPrimitives.Button(p, layout, AppStrings.Get("cook.learn_now"), UiButtonVariant.Success, () => OnLearnTopicNow?.Invoke(lane.TopicId), compact: true, icon: UiIconKind.Play)
                : UiPrimitives.Badge(p, status, UiTone.Neutral);

            var children = new List<Node>
            {
                UiPrimitives.EqualGrid(layout.IsCompactPhone ? 1 : layout.IsTouchLayout ? 2 : 4, 10,
                [
                    LaneSlot(p, AppStrings.Get("cook.lane_lesson"), UiIconKind.Book, lane.LessonStatus),
                    LaneSlot(p, AppStrings.Get("cook.lane_exercise"), UiIconKind.Sparkles, lane.ExerciseStatus),
                    LaneSlot(p, AppStrings.Get("cook.lane_cards"), UiIconKind.Cards, lane.CardStatus),
                    LaneSlot(p, AppStrings.Get("cook.lane_review"), UiIconKind.Check, lane.ReviewStatus)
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
            var rows = new List<Node>();
            var lanes = PanelState.Lanes;
            foreach (var group in PanelState.PendingItems.GroupBy(i => i.TopicId))
            {
                var lane = lanes.FirstOrDefault(l => l.TopicId == group.Key);
                var description = string.Join(" · ", group.Select(item => AppStrings.Get(item.Kind switch
                {
                    "lesson" => "cook.lane_lesson", "exercises" => "cook.lane_exercise",
                    "cards" => "cook.lane_cards", _ => "cook.lane_review"
                }) + " " + AppStrings.Get(item.Reason switch
                {
                    EndReasons.Timeout => "cook.timeout", EndReasons.MaxIterations => "cook.max_iterations",
                    "needs_review" => "cook.disputed", _ => "status.failed"
                })).Distinct());
                Node action = UiPrimitives.Badge(p, group.Count().ToString(), UiTone.Warning);
                if (PanelState.CanResume && OnRemoveFailedTopic is not null && lanes.Count > 1 && lane?.IsReadyToLearn == false)
                    action = UiPrimitives.Button(p, layout, AppStrings.Get("cook.remove_from_outline"), UiButtonVariant.Secondary,
                        () => OnRemoveFailedTopic(group.Key), compact: true);
                else if (PanelState.IsTerminal && OnReviewExercises is not null && group.Any(i => i.Reason == "needs_review"))
                    action = UiPrimitives.Button(p, layout, AppStrings.Get("edit.open_disputes"), UiButtonVariant.Primary,
                        () => OnReviewExercises(group.Key), compact: true);
                rows.Add(UiPrimitives.AlignedRow(p, layout, lane?.Title ?? group.Key, description, action));
            }
            children.Add(UiPrimitives.HairlineList(p, rows));
            if (!PanelState.IsTerminal && PanelState.PendingItems.Any(i => i.Reason == "needs_review"))
                children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("edit.review_wait"), UiTone.Info));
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
                UiPrimitives.Badge(p, status == "needs_review" ? AppStrings.Get("cook.disputed") : UiPrimitives.LocalizeStatus(status), tone)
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
