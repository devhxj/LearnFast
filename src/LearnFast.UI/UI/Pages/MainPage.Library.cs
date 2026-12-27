using AwAUI.UI;
using AwAUI.Threading;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Phase3;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Calendar;
using LearnFast.Core.Scheduling;

namespace LearnFast.App.UI.Pages;

/// <summary>课程库只读取清单与进度，用户选课后才装载题库、课次与历史。</summary>
public sealed partial class MainPage
{
    private IDispatcher? _dispatcher;
    private CourseWorkspace? _course;
    private IReadOnlyList<CoursePlanInput> _library = [];
    private LearningStatsPayload? _stats;
    private IReadOnlyList<CalendarEventPayload>? _calendar;
    private DailyPlanPayload? _plan;
    private IReadOnlyList<RetrievalHit>? _hits;
    private readonly State<string> _query = new(string.Empty);
    private int _openVersion;
    private int _libraryVersion;
    private int _searchVersion;

    private void FinishOnboarding()
    {
        if (_runtime is { } runtime)
            RunBackgroundSave(() => runtime.SaveOnboardingAsync(runtime.Onboarding with { Completed = true, CurrentStep = 5 }));
        NavigateTo(TabToday);
    }

    private void ChangeBudget(int minutes)
    {
        if (_runtime is null) return;
        RunBackgroundSave(() => _runtime.SaveBudgetAsync(minutes));
        RefreshPlan();
    }

    private void RefreshPlan()
    {
        if (_runtime is null) return;
        var now = DateTimeOffset.UtcNow;
        var date = CourseWorkspace.LocalDate(now);
        if (_course is { } course)
        {
            var progress = course.Progress;
            _stats = LearningStatsCalculator.Compute(course.Manifest, progress, _runtime.Mastery, now, date,
                progress.TotalAttempts, progress.CorrectAttempts);
            _library = _library.Where(i => i.Manifest.Id != course.Manifest.Id).Prepend(course.Snapshot).ToArray();
        }
        _plan = _runtime.DailyPlan.BuildPlan(_library, now, date, _runtime.Settings.DailyStudyBudgetMinutes);
        _calendar = StudyCalendarBuilder.BuildEvents(_library, now, date);
        _workflowVersion.Value++;
    }

    private async Task LoadLibraryAsync()
    {
        if (_runtime is null) return;
        var version = Interlocked.Increment(ref _libraryVersion);
        var repo = _runtime.CourseRepository;
        var pending = await repo.ListPendingRunsAsync();
        var inputs = new List<CoursePlanInput>();
        foreach (var id in repo.ListCourseIds())
        {
            try
            {
                if (await repo.LoadManifestAsync(id) is { } manifest && manifest.Id == id)
                    inputs.Add(new(manifest, await repo.LoadProgressAsync(id), await repo.LoadReviewsAsync(id)));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                // 单个损坏的包不能阻止用户访问其他课程。
                SetStatusAndRefresh($"{id} · {ex.Message}");
            }
        }
        DispatchUi(() =>
        {
            if (version != _libraryVersion) return;
            _library = inputs;
            _pending = pending;
            _workflowVersion.Value++;
            if (_library.Count > 0 || _course is not null) RefreshPlan();
            if (_course is null && _openVersion == 0 && StudyState is null && inputs.Count > 0)
                RunUiAction(() => OpenCourseAsync(inputs[0].Manifest.Id, null));
        });
    }

    /// <summary>异步选课，迟到的上一次读取不能覆盖更晚的用户选择。传入空页面仅恢复会话。</summary>
    public async Task OpenCourseAsync(string id, string? tab = TabStudy, string? topicId = null)
    {
        EnsureInitializedFromProps();
        if (_runtime is null) return;
        var version = Interlocked.Increment(ref _openVersion);
        if (_course is { } previous)
        {
            if (_studySeconds > 0) SaveStudy();
            await previous.FlushAsync();
        }
        var workspace = await CourseWorkspace.OpenAsync(_runtime, id, DateTimeOffset.UtcNow);
        if (topicId is not null && workspace.Topics.Any(t => t.TopicId == topicId))
            workspace.SelectLesson(topicId, null);
        var plans = await _runtime.CourseEdits.ListPlansAsync(id);
        var history = _runtime.HistoryReader.ListCommits(_runtime.CourseRepository.GetCourseDirectory(id));
        DispatchUi(() =>
        {
            if (version != _openVersion) return;
            _course = workspace;
            _runtime.Lifecycle.ActiveExam = workspace.Exam;
            _studyTutorSidebarOpen = false;
            _plans = plans;
            _history = history;
            _diff = null;
            _confirmPlan = null;
            _conflicts = [];
            RefreshPlan();
            if (tab is not null) NavigateTo(tab);
        });
    }

    private async Task SearchAsync(string text)
    {
        if (_runtime is null) return;
        var version = Interlocked.Increment(ref _searchVersion);
        var results = new List<RetrievalHit>();
        _query.Value = text;
        foreach (var course in _library)
        {
            var hits = await _runtime.RetrievalService.SearchAsync(course.Manifest.Id, text);
            results.AddRange(hits.Select(h => h with { HeadingPath = $"{course.Manifest.Title} · {h.HeadingPath}" }));
        }
        DispatchUi(() =>
        {
            if (version != _searchVersion) return;
            _hits = results.OrderByDescending(h => h.Score).ToArray();
            _workflowVersion.Value++;
        });
    }

    private void ReviewCard(int? rating)
    {
        if (ReviewState is not { } review) return;
        var now = DateTimeOffset.UtcNow;
        var log = rating.HasValue ? review.RateCurrent(rating.Value, now) : review.UndoLast(now);
        if (log is not null && _course is { } course)
        {
            RunBackgroundSave(() => course.SaveReviewAsync(log));
            RefreshPlan();
        }
        _workflowVersion.Value++;
    }

    private void Practice(IEnumerable<ExercisePayload>? exercises)
    {
        if (_course is null || exercises is null) return;
        var pool = exercises.ToList();
        if (pool.Count == 0) return;
        _course.SelectLesson(pool[0].TopicId, null);
        _course.SetPractice(pool);
        NavigateTo(TabStudy);
    }
}
