using System.Collections.Immutable;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Course;

namespace LearnFast.Core.Scheduling;

/// <summary>
/// 错题本纯逻辑管理器（二期 M2.3）：统一委托 <see cref="MistakeBookScheduler"/> 单一规则，维护 1、3、7、16、35 天重现状态。
/// </summary>
public static class MistakeBookManager
{
    public static ImmutableArray<int> IntervalDays => MistakeBookScheduler.IntervalsDays;

    /// <summary>课上、练习或考试的有效首答。提前练习和借助提示答对不能越过间隔，错误则重新开始计时。</summary>
    public static ProgressPayload RecordAttempt(ProgressPayload progress, ExercisePayload question, bool correct,
        bool assisted, DateTimeOffset now)
    {
        if (!correct) return RecordWrongAttempt(progress, question.Id, question.TopicId, now, question);
        return !assisted && progress.MistakeBook.TryGetValue(question.Id, out var entry)
            && entry.NextDueUtc <= now && entry.TopicId == question.TopicId
            ? RecordCorrectReview(progress, question.Id, now) : progress;
    }

    /// <summary>记录一次做错（练习、「先猜一猜」或模拟考）：新题入第 0 阶段，已有题重置回第 0 阶段并累计错次。</summary>
    public static ProgressPayload RecordWrongAttempt(
        ProgressPayload progress,
        string exerciseId,
        string topicId,
        DateTimeOffset utcNow,
        ExercisePayload? question = null)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var book = new Dictionary<string, MistakeEntryPayload>(progress.MistakeBook, StringComparer.Ordinal);
        book.TryGetValue(exerciseId, out var existing);
        var next = MistakeBookScheduler.ApplyAttempt(existing, exerciseId, topicId, isCorrect: false, utcNow);
        if (next is not null)
        {
            book[exerciseId] = next with { Question = question ?? existing?.Question };
        }

        return progress with { MistakeBook = book };
    }

    /// <summary>记录一次错题复习答对：推进阶段；若已通过 35 天阶段则从错题本移出。</summary>
    public static ProgressPayload RecordCorrectReview(
        ProgressPayload progress,
        string exerciseId,
        DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(progress);
        if (!progress.MistakeBook.TryGetValue(exerciseId, out var existing))
        {
            return progress;
        }

        var book = new Dictionary<string, MistakeEntryPayload>(progress.MistakeBook, StringComparer.Ordinal);
        var next = MistakeBookScheduler.ApplyAttempt(existing, existing.ExerciseId, existing.TopicId, isCorrect: true, utcNow);
        if (next is null)
        {
            book.Remove(exerciseId);
        }
        else
        {
            book[exerciseId] = next;
        }

        return progress with { MistakeBook = book };
    }

    public static IReadOnlyList<MistakeEntryPayload> GetDueEntries(
        ProgressPayload progress,
        DateTimeOffset utcNow,
        string? topicIdFilter = null) =>
        progress.MistakeBook.Values
            .Where(e => e.NextDueUtc <= utcNow
                && (string.IsNullOrWhiteSpace(topicIdFilter) || string.Equals(e.TopicId, topicIdFilter, StringComparison.Ordinal)))
            .OrderBy(e => e.NextDueUtc)
            .ThenByDescending(e => e.WrongCount)
            .ThenBy(e => e.ExerciseId, StringComparer.Ordinal)
            .ToList();

    public static int GetStageIntervalDays(int stageIndex) =>
        MistakeBookScheduler.IntervalsDays[Math.Clamp(stageIndex, 0, MistakeBookScheduler.IntervalsDays.Length - 1)];
}
