using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Editing;
using LearnFast.Core.Exercises;
using LearnFast.Core.Scheduling;

namespace LearnFast.App.State;

/// <summary>课程内临时学习任务独立于分步课文，退出任务后可继续原来的步骤和未交答案。</summary>
public enum StudyActivity { Lesson, Practice, Diagnostic, Reference, Mistakes }

public sealed partial class CourseWorkspace
{
    private IReadOnlyList<ExerciseCardState> _lessonCards = [];
    private IReadOnlyList<ExerciseCardState> _activityCards = [];
    private ExerciseCardState? _variant;
    private readonly Dictionary<(string Topic, string Template), int> _nextSeeds = [];

    public StudyActivity Activity { get; private set; }
    public IReadOnlyList<ExerciseCardState> Practice => Activity == StudyActivity.Lesson ? _lessonCards : _activityCards;
    public bool ShowingPractice => Activity != StudyActivity.Reference &&
        (Activity != StudyActivity.Lesson || Study is null or { Mode: not StudyWalkMode.Reading, CurrentStepHasBlockingAsk: false });

    private TopicFilePayload? PracticeTopic => Study?.Topic ?? Topics.FirstOrDefault(t => t.TopicId == Tutor.ActiveTopicId);
    public bool HasVariants => Activity == StudyActivity.Lesson && Study is null or { Mode: StudyWalkMode.Guided }
        && PracticeTopic?.Templates.Any(ExerciseTemplateEngine.CanOffer) == true;

    /// <summary>固定题库和变式分开。换一道只替换上次生成的变式，保留原有练习的输入和反馈。</summary>
    public bool NextVariant()
    {
        if (!ShowingPractice || !HasVariants || PracticeTopic is not { } topic || _variant?.AwaitingGrade == true) return false;
        var allowed = TopicRevision.Evidence(Manifest, topic).Keys.ToHashSet(StringComparer.Ordinal);
        var used = new HashSet<string>(Study?.ConceptState.UsedExerciseIds ?? [], StringComparer.Ordinal);
        used.UnionWith(Progress.PracticeHistory.GetValueOrDefault(topic.TopicId)?.ExerciseIds ?? []);
        used.UnionWith(Practice.Select(c => c.Exercise.Id));
        var templates = topic.Templates.Where(ExerciseTemplateEngine.CanOffer).ToArray();
        var previous = _variant?.Exercise.TemplateInstance?.TemplateId;
        var start = Array.FindIndex(templates, t => t.Id == previous) + 1;
        // 选项可能只有一个值，或者部分取值令分母为零。限制一次点击的取样量，穷尽时保留当前题。
        for (var i = 0; i < Math.Max(templates.Length, 16); ++i)
        {
            var template = templates[(start + i) % templates.Length];
            if (template.TopicId != topic.TopicId) continue;
            var key = (topic.TopicId, template.Id);
            var seed = _nextSeeds.GetValueOrDefault(key, template.DefaultSeed);
            _nextSeeds[key] = unchecked(seed + 1);
            var question = _runtime.Validator.CreateVariant(Manifest, template, seed, allowed);
            if (question is null || used.Contains(question.Id) || _exercises.ContainsKey(question.Id)) continue;
            if (_variant is not null && Tutor.ExerciseContextId == _variant.Exercise.Id) Tutor.SetHintContext(null);
            var current = new ExerciseCardState(question, _runtime.Grading);
            _lessonCards = [current, .. _lessonCards.Where(c => c != _variant)];
            _variant = current;
            return true;
        }
        return false;
    }

    /// <summary>选课后才有完整题库。清单只传递行动种类和时间，不能把课程编号当作课次或题号。</summary>
    public void OpenPlanItem(DailyPlanItemPayload item, DateTimeOffset now)
    {
        if (item.CourseId != Manifest.Id) throw new ArgumentException(nameof(item));
        switch (item.Kind)
        {
            case "diagnostic":
                SetPractice(AdaptiveExerciseSelector.Diagnostic(Manifest, _exercises.Values, Progress, _runtime.Mastery,
                    now, item.EstimatedMinutes), StudyActivity.Diagnostic);
                break;
            case "formula_review":
                OpenReference();
                break;
            case "lesson":
                SelectLesson(item.TargetId, item.TargetId == Progress.LastTopicId ? Progress.LastLessonId : null);
                break;
        }
    }

    public void OpenReference()
    {
        Tutor.SetHintContext(null);
        Activity = StudyActivity.Reference;
        _activityCards = [];
    }

    public void ReturnToLesson()
    {
        Tutor.SetHintContext(null);
        Activity = StudyActivity.Lesson;
        _activityCards = [];
    }

    /// <summary>专项练习固定当次题面，允许重练已移出题库的快照，不改变原课的书签和概念检查。</summary>
    public void SetPractice(IEnumerable<ExercisePayload> pool, StudyActivity activity = StudyActivity.Practice)
    {
        if (activity is StudyActivity.Lesson or StudyActivity.Reference) throw new ArgumentOutOfRangeException(nameof(activity));
        var cards = pool.Where(ExerciseEligibility.CanPractice).DistinctBy(e => e.Id, StringComparer.Ordinal)
            .Select(e => new ExerciseCardState(e, _runtime.Grading)).ToArray();
        Tutor.SetHintContext(null);
        Activity = activity;
        _activityCards = cards;
    }

    private ExercisePayload? ResolveMistake(MistakeEntryPayload entry) =>
        entry.Question ?? _exercises.GetValueOrDefault(entry.ExerciseId);

    public IReadOnlyList<ExercisePayload> RetryQuestions(DateTimeOffset now, string? topicId = null, string? exerciseId = null)
    {
        IEnumerable<MistakeEntryPayload> entries = exerciseId is null
            ? MistakeBookManager.GetDueEntries(Progress, now, topicId)
            : Progress.MistakeBook.TryGetValue(exerciseId, out var entry) ? [entry] : [];
        return entries.Select(ResolveMistake).OfType<ExercisePayload>().Where(ExerciseEligibility.CanPractice).ToArray();
    }

    /// <summary>只推荐当前课次中尚未检查的题。题库和题卡顺序保持不变，重新布局不会清空输入。</summary>
    public ExerciseCardState? RecommendedPractice(DateTimeOffset now)
    {
        if (Activity != StudyActivity.Lesson || Study is not { Mode: StudyWalkMode.Guided } study) return null;
        var candidates = Practice.Where(c => !c.Assisted && c.AttemptsUsed == 0
            && !study.ConceptState.UsedExerciseIds.Contains(c.Exercise.Id)).ToArray();
        if (candidates.Length == 0) return null;
        if (_variant is not null && candidates.Contains(_variant)) return _variant;
        var topic = study.Topic.TopicId;
        var estimate = _runtime.Mastery.Summarize(Progress.TopicMastery.GetValueOrDefault(topic) ?? new(), now);
        var chosen = AdaptiveExerciseSelector.SelectNext(candidates.Select(c => c.Exercise).ToArray(), estimate.Mean,
            Progress.PracticeHistory.GetValueOrDefault(topic));
        return candidates.FirstOrDefault(c => c.Exercise == chosen);
    }

    /// <summary>揭示提示后换题重讲，不在尚未提交答案时增加作答数或错题。</summary>
    public void MarkAssisted(ExerciseCardState card)
    {
        if (Activity == StudyActivity.Lesson && Study is { Mode: StudyWalkMode.Guided } study && card.Assisted
            && card.AttemptsUsed == 0 && Practice.Contains(card))
            card.AssistedCheckStarted |= study.RecordConceptCheck(card.Exercise.Id, false);
    }

    /// <summary>只有当前会话中的有效首答产生证据。自由浏览保留即时反馈，专项练习不影响原课的独立首答进度。</summary>
    public bool RecordPractice(ExerciseCardState card, GradingResult grade, DateTimeOffset now)
    {
        if (!ShowingPractice || !Practice.Contains(card) || !card.TakeFirstAttempt(grade)) return false;
        if (Activity == StudyActivity.Lesson && Study is { } study)
        {
            if (study.Mode != StudyWalkMode.Guided) return false;
            if (!card.AssistedCheckStarted && !study.RecordConceptCheck(card.Exercise.Id,
                !card.Assisted && grade.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct)) return false;
        }
        RecordGrade(card.Exercise, grade, card.Assisted, "practice", now);
        return true;
    }
}
