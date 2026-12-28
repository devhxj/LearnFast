using LearnFast.App.Composition;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Exercises;
using LearnFast.Core.Scheduling;
using LearnFast.Infrastructure.Enhancers;

namespace LearnFast.App.State;

/// <summary>一次打开的课程。页面共享同一个进度、题库和复习队列，切课时整体替换。</summary>
public sealed partial class CourseWorkspace
{
    private readonly DesktopAppRuntime _runtime;
    private Dictionary<string, ExercisePayload> _exercises;
    private readonly SemaphoreSlim _writes = new(1, 1);
    private readonly Stack<(string TopicId, TopicMasteryPayload? Before, TopicMasteryPayload After)> _reviewEvidence = new();

    private CourseWorkspace(DesktopAppRuntime runtime, CoursePlanInput input, IReadOnlyList<TopicFilePayload> topics,
        ExamInstancePayload? exam, DateTimeOffset now)
    {
        _runtime = runtime;
        Manifest = input.Manifest;
        Topics = topics;
        Progress = input.Progress;
        _exercises = topics.SelectMany(t => t.Exercises).ToDictionary(e => e.Id, StringComparer.Ordinal);
        var cards = topics.SelectMany(t => t.Cards).ToDictionary(c => c.Id, StringComparer.Ordinal);
        var snapshot = input.Reviews with
        {
            Cards = cards.Keys.ToDictionary(id => id, id => input.Reviews.Cards.GetValueOrDefault(id)
                ?? new FsrsCardStatePayload { CardId = id, DueUtc = now }, StringComparer.Ordinal)
        };
        Review = new ReviewSessionState(cards, snapshot, runtime.Fsrs);
        Review.LoadDailyQueue(now, LocalDate(now));
        Tutor = new TutorPageState { CourseId = Manifest.Id, CourseTitle = Manifest.Title, Grading = runtime.Grading };
        SelectLesson(Progress.LastTopicId, Progress.LastLessonId);
        if (exam is not null && exam.QuestionIds.All(id => exam.QuestionSnapshot?.ContainsKey(id) == true ||
            _exercises.ContainsKey(id) || (exam.Status == "submitted" && exam.Results.ContainsKey(id))))
        {
            Exam = new ExamSessionState(exam, _exercises);
            if (exam.Status == "submitted") Exam.Submit(runtime.Grading);
        }
    }

    public CourseManifestPayload Manifest { get; private set; }
    /// <summary>仅缓存活动课程的缩略图。切页和动画帧不访问磁盘，也不保留原图字节。</summary>
    public PagePreviewPixels? Cover { get; private set; }
    public IReadOnlyList<TopicFilePayload> Topics { get; private set; }
    public ProgressPayload Progress { get; private set; }
    public StudyPageState? Study { get; private set; }
    public ReviewSessionState Review { get; }
    public TutorPageState Tutor { get; }
    public ExamSessionState? Exam { get; private set; }
    private ExamPlan? _nextExam;

    /// <summary>预览和开考共享种子与试卷。查看预览不会覆盖未交卷草稿或已提交报告。</summary>
    public ExamPlan NextExam => _nextExam ??= ExamPlanner.Plan("current", Manifest, _exercises.Values, Random.Shared.Next());
    public CoursePlanInput Snapshot => new(Manifest, Progress, Review.Snapshot);

    public static string LocalDate(DateTimeOffset now) =>
        now.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static async Task<CourseWorkspace> OpenAsync(DesktopAppRuntime runtime, string id, DateTimeOffset now)
    {
        var repo = runtime.CourseRepository;
        await runtime.CourseEdits.RecoverIncompleteUndosAsync(id);
        var (manifest, topics) = await ReadContentAsync(repo, id);
        var input = new CoursePlanInput(manifest, await repo.LoadProgressAsync(id), await repo.LoadReviewsAsync(id));
        var workspace = new CourseWorkspace(runtime, input, topics, await repo.LoadExamAsync(id, "current"), now);
        if (manifest.CoverSha256 is { } digest)
            workspace.Cover = (await CourseArtwork.TryLoadAsync(repo.GetCourseDirectory(id), digest).ConfigureAwait(false))?.Preview;
        workspace.Tutor.LoadConversations(await runtime.TutorConversations.ListAsync(id));
        return workspace;
    }

    /// <summary>只读课程内容，不触碰可能有待写操作的进度、考试草稿与对话。</summary>
    public static async Task<(CourseManifestPayload Manifest, IReadOnlyList<TopicFilePayload> Topics)> ReadContentAsync(
        ICourseRepository repo, string id)
    {
        var manifest = await repo.LoadManifestAsync(id) ?? throw new FileNotFoundException(id);
        if (manifest.Id != id) throw new InvalidDataException(nameof(manifest.Id));
        var topics = new List<TopicFilePayload>();
        foreach (var item in manifest.Topics)
        {
            if (item.Status == LearnFastDomainConstants.TopicStatuses.NeedsReview) continue;
            var topic = await repo.LoadTopicAsync(id, item.Id);
            if (topic is not null && topic.TopicId == item.Id) topics.Add(topic);
        }
        return (manifest, topics);
    }

    // JSON 往返后数组的引用会变，record 的默认相等不能用于判断未改动的题目、卡片或课堂问题。
    internal static bool SameContent<T>(T first, T second, JsonTypeInfo<T> type) =>
        ReferenceEquals(first, second) || JsonSerializer.Serialize(first, type) == JsonSerializer.Serialize(second, type);

    /// <summary>在 UI 线程采用编辑后的快照。已开考的试卷、复习历史、导师对话和未修改题目的草稿仍属于原会话。</summary>
    public void RefreshContent(CourseManifestPayload manifest, IReadOnlyList<TopicFilePayload> topics, DateTimeOffset now)
    {
        if (manifest.Id != Manifest.Id) throw new ArgumentException(nameof(manifest));
        var exercises = topics.SelectMany(t => t.Exercises).ToDictionary(e => e.Id, StringComparer.Ordinal);
        var cards = topics.SelectMany(t => t.Cards).ToDictionary(c => c.Id, StringComparer.Ordinal);
        if (Review.CurrentCard is { } visible && cards.TryGetValue(visible.Id, out var current)
            && SameContent(visible, current, ContractsJsonContext.Default.CardPayload))
            cards[visible.Id] = visible;
        _exercises = exercises;
        _nextExam = null;
        if (Manifest.CoverSha256 != manifest.CoverSha256) Cover = null;
        Manifest = manifest;
        Topics = topics;
        Tutor.CourseTitle = manifest.Title;
        Review.RefreshCatalog(cards, now);
        var topic = topics.FirstOrDefault(t => t.TopicId == (Study?.Topic.TopicId ?? Tutor.ActiveTopicId));
        if (topic is null || Study is { } active && topic.Lessons.All(l => l.Id != active.Lesson.Id))
        {
            SelectLesson(topic?.TopicId, null);
            return;
        }
        if (Study is { } study)
            study.RefreshLesson(manifest, topic, topic.Lessons.First(l => l.Id == study.Lesson.Id));
        var previous = _lessonCards.ToDictionary(c => c.Exercise.Id, StringComparer.Ordinal);
        _variant = null;
        _lessonCards = LessonPool(topic, Study?.Lesson).Select(e => previous.TryGetValue(e.Id, out var card)
                && SameContent(card.Exercise, e, ContractsJsonContext.Default.ExercisePayload) ? card : new(e, _runtime.Grading))
            .ToList();
        if (Activity == StudyActivity.Lesson && Tutor.ExerciseContextId is { } context && !Practice.Any(c => previous.GetValueOrDefault(context) == c))
            Tutor.SetHintContext(null);
    }

    /// <summary>加载已有书签或选定课次。增量改课删除当前课次时回到本主题第一课。</summary>
    public void SelectLesson(string? topicId, string? lessonId)
    {
        ReturnToLesson();
        _variant = null;
        var topic = Topics.FirstOrDefault(t => t.TopicId == topicId) ?? Topics.FirstOrDefault();
        if (topic is null)
        {
            Study = null;
            Tutor.ActiveTopicId = null;
            Tutor.SetHintContext(null);
            _lessonCards = [];
            return;
        }
        var lesson = topic.Lessons.FirstOrDefault(l => l.Id == lessonId) ?? topic.Lessons.FirstOrDefault();
        Study = lesson is null ? null : new StudyPageState(Manifest, topic, lesson, Progress);
        Tutor.SetHintContext(null);
        Tutor.ActiveTopicId = topic.TopicId;
        _lessonCards = LessonPool(topic, lesson).Select(e => new ExerciseCardState(e, _runtime.Grading)).ToList();
    }

    private static IEnumerable<ExercisePayload> LessonPool(TopicFilePayload topic, LessonPayload? lesson) =>
        topic.Exercises.Where(e => (lesson?.ExerciseIds is not { Count: > 0 } ids || ids.Contains(e.Id)) && ExerciseEligibility.CanPractice(e));

    public IReadOnlyList<MistakeBookViewItemPayload> Mistakes(DateTimeOffset now) =>
        Progress.MistakeBook.Values.OrderBy(m => m.NextDueUtc).Select(m =>
            new MistakeBookViewItemPayload(m.ExerciseId, m.TopicId, m.StageIndex,
                MistakeBookManager.GetStageIntervalDays(m.StageIndex), m.WrongCount, m.NextDueUtc,
                m.NextDueUtc <= now, ResolveMistake(m)?.Prompt ?? m.ExerciseId)).ToList();

    public void StartExam()
    {
        if (Exam?.Instance.Status is "in_progress" or "grading") return;
        if (NextExam.Instance.QuestionIds.Count == 0) return;
        // 报告推荐需要看到未抽入试卷的同类题，作答与评分仍严格限于 QuestionIds。
        Exam = new ExamSessionState(NextExam.Instance, _exercises);
        _nextExam = null;
    }

    public void RecordGrade(ExercisePayload exercise, GradingResult result, bool hint, string context, DateTimeOffset now)
    {
        if (result.Outcome == LearnFastDomainConstants.GradingOutcomes.FormatError) return;
        var correct = result.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct;
        var mastery = new Dictionary<string, TopicMasteryPayload>(Progress.TopicMastery, StringComparer.Ordinal);
        mastery[exercise.TopicId] = _runtime.Mastery.RecordAttempt(mastery.GetValueOrDefault(exercise.TopicId) ?? new(),
            result.Score, exercise.Difficulty, hint, context, now);
        // 预习猜测可触发重讲、错题和低权重的学习证据，但不混入正式练习与考试的正确率。
        var graded = context != "ask";
        var next = Progress with { TopicMastery = mastery, TotalAttempts = Progress.TotalAttempts + (graded ? 1 : 0),
            CorrectAttempts = Progress.CorrectAttempts + (graded && correct ? 1 : 0) };
        Progress = MistakeBookManager.RecordAttempt(next, exercise, correct, hint, now);
        if (context == "practice")
            Progress = AdaptiveExerciseSelector.Record(Progress, exercise, correct && !hint);
    }

    public async Task FlushAsync()
    {
        await _writes.WaitAsync().ConfigureAwait(false);
        _writes.Release();
    }

    public Task SaveStudyAsync(int elapsedSeconds = 0)
    {
        if (elapsedSeconds > 0)
        {
            var times = new Dictionary<string, int>(Progress.DailyStudySeconds, StringComparer.Ordinal);
            var today = LocalDate(DateTimeOffset.UtcNow);
            times[today] = times.GetValueOrDefault(today) + elapsedSeconds;
            Progress = Progress with { DailyStudySeconds = times };
        }
        if (Activity == StudyActivity.Lesson && Study is { Mode: StudyWalkMode.Guided } study)
        {
            Progress = Progress with
            {
                LastTopicId = study.Topic.TopicId, LastLessonId = study.Lesson.Id, LastStepIndex = study.CurrentStepIndex,
                ConceptStates = new(Progress.ConceptStates, StringComparer.Ordinal) { [study.Lesson.Id] = study.ConceptState }
            };
        }
        var snapshot = Progress;
        return PersistAsync(() => _runtime.CourseRepository.SaveProgressAsync(Manifest.Id, snapshot));
    }

    public Task SaveExamAsync()
    {
        var snapshot = Exam?.Instance;
        return snapshot is null ? Task.CompletedTask : PersistAsync(() => _runtime.CourseRepository.SaveExamAsync(Manifest.Id, snapshot));
    }

    /// <summary>排在前面所有评分写入之后读取日志。拟合计算离开 UI 线程，结果由调用方确认课程仍处于活动状态后采用。</summary>
    public async Task<LearnFast.Contracts.Phase3.FsrsFitResultPayload> FitReviewsAsync()
    {
        await _writes.WaitAsync().ConfigureAwait(false);
        try { return await Task.Run(() => _runtime.CourseRepository.FitReviewsAsync(Manifest.Id)).ConfigureAwait(false); }
        finally { _writes.Release(); }
    }

    /// <summary>每条评分或撤销日志提交一次。先在界面线程应用掌握度，再把评分快照、日志和进度排入同一写入队列。</summary>
    public Task SaveReviewAsync(ReviewLogEntryPayload? log = null)
    {
        var snapshot = Review.Snapshot;
        if (log is null) return PersistAsync(() => _runtime.CourseRepository.SaveReviewsAsync(Manifest.Id, snapshot));
        var topic = Review.CardCatalog[log.CardId].TopicId;
        var mastery = new Dictionary<string, TopicMasteryPayload>(Progress.TopicMastery, StringComparer.Ordinal);
        var previous = mastery.GetValueOrDefault(topic);
        if (!log.IsUndo)
        {
            var updated = _runtime.Mastery.RecordReview(previous, log);
            _reviewEvidence.Push((topic, previous, updated));
            mastery[topic] = updated;
        }
        else if (previous is not null && _reviewEvidence.TryPeek(out var last) && last.TopicId == topic)
        {
            _reviewEvidence.Pop();
            var restored = _runtime.Mastery.UndoReview(previous, last.Before, last.After);
            if (restored is null) mastery.Remove(topic);
            else mastery[topic] = restored;
        }
        // 闪卡仅提供有限掌握度证据，练习的作答数、正确率和错题本均保持不变。
        var progress = Progress = Progress with { TopicMastery = mastery };
        return PersistAsync(async () =>
        {
            await _runtime.CourseRepository.SaveReviewsAsync(Manifest.Id, snapshot, log).ConfigureAwait(false);
            await _runtime.CourseRepository.SaveProgressAsync(Manifest.Id, progress).ConfigureAwait(false);
        });
    }

    // 快速连续答题和撤销可在前一次 I/O 返回前发生。先在界面线程捕获快照，按提交顺序写入文件和日志。
    private async Task PersistAsync(Func<Task> write)
    {
        await _writes.WaitAsync().ConfigureAwait(false);
        // 即使锁和文件读取同步完成，序列化整份复习记录与同步刷盘也不能阻塞前台输入。
        // 必须先取得本课程的写入顺序再切到线程池，否则快速评分与撤销可能倒序落盘。
        try { await Task.Run(write).ConfigureAwait(false); }
        finally { _writes.Release(); }
    }
}
