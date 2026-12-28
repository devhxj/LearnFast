using LearnFast.Contracts.Learning;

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
        && progress.DailyStudySeconds.Values.All(seconds => seconds >= 0);

    public static bool IsReadable(ReviewsSnapshotPayload? reviews) =>
        reviews is { Cards: not null, NewCardsStudiedToday: >= 0, DailyNewCardLimit: null or >= 0 }
        && reviews.Cards.All(pair => ValidCard(pair.Value, pair.Key));

    public static bool IsReadable(ReviewLogEntryPayload? log) =>
        log is { EntryId.Length: > 0, CardId.Length: > 0, Rating: >= 1 and <= 4 }
        && ValidCard(log.Before, log.CardId) && ValidCard(log.After, log.CardId);

    private static bool ValidCard(FsrsCardStatePayload? card, string id) =>
        card?.State is not null && card.CardId == id && double.IsFinite(card.Stability) && double.IsFinite(card.Difficulty);

    public static bool IsReadable(ExamInstancePayload? exam) =>
        exam is { Status: not null, QuestionIds: not null, FlaggedQuestionIds: not null, QuestionPoints: not null,
            Results: not null, DraftAnswers: not null }
        && exam.QuestionIds.All(id => !string.IsNullOrWhiteSpace(id))
        && exam.QuestionIds.Distinct(StringComparer.Ordinal).Count() == exam.QuestionIds.Count
        && (exam.QuestionSnapshot is null || exam.QuestionSnapshot.Count == exam.QuestionIds.Count
            && exam.QuestionIds.All(id => exam.QuestionSnapshot.TryGetValue(id, out var question)
                && CourseValidator.IsReadableExercise(question) && question.Id == id))
        && exam.FlaggedQuestionIds.All(id => id is not null)
        && exam.Results.Values.All(result => result is { TopicId: not null, Outcome: not null } && double.IsFinite(result.Earned))
        && exam.DraftAnswers.Values.All(answer => answer is not null);
}
