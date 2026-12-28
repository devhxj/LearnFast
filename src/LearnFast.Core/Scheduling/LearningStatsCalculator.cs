using System.Globalization;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Calendar;

namespace LearnFast.Core.Scheduling;

/// <summary>
/// 学习统计与连续学习热力图纯逻辑计算器（二期 M2.3，显式传入时钟与日期）。
/// </summary>
public static class LearningStatsCalculator
{
    /// <summary>合并当天的多门课时长。连续天数按有活动的日期去重，正确率按题量加权。</summary>
    public static LibraryStudySummary SummarizeToday(IReadOnlyList<CoursePlanInput> courses, string localDate)
    {
        long elapsed = 0, correct = 0, attempts = 0;
        foreach (var course in courses)
        {
            var progress = course.Progress;
            elapsed += Math.Max(0, progress.DailyStudySeconds.GetValueOrDefault(localDate));
            var count = Math.Max(0, progress.TotalAttempts);
            attempts += count;
            correct += Math.Clamp(progress.CorrectAttempts, 0, count);
        }
        var streak = ComputeStreak(localDate, date => courses.Any(c => c.Progress.DailyStudySeconds.GetValueOrDefault(date) > 0));
        return new(elapsed, streak, attempts == 0 ? null : (double)correct / attempts);
    }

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

        var totalSeconds = (int)Math.Min(int.MaxValue, progress.DailyStudySeconds.Values.Sum(v => (long)Math.Max(0, v)));
        var streak = ComputeStreak(todayLocalDate, date => progress.DailyStudySeconds.GetValueOrDefault(date) > 0);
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

    private static int ComputeStreak(string todayLocalDate, Func<string, bool> hasActivity)
    {
        if (StudyDate.Parse(todayLocalDate) is not { } today) return 0;
        // 今天尚未开始时，昨天延续下来的记录仍在。按日序号递减也兼容最小可表示日期。
        var day = today.DayNumber;
        if (!hasActivity(todayLocalDate)) day--;
        var streak = 0;
        while (day >= 0 && hasActivity(StudyDate.Write(DateOnly.FromDayNumber(day))))
        {
            streak++;
            day--;
        }
        return streak;
    }
}
