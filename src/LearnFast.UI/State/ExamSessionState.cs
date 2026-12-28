using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExamStatuses;

namespace LearnFast.App.State;

/// <summary>模拟考会话。题库包含未考题供专项练习使用，导航、草稿与判分只允许试卷列出的题目。</summary>
public sealed class ExamSessionState
{
    public ExamInstancePayload Instance { get; private set; }
    public IReadOnlyDictionary<string, ExercisePayload> Exercises { get; }
    private IReadOnlyDictionary<string, ExercisePayload> _practicePool;
    public ExamReportSummary? Report { get; private set; }
    public int CurrentIndex { get; private set; }
    /// <summary>仅换题或修改答案使口述失效，每秒倒计时不影响正在录入的答案。</summary>
    public long EditorRevision { get; private set; }
    public int UnansweredCount => Instance.QuestionIds.Count(id => !HasAnswer(id));
    public bool ConfirmingSubmission { get; private set; }
    public bool InProgress => Instance.Status == Status.InProgress;
    /// <summary>前台时钟在 UI 线程推进时间。只有倒计时组件订阅，答题区与题号无需每秒重建。</summary>
    public event Action? CountdownChanged;

    public ExamSessionState(ExamInstancePayload instance, IReadOnlyDictionary<string, ExercisePayload> exercises)
    {
        _practicePool = exercises;
        // 当前试卷的打分只看开考时的题。题库中没有入卷的部分仍可供报告推荐。
        if (instance.QuestionSnapshot is null && instance.Status != Status.Submitted && instance.QuestionIds.All(exercises.ContainsKey))
            instance = instance with { QuestionSnapshot = instance.QuestionIds.ToDictionary(id => id, id => exercises[id], StringComparer.Ordinal) };
        Instance = instance;
        if (instance.QuestionSnapshot is { } snapshot)
        {
            var pool = new Dictionary<string, ExercisePayload>(exercises, StringComparer.Ordinal);
            foreach (var (id, question) in snapshot) pool[id] = question;
            Exercises = pool;
        }
        else Exercises = exercises;
        if (instance.CurrentQuestionId is { } current)
            CurrentIndex = Math.Max(0, instance.QuestionIds.ToList().IndexOf(current));
    }

    public static ExamSessionState CreateFromTemplate(
        string examId, string courseId, ExamTemplatePayload template, IReadOnlyList<ExercisePayload> pool, int seed = 42) =>
        new(ExamPlanner.Plan(examId, courseId, template, pool, seed).Instance, pool.ToDictionary(e => e.Id, StringComparer.Ordinal));

    public bool HasAnswer(string exerciseId) => Exercises.TryGetValue(exerciseId, out var exercise)
        && GradingEngine.IsResponseComplete(exercise, Instance.DraftAnswers.GetValueOrDefault(exerciseId));

    /// <summary>导航越界或已交卷时不修改草稿。恢复时按题目 ID 回到上次所在位置。</summary>
    public bool SelectQuestion(int index)
    {
        if (!InProgress || index < 0 || index >= Instance.QuestionIds.Count || index == CurrentIndex) return false;
        EditorRevision++;
        CurrentIndex = index;
        ConfirmingSubmission = false;
        Instance = Instance with { CurrentQuestionId = Instance.QuestionIds[index] };
        return true;
    }

    public void SetDraftAnswer(string exerciseId, string answer)
    {
        if (!InProgress || !Instance.QuestionIds.Contains(exerciseId)) return;
        ConfirmingSubmission = false;
        EditorRevision++;
        Instance = Instance with { DraftAnswers = new(Instance.DraftAnswers, StringComparer.Ordinal) { [exerciseId] = answer } };
    }

    public void TickSeconds(int elapsedSeconds)
    {
        if (!InProgress || elapsedSeconds <= 0 || Instance.RemainingSeconds <= 0) return;
        Instance = Instance with { RemainingSeconds = Math.Max(0, Instance.RemainingSeconds - elapsedSeconds) };
        CountdownChanged?.Invoke();
    }

    public void ToggleMark(string exerciseId)
    {
        if (!InProgress || !Instance.QuestionIds.Contains(exerciseId)) return;
        ConfirmingSubmission = false;
        var marked = Instance.FlaggedQuestionIds.ToList();
        if (!marked.Remove(exerciseId)) marked.Add(exerciseId);
        Instance = Instance with { FlaggedQuestionIds = marked };
    }

    /// <summary>有未答或标记题时需再次确认。确认只属于本次交互，修改答案、换题、重开后自动失效。</summary>
    public bool RequestSubmission()
    {
        if (!InProgress) return false;
        if (ConfirmingSubmission || (UnansweredCount == 0 && Instance.FlaggedQuestionIds.Count == 0)) return true;
        ConfirmingSubmission = true;
        return false;
    }

    public void ContinueAnswering() => ConfirmingSubmission = false;

    /// <summary>交卷先冻结作答。未完成评分的开放题在重开后继续自评，不按错题写入进度。</summary>
    public IReadOnlyList<string> PendingRubrics => ExamScoring.PendingRubrics(Instance, Exercises);

    private readonly Dictionary<string, ExerciseCardState> _assessmentCards = new(StringComparer.Ordinal);

    /// <summary>打开冻结答卷上的一张评分卡。只恢复当前题目细则中的输入，旧卡或其他题的值不能代填。</summary>
    public ExerciseCardState AssessmentCard(string id)
    {
        if (Instance.Status != Status.Grading || !PendingRubrics.Contains(id)) throw new InvalidOperationException(id);
        if (_assessmentCards.TryGetValue(id, out var cached)) return cached;
        var card = new ExerciseCardState(Exercises[id], new GradingEngine()) { InputText = Instance.DraftAnswers[id] };
        if (Instance.RubricDrafts?.GetValueOrDefault(id) is { } draft)
            foreach (var criterion in card.Exercise.RubricCriteria ?? [])
                if (draft.TryGetValue(criterion.Id, out var text)) card.UpdateRubricInput(criterion.Id, text);
        _assessmentCards.Add(id, card);
        return card;
    }

    /// <summary>输入框每次编辑后截取独立快照。排队中的保存不能看到下一次编辑或已确认分数。</summary>
    public bool SaveRubricDraft(ExerciseCardState card)
    {
        var id = card.Exercise.Id;
        if (!IsPending(card)) return false;
        var drafts = CopyDraftsExcept(id);
        if (card.RubricInputs.Count > 0) drafts[id] = new(card.RubricInputs, StringComparer.Ordinal);
        Instance = Instance with { RubricDrafts = drafts.Count == 0 ? null : drafts };
        return true;
    }

    private Dictionary<string, Dictionary<string, string>> CopyDraftsExcept(string id)
    {
        var drafts = new Dictionary<string, Dictionary<string, string>>(Instance.RubricDrafts ?? [], StringComparer.Ordinal);
        drafts.Remove(id);
        return drafts;
    }

    /// <summary>异步阅卷回到界面后再次核对题卡身份和作答，迟到的结果不能覆盖已评分的题。</summary>
    public bool IsPending(ExerciseCardState card) => Instance.Status == Status.Grading
        && _assessmentCards.GetValueOrDefault(card.Exercise.Id) == card && PendingRubrics.Contains(card.Exercise.Id)
        && Instance.DraftAnswers[card.Exercise.Id] == card.InputText;

    public bool BeginAssessment()
    {
        ConfirmingSubmission = false;
        if (!Status.CanResume(Instance.Status) || PendingRubrics.Count == 0) return false;
        if (InProgress) EditorRevision++;
        Instance = Instance with { Status = Status.Grading };
        return true;
    }

    public void ScoreRubric(string id, OpenEndedGradePayload assessment)
    {
        if (Instance.Status != Status.Grading || !PendingRubrics.Contains(id)) throw new InvalidOperationException(id);
        if (!RubricScoring.IsValid(assessment, Exercises[id])) throw new InvalidDataException("invalid_rubric_score");
        var grade = GradingEngine.FromRubric(assessment);
        var max = ExamScoring.Points(Instance, id);
        var drafts = CopyDraftsExcept(id);
        Instance = Instance with
        {
            Results = new(Instance.Results, StringComparer.Ordinal)
                { [id] = new(Exercises[id].TopicId, grade.Outcome, grade.Score * max) { Assessment = assessment } },
            RubricDrafts = drafts.Count == 0 ? null : drafts
        };
        _assessmentCards.Remove(id);
    }

    public ExamReportSummary Submit(IGradingEngine grading, DateTimeOffset? utcNow = null)
    {
        if (Report is not null) return Report;
        var report = ExamScoring.Score(Instance, Exercises, grading);
        ConfirmingSubmission = false;
        // 查看历史成绩不得重写交卷时间、答题明细或触发评分副作用。
        if (Instance.Status == Status.Submitted) return Report = report;
        Instance = Instance with
        {
            SubmittedAtUtc = (utcNow ?? DateTimeOffset.UtcNow).ToUniversalTime(),
            Status = Status.Submitted, TotalScore = report.TotalScore, TopicScores = new(report.TopicScoreRatios, StringComparer.Ordinal),
            RubricDrafts = null,
            Results = report.Items.ToDictionary(i => i.ExerciseId, i => Instance.Results.GetValueOrDefault(i.ExerciseId)
                ?? new ExamResultPayload(i.TopicId, i.Outcome, i.Score), StringComparer.Ordinal)
        };
        return Report = report;
    }

    /// <summary>原卷题目始终冻结。报告中的重练和专项练习只使用当前课程中仍可练习的版本。</summary>
    internal void RefreshPracticePool(IReadOnlyDictionary<string, ExercisePayload> exercises) => _practicePool = exercises;

    public IReadOnlyList<ExercisePayload> GetWeakestTopicExercises(int maxCount = 5) =>
        Report?.Practice(_practicePool, maxCount) ?? [];

    public IReadOnlyList<ExercisePayload> GetWrongExercises() => Report?.WrongQuestions(_practicePool) ?? [];
}
