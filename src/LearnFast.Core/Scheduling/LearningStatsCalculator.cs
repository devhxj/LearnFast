using System.Globalization;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;

namespace LearnFast.Core.Scheduling;

/// <summary>
/// 学习统计与连续学习热力图纯逻辑计算器（二期 M2.3，显式传入时钟与日期）。
/// </summary>
public static class LearningStatsCalculator
{
    public static LearningStatsPayload Compute(
        CourseManifestPayload manifest,
        ProgressPayload progress,
        IMasteryCalculator masteryCalculator,
        DateTimeOffset utcNow,
        string todayLocalDate,
        int totalAttempts = 0,
        int correctAttempts = 0,
        int heatmapDaysCount = 30)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(masteryCalculator);

        var totalSeconds = progress.DailyStudySeconds.Values.Sum(v => Math.Max(0, v));
        var streak = ComputeStreak(progress.DailyStudySeconds, todayLocalDate);
        var accuracy = totalAttempts > 0 ? Math.Clamp((double)correctAttempts / totalAttempts, 0.0, 1.0) : 0.0;

        var topicStats = manifest.Topics.Select(t =>
        {
            var state = progress.TopicMastery.TryGetValue(t.Id, out var m) ? m : new TopicMasteryPayload();
            var summary = masteryCalculator.Summarize(state, utcNow);
            return new TopicMasteryStatPayload(t.Id, t.Title, summary.Mean, summary.Level);
        }).ToList();

        var days = Math.Clamp(heatmapDaysCount, 7, 365);
        var today = DateOnly.TryParseExact(todayLocalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : DateOnly.FromDateTime(utcNow.UtcDateTime);

        var heatmap = new List<StudyHeatmapDayPayload>(days);
        for (var i = days - 1; i >= 0; i--)
        {
            var d = today.AddDays(-i);
            var key = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var secs = progress.DailyStudySeconds.TryGetValue(key, out var s) ? Math.Max(0, s) : 0;
            var level = secs switch
            {
                0 => 0,
                < 600 => 1,
                < 1800 => 2,
                < 3600 => 3,
                _ => 4
            };
            heatmap.Add(new StudyHeatmapDayPayload(key, secs, level));
        }

        var dueMistakes = MistakeBookManager.GetDueEntries(progress, utcNow).Count;
        return new LearningStatsPayload(
            totalSeconds,
            streak,
            accuracy,
            progress.MistakeBook.Count,
            dueMistakes,
            topicStats,
            heatmap);
    }

    private static int ComputeStreak(IReadOnlyDictionary<string, int> dailySeconds, string todayLocalDate)
    {
        if (!DateOnly.TryParseExact(todayLocalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var today))
        {
            return 0;
        }

        var cursor = today;
        if (!HasActivity(dailySeconds, cursor))
        {
            cursor = cursor.AddDays(-1);
            if (!HasActivity(dailySeconds, cursor))
            {
                return 0;
            }
        }

        var streak = 0;
        while (HasActivity(dailySeconds, cursor))
        {
            streak++;
            cursor = cursor.AddDays(-1);
        }

        return streak;
    }

    private static bool HasActivity(IReadOnlyDictionary<string, int> map, DateOnly day) =>
        map.TryGetValue(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), out var secs) && secs > 0;
}
