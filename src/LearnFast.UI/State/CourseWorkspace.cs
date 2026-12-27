using LearnFast.App.Composition;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Scheduling;

namespace LearnFast.App.State;

/// <summary>一次打开的课程。页面共享同一个进度、题库和复习队列，切课时整体替换。</summary>
public sealed class CourseWorkspace
{
    private readonly DesktopAppRuntime _runtime;
    private readonly Dictionary<string, ExercisePayload> _exercises;
    private readonly SemaphoreSlim _writes = new(1, 1);

    private CourseWorkspace(DesktopAppRuntime runtime, CoursePlanInput input, List<TopicFilePayload> topics,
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
        Tutor = new TutorPageState { CourseId = Manifest.Id, CourseTitle = Manifest.Title };
        SelectLesson(Progress.LastTopicId, Progress.LastLessonId);
        if (exam is not null && exam.QuestionIds.All(id => _exercises.ContainsKey(id) || (exam.Status == "submitted" && exam.Results.ContainsKey(id))))
        {
            Exam = new ExamSessionState(exam, _exercises);
            if (exam.Status == "submitted") Exam.Submit(runtime.Grading);
        }
    }

    public CourseManifestPayload Manifest { get; }
    public IReadOnlyList<TopicFilePayload> Topics { get; }
    public ProgressPayload Progress { get; private set; }
    public StudyPageState? Study { get; private set; }
    public ReviewSessionState Review { get; }
    public TutorPageState Tutor { get; }
    public ExamSessionState? Exam { get; private set; }
    public CoursePlanInput Snapshot => new(Manifest, Progress, Review.Snapshot);
    public IReadOnlyList<ExerciseCardState> Practice { get; private set; } = [];

    public static string LocalDate(DateTimeOffset now) =>
        now.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    public static async Task<CourseWorkspace> OpenAsync(DesktopAppRuntime runtime, string id, DateTimeOffset now)
    {
        var repo = runtime.CourseRepository;
        await runtime.CourseEdits.RecoverIncompleteUndosAsync(id);
        var manifest = await repo.LoadManifestAsync(id) ?? throw new FileNotFoundException(id);
        if (manifest.Id != id) throw new InvalidDataException(nameof(manifest.Id));
        var topics = new List<TopicFilePayload>();
        foreach (var item in manifest.Topics)
        {
            if (item.Status == LearnFastDomainConstants.TopicStatuses.NeedsReview) continue;
            var topic = await repo.LoadTopicAsync(id, item.Id);
            if (topic is not null && topic.TopicId == item.Id) topics.Add(topic);
        }
        var input = new CoursePlanInput(manifest, await repo.LoadProgressAsync(id), await repo.LoadReviewsAsync(id));
        var workspace = new CourseWorkspace(runtime, input, topics, await repo.LoadExamAsync(id, "current"), now);
        if ((await runtime.TutorConversations.ListAsync(id)).FirstOrDefault() is { } conversation)
        {
            workspace.Tutor.ConversationId = conversation.ConversationId;
            workspace.Tutor.Messages.AddRange(conversation.Messages);
        }
        return workspace;
    }

    /// <summary>加载已有书签或选定课次。增量改课删除当前课次时回到本主题第一课。</summary>
    public void SelectLesson(string? topicId, string? lessonId)
    {
        var topic = Topics.FirstOrDefault(t => t.TopicId == topicId) ?? Topics.FirstOrDefault();
        if (topic is null) return;
        var lesson = topic.Lessons.FirstOrDefault(l => l.Id == lessonId) ?? topic.Lessons.FirstOrDefault();
        Study = lesson is null ? null : new StudyPageState(Manifest, topic, lesson, Progress);
        Tutor.ActiveTopicId = topic.TopicId;
        var ids = lesson?.ExerciseIds;
        SetPractice(topic.Exercises.Where(e => ids is not { Count: > 0 } || ids.Contains(e.Id)));
    }

    public void SetPractice(IEnumerable<ExercisePayload> pool) =>
        Practice = pool.Where(e => e.Review.Status != "disputed").Select(e => new ExerciseCardState(e, _runtime.Grading)).ToList();

    public IReadOnlyList<MistakeBookViewItemPayload> Mistakes(DateTimeOffset now) =>
        Progress.MistakeBook.Values.OrderBy(m => m.NextDueUtc).Select(m =>
            new MistakeBookViewItemPayload(m.ExerciseId, m.TopicId, m.StageIndex,
                MistakeBookManager.GetStageIntervalDays(m.StageIndex), m.WrongCount, m.NextDueUtc,
                m.NextDueUtc <= now, _exercises.GetValueOrDefault(m.ExerciseId)?.Prompt ?? m.ExerciseId)).ToList();

    public void StartExam()
    {
        if (Exam?.Instance.Status is "in_progress" or "grading") return;
        var template = Manifest.ExamTemplates.FirstOrDefault() ?? new ExamTemplatePayload
        {
            Id = "practice", Title = Manifest.Title,
            Sections = [new(Manifest.Title, Manifest.Topics.Select(t => t.Id).ToArray(), _exercises.Count, 1)]
        };
        var session = ExamSessionState.CreateFromTemplate("current", Manifest.Id, template, _exercises.Values.ToList(), Random.Shared.Next());
        if (session.Instance.QuestionIds.Count > 0) Exam = session;
    }

    public void RecordGrade(ExercisePayload exercise, GradingResult result, bool hint, string context, DateTimeOffset now)
    {
        if (result.Outcome == LearnFastDomainConstants.GradingOutcomes.FormatError) return;
        var correct = result.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct;
        var mastery = new Dictionary<string, TopicMasteryPayload>(Progress.TopicMastery, StringComparer.Ordinal);
        mastery[exercise.TopicId] = _runtime.Mastery.RecordAttempt(mastery.GetValueOrDefault(exercise.TopicId) ?? new(),
            result.Score, exercise.Difficulty, hint, context, now);
        var next = Progress with { TopicMastery = mastery, TotalAttempts = Progress.TotalAttempts + 1,
            CorrectAttempts = Progress.CorrectAttempts + (correct ? 1 : 0) };
        Progress = correct ? MistakeBookManager.RecordCorrectReview(next, exercise.Id, now)
            : MistakeBookManager.RecordWrongAttempt(next, exercise.Id, exercise.TopicId, now);
    }

    public Task FlushAsync() => PersistAsync(() => Task.CompletedTask);

    public Task SaveStudyAsync(int elapsedSeconds = 0)
    {
        if (Study is { } study)
        {
            var times = new Dictionary<string, int>(Progress.DailyStudySeconds, StringComparer.Ordinal);
            var today = LocalDate(DateTimeOffset.UtcNow);
            times[today] = times.GetValueOrDefault(today) + Math.Max(0, elapsedSeconds);
            Progress = Progress with
            {
                LastTopicId = study.Topic.TopicId, LastLessonId = study.Lesson.Id, LastStepIndex = study.CurrentStepIndex,
                DailyStudySeconds = times,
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

    public Task SaveReviewAsync(ReviewLogEntryPayload log)
    {
        var snapshot = Review.Snapshot;
        return PersistAsync(() => _runtime.CourseRepository.SaveReviewsAsync(Manifest.Id, snapshot, log));
    }

    // 快速连续答题和撤销可在前一次 I/O 返回前发生。先在界面线程捕获快照，按提交顺序写入文件和日志。
    private async Task PersistAsync(Func<Task> write)
    {
        await _writes.WaitAsync().ConfigureAwait(false);
        try { await write().ConfigureAwait(false); }
        finally { _writes.Release(); }
    }
}
