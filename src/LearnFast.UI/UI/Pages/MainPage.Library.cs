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
    private LibrarySearchResult? _matches;
    private CancellationTokenSource? _searching;
    private readonly State<string> _query = new(string.Empty);
    private int _openVersion;
    private int _libraryVersion;
    private int _searchFocus;
    private string? _mistakeTopic;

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

    private void RefreshPlan(bool render = true)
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
        _calendar = StudyCalendarBuilder.BuildEvents(_library, now, date, TimeZoneInfo.Local);
        if (render) _workflowVersion.Value++;
    }

    private async Task LoadLibraryAsync()
    {
        if (_runtime is null) return;
        var version = Interlocked.Increment(ref _libraryVersion);
        var repo = _runtime.CourseRepository;
        // 目录枚举和缓存命中的 JSON 反序列化都可能同步完成。批量读取期间不占用 UI 线程。
        var (pending, inputs, warning) = await Task.Run(async () =>
        {
            var runs = await repo.ListPendingSnapshotsAsync().ConfigureAwait(false);
            var list = new List<CoursePlanInput>();
            string? error = null;
            foreach (var id in repo.ListCourseIds())
            {
                try
                {
                    if (await repo.LoadManifestAsync(id).ConfigureAwait(false) is { } manifest && manifest.Id == id)
                        list.Add(new(manifest, await repo.LoadProgressAsync(id).ConfigureAwait(false), await repo.LoadReviewsAsync(id).ConfigureAwait(false)));
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
                {
                    // 旧刷新失败的提示也须经过版本检查，不能覆盖较新的选课状态。
                    error = $"{id} · {ex.Message}";
                }
            }
            return (runs, list, error);
        }).ConfigureAwait(false);
        DispatchUi(() =>
        {
            if (version != _libraryVersion) return;
            if (warning is not null) _statusBanner.Value = warning;
            _library = inputs;
            var firstLoad = !_libraryLoaded;
            _libraryLoaded = true;
            _pending = pending.Select(snapshot => new PendingRun(snapshot.Record, snapshot)).ToArray();
            // 生成任务完成时只更新使用课程列表、计划和日历的页面，保留其他页面的输入与滚动。
            // 首次加载还要通知桌面宿主，供首帧计时使用。真正切换当前课程仍通过 OpenCourseAsync 刷新。
            if (_library.Count > 0 || _course is not null) RefreshPlan(render: false);
            if ((firstLoad && OnPagePresented is not null) || ActiveTabId is TabCourses or TabCourseOverview or TabToday or TabReview or TabStats or TabPhase3 or TabCourseEdit)
                _workflowVersion.Value++;
            if (_course is null && StudyState is null && inputs.Count > 0)
                RunUiAction(() => OpenCourseAsync(inputs[0].Manifest.Id, null));
        });
    }

    /// <summary>异步选课，迟到的上一次读取不能覆盖更晚的用户选择。传入空页面仅恢复会话。</summary>
    public async Task OpenCourseAsync(string id, string? tab = TabStudy, string? topicId = null, string? lessonId = null,
        int? stepIndex = null, DailyPlanItemPayload? planItem = null)
    {
        EnsureInitializedFromProps();
        if (_runtime is not { } runtime) return;
        // 刷新课程库与手动选课可并发返回。自动恢复只可原子地占用首次打开的位置，不能在用户选择之后递增版本。
        if (tab is null && Interlocked.CompareExchange(ref _openVersion, 1, 0) != 0) return;
        var version = tab is null ? 1 : Interlocked.Increment(ref _openVersion);
        // 同一门课的总览和今日任务共用当前会话。也要递增选课版本，防止上一次慢读取覆盖本次导航。
        if ((planItem is not null || tab == TabCourseOverview) && tab is not null && _course is { } current && current.Manifest.Id == id)
        {
            DispatchUi(() =>
            {
                if (version != _openVersion) return;
                if (planItem is not null) ChangeStudyTask(() => current.OpenPlanItem(planItem, DateTimeOffset.UtcNow));
                _mistakeTopic = null;
                NavigateTo(tab);
            });
            return;
        }
        if (_course is { } previous)
        {
            if (_studySeconds > 0) SaveStudy();
            await previous.FlushAsync();
        }
        var publication = _lastPublication;
        // 新会话在 UI 采用之前完全由工作线程持有，包括题库索引、当日队列和历史对话。
        var workspace = await Task.Run(async () =>
        {
            var next = await CourseWorkspace.OpenAsync(runtime, id, DateTimeOffset.UtcNow).ConfigureAwait(false);
            if (planItem is not null) next.OpenPlanItem(planItem, DateTimeOffset.UtcNow);
            else if (topicId is not null && next.Topics.Any(t => t.TopicId == topicId))
            {
                next.SelectLesson(topicId, lessonId);
                if (stepIndex is { } index && next.Study is { } study && study.Lesson.Id == lessonId)
                    study.BrowseStep(index);
            }
            return next;
        }).ConfigureAwait(false);
        DispatchUi(() =>
        {
            if (version != _openVersion) return;
            StopReading();
            LeaveInput();
            CloseTutorInput();
            _focusedAnswer = null;
            _tutorFocused = false;
            if (_course?.Manifest.Id != workspace.Manifest.Id) ChangeInstruction(string.Empty);
            _course = workspace;
            // 从「可先学」点开到首次渲染期间可能又有主题就绪，接住在旧课程仍活跃时到达的通知。
            if (!ReferenceEquals(publication, _lastPublication)) RefreshPublishedCourse(workspace);
            if (_draftCourseId == id && _panel is { IsRunning: false }) _panel.SyncDisputes(workspace.Topics);
            _mistakeTopic = null;
            _liveFsrsFit = null;
            _runtime.Lifecycle.ActiveExam = workspace.Exam;
            _studyTutorSidebarOpen = false;
            _plans = null;
            _history = null;
            _diff = null;
            _confirmPlan = null;
            _conflicts = [];
            RefreshPlan();
            if (tab is not null) NavigateTo(tab);
            else if (_activeTab.Value == TabCourseEdit) LoadEditHistory();
        });
    }

    private void ChangeSearchQuery(string text)
    {
        if (text == _query.Value) return;
        _searching?.Cancel();
        _matches = null;
        _textRevision++;
        _query.Value = text;
    }

    /// <summary>每次提交使用独立令牌。清单读取、SQLite 和本地模型都在后台运行，迟到结果不能覆盖新查询。</summary>
    public async Task SearchAsync(string text)
    {
        if (_runtime is not { } runtime) return;
        _searching?.Cancel();
        ChangeSearchQuery(text);
        var courses = _library.Select(item => item.Manifest).ToArray();
        var current = _searching = new CancellationTokenSource();
        var token = current.Token;
        _matches = null;
        _workflowVersion.Value++;
        try
        {
            var result = await Task.Run(() => runtime.LibrarySearch.SearchAsync(courses, text, token), token);
            DispatchUi(() =>
            {
                if (current == _searching && !token.IsCancellationRequested) _matches = result;
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            DispatchUi(() =>
            {
                if (current == _searching)
                {
                    _searching = null;
                    _workflowVersion.Value++;
                }
                current.Dispose();
            });
        }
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

    private void Practice(IEnumerable<ExercisePayload>? exercises, StudyActivity activity = StudyActivity.Practice)
    {
        if (_course is null || exercises is null) return;
        var pool = exercises.ToList();
        if (pool.Count == 0) { SetStatusAndRefresh(AppStrings.Get("study.no_questions")); return; }
        _course.SetPractice(pool, activity);
        _studyTutorSidebarOpen = false;
        _focusedAnswer = null;
        NavigateTo(TabStudy);
    }
}
