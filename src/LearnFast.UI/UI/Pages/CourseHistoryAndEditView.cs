using AwAUI.UI;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Editing;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 增量改课与只读版本历史面板（M2.2）：分段切换操作类型、整齐差异预览块与细线只读提交记录列表。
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
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };

        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("edit.title")));

        var opSwitch = UiPrimitives.SegmentedControl(p, layout,
        [
            new(AppStrings.Get("edit.op_add_exercise"), RequestedOperation == LearnFastDomainConstants.CourseEditOperations.AddExercise, () =>
                RequestedOperation = LearnFastDomainConstants.CourseEditOperations.AddExercise),
            new(AppStrings.Get("edit.op_update_exercise"), RequestedOperation == LearnFastDomainConstants.CourseEditOperations.UpdateExercise, () =>
                RequestedOperation = LearnFastDomainConstants.CourseEditOperations.UpdateExercise)
        ]);

        var input = new TextArea
        {
            Value = InstructionDraft,
            Placeholder = AppStrings.Get("edit.prompt_placeholder"),
            Style = $"min-height: 60px; padding: 10px 12px; border-radius: 8px; background-color: {p.Paper}; color: {p.Ink}; border: 1px solid {p.Border}; font-size: 13px; width: 100%; box-sizing: border-box;",
            OnInput = ev => InstructionDraft = ev.Value ?? string.Empty
        };

        root.Children.Add(UiPrimitives.SectionCard(
            p,
            layout,
            children:
            [
                opSwitch,
                input,
                UiPrimitives.Button(p, layout, AppStrings.Get("edit.create_plan"), UiButtonVariant.Primary, () => OnCreatePlan?.Invoke(
                    string.IsNullOrWhiteSpace(InstructionDraft) ? AppStrings.Get("edit.default_instruction") : InstructionDraft,
                    RequestedOperation))
            ]));

        if (LastUndoConflicts.Count > 0)
        {
            var conflictText = AppStrings.Format("edit.conflict_banner", LastUndoConflicts.Count)
                + " · "
                + string.Join(" / ", LastUndoConflicts.Select(c => $"{c.RelativePath}:{c.StartLine} {c.Reason}"));
            root.Children.Add(UiPrimitives.AlertBanner(p, conflictText, UiTone.Danger));
        }

        // 计划列表与差异预览
        foreach (var plan in Plans)
        {
            var planNodes = new List<Node>();
            foreach (var item in plan.Items)
            {
                var diffBox = new Div
                {
                    Style = $"padding: 10px 12px; border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 4px; width: 100%; box-sizing: border-box;"
                };
                diffBox.Children.Add(new Text($"{item.Operation} · {item.Summary} [{item.Status}]")
                {
                    Style = $"font-size: 12px; font-weight: 600; color: {p.Indigo};"
                });
                foreach (var diffLine in item.DiffLines.Take(12))
                {
                    var color = diffLine.StartsWith('+') ? p.MossText : diffLine.StartsWith('-') ? p.Cinnabar : p.MutedInk;
                    diffBox.Children.Add(new Text(diffLine) { Style = $"font-size: 11px; color: {color}; line-height: 1.45;" });
                }

                planNodes.Add(diffBox);
            }

            var actions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 8px;" };
            if (plan.Status is LearnFastDomainConstants.CourseEditPlanStatuses.AwaitingApproval or LearnFastDomainConstants.CourseEditPlanStatuses.Partial)
            {
                var needsDouble = plan.HasUntrustedInput || plan.Items.Any(i => i.Operation is not (LearnFastDomainConstants.CourseEditOperations.AddExercise or LearnFastDomainConstants.CourseEditOperations.AddCard));
                actions.Children.Add(UiPrimitives.Button(p, layout, needsDouble ? AppStrings.Get("edit.btn_apply_double") : AppStrings.Get("edit.btn_apply"), needsDouble ? UiButtonVariant.TintDanger : UiButtonVariant.Success, () => OnApplyPlan?.Invoke(plan.PlanId, needsDouble), compact: true));
                actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("edit.btn_abandon"), UiButtonVariant.Secondary, () => OnAbandonPlan?.Invoke(plan.PlanId), compact: true));
            }
            else if (plan.Status == LearnFastDomainConstants.CourseEditPlanStatuses.Completed)
            {
                actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("edit.btn_undo"), UiButtonVariant.TintWarning, () => OnUndoPlan?.Invoke(plan.PlanId), compact: true));
            }

            if (actions.Children.Count > 0)
            {
                planNodes.Add(actions);
            }

            root.Children.Add(UiPrimitives.SectionCard(
                p,
                layout,
                title: plan.UserInstruction,
                subtitle: plan.PlanId,
                headerRight: UiPrimitives.Badge(p, plan.Status, plan.Status == LearnFastDomainConstants.CourseEditPlanStatuses.Completed ? UiTone.Success : UiTone.Info),
                children: planNodes.ToArray()));
        }

        // 只读版本历史
        var historyNodes = new List<Node>();
        if (Commits.Count == 0)
        {
            historyNodes.Add(new Text(AppStrings.Get("edit.no_commits")) { Style = $"font-size: 13px; color: {p.MutedInk};" });
        }
        else
        {
            var commitRows = Commits.Select<CourseCommitSummaryPayload, Node>(c => new Div
            {
                Style = "padding: 10px 14px; cursor: pointer; display: flex; flex-direction: row; align-items: center; gap: 10px; width: 100%; box-sizing: border-box;",
                OnClick = _ => OnSelectCommit?.Invoke(c.Sha),
                Children =
                {
                    UiPrimitives.Badge(p, c.ShortSha, UiTone.Neutral),
                    new Text(c.Message) { Style = $"font-size: 13px; color: {p.Ink}; flex: 1;" }
                }
            }).ToList();
            historyNodes.Add(UiPrimitives.HairlineList(p, commitRows));
        }

        if (SelectedDiff is not null)
        {
            var diffPreview = new Div
            {
                Style = $"padding: 12px 14px; border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 4px; width: 100%; box-sizing: border-box;",
                Children =
                {
                    new Text(AppStrings.Format("edit.diff_preview", SelectedDiff.Message)) { Style = $"font-size: 12px; font-weight: 600; color: {p.Indigo};" }
                }
            };
            foreach (var line in SelectedDiff.DiffLines.Take(20))
            {
                var color = line.StartsWith('+') ? p.MossText : line.StartsWith('-') ? p.Cinnabar : p.MutedInk;
                diffPreview.Children.Add(new Text(line) { Style = $"font-size: 11px; color: {color}; line-height: 1.45;" });
            }

            historyNodes.Add(diffPreview);
        }

        root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("edit.history_title"), children: historyNodes.ToArray()));
        return root;
    }
}
