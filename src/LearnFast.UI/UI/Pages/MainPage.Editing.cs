using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Editing;
using LearnFast.Core.Cook;
using LearnFast.Infrastructure.Cook;
using End = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.App.UI.Pages;

/// <summary>改课计划与历史。审批期间保留学习会话，回写只接受同一工作区的最新读取。</summary>
public sealed partial class MainPage
{
    private IReadOnlyList<CourseEditPlanPayload>? _plans;
    private IReadOnlyList<CourseCommitSummaryPayload>? _history;
    private IReadOnlyList<MergeConflictPayload> _conflicts = [];
    private CourseCommitDiffPayload? _diff;
    private CourseEditPlanPayload? _confirmPlan;
    private int _editReadVersion;
    private int _diffVersion;
    private CourseWorkspace? _planningCourse;

    private CourseWorkspace? _readingHistory;

    /// <summary>历史记录可能包含很多次改课前后的完整主题。只在进入编辑页时核对并重算差异，不阻塞打开课文。</summary>
    private void LoadEditHistory()
    {
        if (_runtime is not { } runtime || _course is not { } course || _plans is not null || _readingHistory == course) return;
        _readingHistory = course;
        var id = course.Manifest.Id;
        RunUiAction(async () =>
        {
            try
            {
                var (plans, history) = await Task.Run(async () =>
                {
                    var plans = await runtime.CourseEdits.ListPlansAsync(id).ConfigureAwait(false);
                    return (plans, runtime.HistoryReader.ListCommits(runtime.CourseRepository.GetCourseDirectory(id)));
                }).ConfigureAwait(false);
                DispatchUi(() =>
                {
                    // 已完成审批触发的刷新优先，旧查询不能覆盖当前预览。
                    if (_course != course || _plans is not null) return;
                    _plans = plans;
                    _history = history;
                    _workflowVersion.Value++;
                });
            }
            finally { DispatchUi(() => { if (_readingHistory == course) _readingHistory = null; }); }
        });
    }

    private void CreatePlan(string instruction, string operation, string topicId, CourseEditOptions options)
    {
        if (_runtime is not { } runtime) return;
        PreviewChange(course => runtime.CourseEdits.CreatePlanAsync(course.Manifest.Id, instruction, topicId,
            requestedOperation: operation, options: options));
    }

    private void ResolveExercise(ExerciseResolution request, string title)
    {
        if (_runtime is not { } runtime) return;
        PreviewChange(async course =>
        {
            try
            {
                var plan = await runtime.CourseEdits.CreateReviewPlanAsync(course.Manifest.Id, request, title).ConfigureAwait(false);
                if (plan is null) Notify("edit.review_no_agreement");
            }
            catch (InvalidDataException) { Notify("edit.review_invalid"); }
            catch (RecheckStoppedException ex)
            {
                Notify(ex.Reason switch
                {
                    End.Timeout => "cook.timeout", End.MaxIterations => "cook.max_iterations", End.RateLimited => "cook.rate_limited",
                    End.Paused => "cook.paused", _ => "cook.interrupted"
                });
            }
            void Notify(string key) => DispatchUi(() => { if (_course == course) SetStatusAndRefresh(AppStrings.Get(key)); });
        });
    }

    private void PreviewChange(Func<CourseWorkspace, Task> create)
    {
        if (_runtime is null || _course is not { } course) { SetStatusAndRefresh(AppStrings.Get("action.no_course")); return; }
        if (_planningCourse == course) return;
        _planningCourse = course;
        _workflowVersion.Value++;
        RunUiAction(async () =>
        {
            try
            {
                await create(course);
                await RefreshEditsAsync(course);
            }
            finally
            {
                DispatchUi(() =>
                {
                    if (_planningCourse != course) return;
                    _planningCourse = null;
                    _workflowVersion.Value++;
                });
            }
        });
    }

    private void ApplyPlan(string planId, bool needsDouble)
    {
        if (_runtime is null || _course is not { } course || _plans?.FirstOrDefault(p => p.PlanId == planId) is not { } plan) return;
        if (needsDouble && !ReferenceEquals(_confirmPlan, plan))
        {
            _confirmPlan = plan;
            SetStatusAndRefresh(AppStrings.Get("edit.confirm_warning"));
            return;
        }
        _confirmPlan = null;
        RunUiAction(async () =>
        {
            var result = await _runtime.CourseEdits.ApplyPlanAsync(course.Manifest.Id, planId,
                plan.Items.Select(i => i.ItemId).ToHashSet(StringComparer.Ordinal), needsDouble, preview: plan);
            await RefreshEditsAsync(course, result.Items.FirstOrDefault(i => i.ErrorMessage is not null)?.ErrorMessage);
        });
    }

    private void ChangePlan(string planId, bool undo)
    {
        if (_runtime is null || _course is not { } course) return;
        RunUiAction(async () =>
        {
            if (undo)
            {
                var result = await _runtime.CourseEdits.UndoPlanAsync(course.Manifest.Id, planId);
                await RefreshEditsAsync(course, result.Message, result.Conflicts);
            }
            else
            {
                await _runtime.CourseEdits.AbandonPlanAsync(course.Manifest.Id, planId);
                await RefreshEditsAsync(course);
            }
        });
    }

    /// <summary>导师保存题目、改目标与改课页复用同一个刷新入口。刷新不会切页或重新加载私人草稿。</summary>
    private async Task RefreshEditsAsync(CourseWorkspace course, string? message = null, IReadOnlyList<MergeConflictPayload>? conflicts = null)
    {
        if (_runtime is not { } runtime || _course != course) return;
        var version = Interlocked.Increment(ref _editReadVersion);
        var id = course.Manifest.Id;
        var ((manifest, topics), plans, history) = await Task.Run(async () =>
        {
            var content = await CourseWorkspace.ReadContentAsync(runtime.CourseRepository, id).ConfigureAwait(false);
            var latest = await runtime.CourseEdits.ListPlansAsync(id).ConfigureAwait(false);
            return (content, latest, runtime.HistoryReader.ListCommits(runtime.CourseRepository.GetCourseDirectory(id)));
        }).ConfigureAwait(false);
        DispatchUi(() =>
        {
            if (_course != course || version != _editReadVersion) return;
            // 刷新后播放器和课文节点重新绑定。先停止旧旁白，避免新课文仍播放旧内容。
            StopReading();
            course.RefreshContent(manifest, topics, DateTimeOffset.UtcNow);
            if (_draftCourseId == id) _panel?.SyncDisputes(topics);
            if (_focusedAnswer is { } card && !course.Practice.Contains(card)) _focusedAnswer = null;
            _plans = plans;
            _history = history;
            _confirmPlan = null;
            _conflicts = conflicts ?? [];
            if (message is not null) _statusBanner.Value = message;
            RefreshPlan();
        });
    }

    private void SelectCommit(string sha)
    {
        if (_runtime is not { } runtime || _course is not { } course) return;
        var version = ++_diffVersion;
        var id = course.Manifest.Id;
        _diff = null;
        _workflowVersion.Value++;
        RunUiAction(async () =>
        {
            var diff = await Task.Run(() => runtime.HistoryReader.GetCommitDiff(
                runtime.CourseRepository.GetCourseDirectory(id), sha)).ConfigureAwait(false);
            DispatchUi(() =>
            {
                if (_course != course || version != _diffVersion) return;
                _diff = diff;
                _workflowVersion.Value++;
            });
        });
    }
}
