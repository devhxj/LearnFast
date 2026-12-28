using LearnFast.Contracts.Learning;
using LearnFast.Core.Grading;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExamStatuses;

namespace LearnFast.Core.Validation;

/// <summary>学习记录的可读性校验。旧记录允许缺省新增字段，显式空对象不能进入学习会话。</summary>
/// <remarks>改课后允许保留旧题的成绩，不依赖现有题库判定历史记录的有效性。</remarks>
public static class LearningSnapshot
{
    public static bool IsReadable(ProgressPayload? progress) =>
        progress is { ConceptStates: not null, TopicMastery: not null, MistakeBook: not null, DailyStudySeconds: not null }
        && progress.ConceptStates.Values.All(s => s?.UsedExerciseIds is not null && s.UsedExerciseIds.All(id => id is not null))
        && progress.TopicMastery.Values.All(s => s is { Alpha: > 0, Beta: > 0 } && double.IsFinite(s.Alpha) && double.IsFinite(s.Beta))
        && progress.MistakeBook.All(pair => pair.Value is { TopicId: not null, ExerciseId: not null } m && m.ExerciseId == pair.Key
            && (m.Question is null || CourseValidator.IsReadableExercise(m.Question)
                && m.Question.Id == m.ExerciseId && m.Question.TopicId == m.TopicId))
        && progress.PracticeHistory is not null && progress.PracticeHistory.Values.All(h => h?.ExerciseIds is not null
            && h.ExerciseIds.All(id => !string.IsNullOrWhiteSpace(id)))
        && (progress.RecordedExamIds is null || progress.RecordedExamIds.All(id => !string.IsNullOrWhiteSpace(id))
            && progress.RecordedExamIds.Distinct(StringComparer.Ordinal).Count() == progress.RecordedExamIds.Count)
        && progress.DailyStudySeconds.Values.All(seconds => seconds >= 0);

    public static bool IsReadable(ReviewsSnapshotPayload? reviews) =>
        reviews is { Cards: not null, NewCardsStudiedToday: >= 0, DailyNewCardLimit: null or >= 0 }
        && reviews.Cards.All(pair => ValidCard(pair.Value, pair.Key));

    public static bool IsReadable(ReviewLogEntryPayload? log) =>
        log is { EntryId.Length: > 0, CardId.Length: > 0, Rating: >= 1 and <= 4 }
        && ValidCard(log.Before, log.CardId) && ValidCard(log.After, log.CardId);

    private static bool ValidCard(FsrsCardStatePayload? card, string id) =>
        card?.State is not null && card.CardId == id && double.IsFinite(card.Stability) && double.IsFinite(card.Difficulty);

    /// <summary>同场考试的计时和作答只能前进。评分后不能更改冻结的答案或丢失已完成的题目评分。</summary>
    public static bool CanSaveOver(ExamInstancePayload stored, ExamInstancePayload next) =>
        stored.CourseId == next.CourseId && stored.ExamId == next.ExamId && stored.Seed == next.Seed &&
        Status.CanResume(stored.Status) && (Status.CanResume(next.Status) || next.Status is Status.Submitted or Status.Abandoned) &&
        next.RemainingSeconds <= stored.RemainingSeconds && stored.StartedAtUtc == next.StartedAtUtc &&
        stored.QuestionPoints.Count == next.QuestionPoints.Count && stored.QuestionPoints.All(p => next.QuestionPoints.TryGetValue(p.Key, out var v) && v == p.Value) &&
        stored.QuestionIds.SequenceEqual(next.QuestionIds) && stored.Results.All(pair =>
            next.Results.TryGetValue(pair.Key, out var value) && value.TopicId == pair.Value.TopicId &&
                value.Earned == pair.Value.Earned && value.Outcome == pair.Value.Outcome &&
                SameAssessment(value.Assessment, pair.Value.Assessment)) &&
        (stored.Status != Status.Grading || next.Status != Status.InProgress &&
            stored.DraftAnswers.Count == next.DraftAnswers.Count &&
            stored.DraftAnswers.All(pair => next.DraftAnswers.GetValueOrDefault(pair.Key) == pair.Value));

    public static bool IsReadable(ExamInstancePayload? exam) =>
        exam is { Status: not null, QuestionIds: not null, FlaggedQuestionIds: not null, QuestionPoints: not null,
            Results: not null, DraftAnswers: not null }
        && exam.QuestionIds.All(id => !string.IsNullOrWhiteSpace(id))
        && exam.QuestionIds.Distinct(StringComparer.Ordinal).Count() == exam.QuestionIds.Count
        && (exam.QuestionSnapshot is null || exam.QuestionSnapshot.Count == exam.QuestionIds.Count
            && exam.QuestionIds.All(id => exam.QuestionSnapshot.TryGetValue(id, out var question)
                && CourseValidator.IsReadableExercise(question) && question.Id == id))
        && exam.FlaggedQuestionIds.All(id => id is not null)
        && exam.DraftAnswers.Values.All(answer => answer is not null)
        && exam.Results.All(pair => ValidResult(exam, pair.Key, pair.Value))
        && (!exam.IncludeInProgress || exam.Status == Status.Submitted && exam.SubmittedAtUtc is not null
            && exam.QuestionSnapshot is not null && exam.QuestionIds.Count > 0 && exam.QuestionIds.All(id =>
                exam.Results.TryGetValue(id, out var item) && item.TopicId == exam.QuestionSnapshot[id].TopicId
                && item.Earned >= 0 && item.Earned <= ExamScoring.Points(exam, id)))
        && (exam.RubricDrafts is null || exam.Status == Status.Grading &&
            exam.RubricDrafts.All(pair => pair.Value is not null && !exam.Results.ContainsKey(pair.Key)
                && !string.IsNullOrWhiteSpace(exam.DraftAnswers.GetValueOrDefault(pair.Key))
                && exam.QuestionSnapshot?.GetValueOrDefault(pair.Key) is { } exercise && RubricScoring.HasValidCriteria(exercise)
                && pair.Value.All(p => p.Value is not null && exercise.RubricCriteria!.Any(rule => rule.Id == p.Key))));

    private static bool ValidResult(ExamInstancePayload exam, string id, ExamResultPayload? result)
    {
        if (result is not { TopicId: not null, Outcome: not null } || !double.IsFinite(result.Earned)) return false;
        if (result.Assessment is not { } grade) return true;
        if (exam.QuestionSnapshot?.GetValueOrDefault(id) is not { } exercise || !RubricScoring.HasValidCriteria(exercise)
            || exercise.TopicId != result.TopicId || string.IsNullOrWhiteSpace(exam.DraftAnswers.GetValueOrDefault(id))
            || !RubricScoring.IsValid(grade, exercise)) return false;
        return grade.NormalizedScore * ExamScoring.Points(exam, id) == result.Earned
            && GradingEngine.FromRubric(grade).Outcome == result.Outcome;
    }

    // 反序列化后列表引用不同。比较实际分项和评语，防止后续保存无意覆盖前面题目的评分依据。
    private static bool SameAssessment(OpenEndedGradePayload? a, OpenEndedGradePayload? b) =>
        a is null || b is null ? a == b :
        a.GraderScores.SequenceEqual(b.GraderScores) && (a.Criteria ?? []).SequenceEqual(b.Criteria ?? [])
        && a with { Criteria = b.Criteria, GraderScores = b.GraderScores } == b;
}
