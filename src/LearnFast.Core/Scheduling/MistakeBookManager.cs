using LearnFast.Contracts.Learning;

namespace LearnFast.Core.Scheduling;

/// <summary>
/// 错题本纯逻辑管理器（二期 M2.3）：固定阶段 1、3、7、16、35 天重现，连续答对至末尾阶段后自动移出。
/// </summary>
public static class MistakeBookManager
{
    public static readonly int[] IntervalDays = [1, 3, 7, 16, 35];

    /// <summary>记录一次做错（练习、「先猜一猜」或模拟考）：新题入第 0 阶段，已有题重置回第 0 阶段并累计错次。</summary>
    public static ProgressPayload RecordWrongAttempt(
        ProgressPayload progress,
        string exerciseId,
        string topicId,
        DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var book = new Dictionary<string, MistakeEntryPayload>(progress.MistakeBook, StringComparer.Ordinal);
        var wrongCount = book.TryGetValue(exerciseId, out var existing) ? existing.WrongCount + 1 : 1;
        book[exerciseId] = new MistakeEntryPayload
        {
            ExerciseId = exerciseId,
            TopicId = topicId,
            StageIndex = 0,
            WrongCount = wrongCount,
            NextDueUtc = utcNow.AddDays(IntervalDays[0])
        };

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
        var nextStage = existing.StageIndex + 1;
        if (nextStage >= IntervalDays.Length)
        {
            book.Remove(exerciseId);
        }
        else
        {
            book[exerciseId] = existing with
            {
                StageIndex = nextStage,
                NextDueUtc = utcNow.AddDays(IntervalDays[nextStage])
            };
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
        IntervalDays[Math.Clamp(stageIndex, 0, IntervalDays.Length - 1)];
}
