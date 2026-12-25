using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Editing;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 增量改课与只读版本历史面板（M2.2）：支持提交改课指令、预览行级差异、审批应用、三方合并撤销与历史提交浏览。
/// </summary>
public sealed class CourseHistoryAndEditView : Component
{
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public string InstructionDraft { get; set; } = string.Empty;
    public string RequestedOperation { get; set; } = LearnFastDomainConstants.CourseEditOperations.AddExercise;
    public IReadOnlyList<CourseEditPlanPayload> Plans { get; init; } = [];
    public IReadOnlyList<CourseCommitSummaryPayload> Commits { get; init; } = [];
    public CourseCommitDiffPayload? SelectedDiff { get; init; }
    public IReadOnlyList<MergeConflictPayload> LastUndoConflicts { get; init; } = [];
    public Action<string, string>? OnCreatePlan { get; init; }
    public Action<string, bool>? OnApplyPlan { get; init; }
    public Action<string>? OnAbandonPlan { get; init; }
    public Action<string>? OnUndoPlan { get; init; }
    public Action<string>? OnSelectCommit { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };

        root.Children.Add(new Text(AppStrings.Get("edit.title")) { Style = $"font-size: 20px; font-weight: 700; color: {p.Ink};" });

        // 发起改课指令（真实多行 TextArea）
        var opRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        opRow.Children.Add(Pill(p, AppStrings.Get("edit.op_add_exercise"), RequestedOperation == LearnFastDomainConstants.CourseEditOperations.AddExercise, () =>
            RequestedOperation = LearnFastDomainConstants.CourseEditOperations.AddExercise));
        opRow.Children.Add(Pill(p, AppStrings.Get("edit.op_update_exercise"), RequestedOperation == LearnFastDomainConstants.CourseEditOperations.UpdateExercise, () =>
            RequestedOperation = LearnFastDomainConstants.CourseEditOperations.UpdateExercise));

        var input = new TextArea
        {
            Value = InstructionDraft,
            Placeholder = AppStrings.Get("edit.prompt_placeholder"),
            Style = $"min-height: 54px; padding: 8px 10px; border-radius: 6px; background-color: {p.Paper}; color: {p.Ink}; border: 1px solid {p.Border}; font-size: 13px;",
            OnInput = ev => InstructionDraft = ev.Value ?? string.Empty
        };

        root.Children.Add(new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 10px;",
            Children =
            {
                opRow,
                input,
                Btn(p, AppStrings.Get("edit.create_plan"), p.Indigo, () => OnCreatePlan?.Invoke(
                    string.IsNullOrWhiteSpace(InstructionDraft) ? AppStrings.Get("edit.default_instruction") : InstructionDraft,
                    RequestedOperation))
            }
        });

        if (LastUndoConflicts.Count > 0)
        {
            root.Children.Add(new Div
            {
                Style = $"padding: 12px 14px; border-radius: 8px; background-color: {p.Card}; border: 1px solid {p.Cinnabar}; display: flex; flex-direction: column; gap: 4px;",
                Children =
                {
                    new Text(AppStrings.Format("edit.conflict_banner", LastUndoConflicts.Count)) { Style = $"font-size: 13px; font-weight: 600; color: {p.Cinnabar};" },
                    new Text(string.Join("；", LastUndoConflicts.Select(c => $"{c.RelativePath}:{c.StartLine} {c.Reason}"))) { Style = $"font-size: 12px; color: {p.Ink};" }
                }
            });
        }

        // 计划列表与差异预览
        foreach (var plan in Plans)
        {
            var card = new Div
            {
                Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;",
                Children =
                {
                    new Text($"{plan.PlanId} · {plan.Status} · {plan.UserInstruction}") { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" }
                }
            };

            foreach (var item in plan.Items)
            {
                card.Children.Add(new Text($"{item.Operation} · {item.Summary} [{item.Status}]") { Style = $"font-size: 12px; color: {p.Indigo};" });
                foreach (var diffLine in item.DiffLines.Take(12))
                {
                    var color = diffLine.StartsWith('+') ? p.Moss : diffLine.StartsWith('-') ? p.Cinnabar : p.MutedInk;
                    card.Children.Add(new Text(diffLine) { Style = $"font-size: 11px; color: {color};" });
                }
            }

            var actions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
            if (plan.Status is LearnFastDomainConstants.CourseEditPlanStatuses.AwaitingApproval or LearnFastDomainConstants.CourseEditPlanStatuses.Partial)
            {
                var needsDouble = plan.HasUntrustedInput || plan.Items.Any(i => i.Operation is not (LearnFastDomainConstants.CourseEditOperations.AddExercise or LearnFastDomainConstants.CourseEditOperations.AddCard));
                actions.Children.Add(Btn(p, needsDouble ? AppStrings.Get("edit.btn_apply_double") : AppStrings.Get("edit.btn_apply"), needsDouble ? p.Cinnabar : p.Moss, () => OnApplyPlan?.Invoke(plan.PlanId, needsDouble)));
                actions.Children.Add(Btn(p, AppStrings.Get("edit.btn_abandon"), p.MutedInk, () => OnAbandonPlan?.Invoke(plan.PlanId)));
            }
            else if (plan.Status == LearnFastDomainConstants.CourseEditPlanStatuses.Completed)
            {
                actions.Children.Add(Btn(p, AppStrings.Get("edit.btn_undo"), p.Ochre, () => OnUndoPlan?.Invoke(plan.PlanId)));
            }

            card.Children.Add(actions);
            root.Children.Add(card);
        }

        // 只读版本历史
        var historyCard = new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;",
            Children = { new Text(AppStrings.Get("edit.history_title")) { Style = $"font-size: 15px; font-weight: 700; color: {p.Ink};" } }
        };

        if (Commits.Count == 0)
        {
            historyCard.Children.Add(new Text(AppStrings.Get("edit.no_commits")) { Style = $"font-size: 12px; color: {p.MutedInk};" });
        }
        else
        {
            foreach (var c in Commits)
            {
                historyCard.Children.Add(new Div
                {
                    Style = $"padding: 6px 10px; border-radius: 6px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer;",
                    OnClick = _ => OnSelectCommit?.Invoke(c.Sha),
                    Children = { new Text($"{c.ShortSha} · {c.Message}") { Style = $"font-size: 12px; color: {p.Ink};" } }
                });
            }
        }

        if (SelectedDiff is not null)
        {
            historyCard.Children.Add(new Text(AppStrings.Format("edit.diff_preview", SelectedDiff.Message)) { Style = $"font-size: 12px; font-weight: 600; color: {p.Indigo};" });
            foreach (var line in SelectedDiff.DiffLines.Take(20))
            {
                historyCard.Children.Add(new Text(line) { Style = $"font-size: 11px; color: {p.MutedInk};" });
            }
        }

        root.Children.Add(historyCard);
        return root;
    }

    private static Node Pill(ThemePalette p, string text, bool active, Action onClick) => new Div
    {
        Style = $"padding: 4px 10px; border-radius: 6px; cursor: pointer; background-color: {(active ? p.Indigo : p.Paper)}; border: 1px solid {(active ? p.Indigo : p.Border)};",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {(active ? p.Card : p.Ink)};" } }
    };

    private static Node Btn(ThemePalette p, string text, string bg, Action onClick) => new Div
    {
        Style = $"padding: 6px 12px; border-radius: 6px; background-color: {bg}; cursor: pointer;",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {p.Card};" } }
    };
}
