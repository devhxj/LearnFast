using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Editing;

namespace LearnFast.App.UI.Pages;

/// <summary>改课计划与历史。需要二次确认的计划在首次点击时仅记录待确认的计划号。</summary>
public sealed partial class MainPage
{
    private IReadOnlyList<CourseEditPlanPayload>? _plans;
    private IReadOnlyList<CourseCommitSummaryPayload>? _history;
    private IReadOnlyList<MergeConflictPayload> _conflicts = [];
    private CourseCommitDiffPayload? _diff;
    private string? _confirmPlan;

    private void CreatePlan(string instruction, string operation)
    {
        if (_runtime is null || ActiveCourseId is not { } id) { SetStatusAndRefresh(AppStrings.Get("action.no_course")); return; }
        RunUiAction(async () =>
        {
            await _runtime.CourseEdits.CreatePlanAsync(id, instruction, StudyState?.Topic.TopicId, requestedOperation: operation);
            if (ActiveCourseId == id) await OpenCourseAsync(id, TabCourseEdit);
        });
    }

    private void ApplyPlan(string planId, bool needsDouble)
    {
        if (_runtime is null || ActiveCourseId is not { } id || _plans?.FirstOrDefault(p => p.PlanId == planId) is not { } plan) return;
        if (needsDouble && _confirmPlan != planId)
        {
            _confirmPlan = planId;
            SetStatusAndRefresh(AppStrings.Get("edit.btn_apply_double"));
            return;
        }
        _confirmPlan = null;
        RunUiAction(async () =>
        {
            await _runtime.CourseEdits.ApplyPlanAsync(id, planId, plan.Items.Select(i => i.ItemId).ToHashSet(StringComparer.Ordinal), needsDouble);
            if (ActiveCourseId == id) await OpenCourseAsync(id, TabCourseEdit);
        });
    }

    private void ChangePlan(string planId, bool undo)
    {
        if (_runtime is null || ActiveCourseId is not { } id) return;
        RunUiAction(async () =>
        {
            IReadOnlyList<MergeConflictPayload> conflicts = [];
            if (undo) conflicts = (await _runtime.CourseEdits.UndoPlanAsync(id, planId)).Conflicts;
            else await _runtime.CourseEdits.AbandonPlanAsync(id, planId);
            if (ActiveCourseId != id) return;
            await OpenCourseAsync(id, TabCourseEdit);
            DispatchUi(() =>
            {
                if (ActiveCourseId != id) return;
                _conflicts = conflicts;
                _workflowVersion.Value++;
            });
        });
    }

    private void SelectCommit(string sha)
    {
        if (_runtime is null || ActiveCourseId is not { } id) return;
        _diff = _runtime.HistoryReader.GetCommitDiff(_runtime.CourseRepository.GetCourseDirectory(id), sha);
        _workflowVersion.Value++;
    }
}
