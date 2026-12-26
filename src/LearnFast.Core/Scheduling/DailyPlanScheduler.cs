using System.Globalization;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;

namespace LearnFast.Core.Scheduling;

/// <summary>
/// 跨课程今日学习计划调度器（纯函数，显式传入时钟与每日预算）。
/// </summary>
/// <remarks>
/// 预算占比与阶段规则：到期复习 ≤40%、到期错题 ≤30%、冷启动无数据先诊断、
/// 距考试 3–7 天且覆盖 ≥60% 推荐模拟考、距考试 ≤2 天聚焦复习/错题/核心公式表、
/// 其余时间按「每分钟期望提分 = 权重 × (1 − 掌握度) ÷ 预计分钟」（解锁先修加权）排入。
/// </remarks>
public sealed class DailyPlanScheduler : IDailyPlanService
{
    private const double ReviewBudgetShare = 0.40;
    private const double MistakeBudgetShare = 0.30;
    private const double MinutesPerFlashcard = 0.4;
    private const double MinutesPerMistake = 1.5;

    private readonly IMasteryCalculator _mastery;

    public DailyPlanScheduler(IMasteryCalculator mastery)
    {
        ArgumentNullException.ThrowIfNull(mastery);
        _mastery = mastery;
    }

    public DailyPlanPayload BuildPlan(
        IReadOnlyList<CoursePlanInput> courses,
        DateTimeOffset utcNow,
        string localDate,
        int budgetMinutes = 45)
    {
        budgetMinutes = Math.Max(5, budgetMinutes);
        if (courses.Count == 0)
        {
            return new DailyPlanPayload(localDate, budgetMinutes, 0, []);
        }

        // 先按考试临近度排序，无考期课程排在后面。
        var ordered = courses
            .Select(c => (Input: c, DaysLeft: ComputeDaysUntilExam(c.Manifest.ExamDate, localDate)))
            .OrderBy(x => x.DaysLeft ?? int.MaxValue)
            .ThenBy(x => x.Input.Manifest.Id, StringComparer.Ordinal)
            .ToList();

        var items = new List<DailyPlanItemPayload>();
        var planned = 0;

        // 1. 到期闪卡复习（上限 40%）
        var reviewCap = Math.Max(1, (int)Math.Floor(budgetMinutes * ReviewBudgetShare));
        var reviewUsed = 0;
        foreach (var (course, daysLeft) in ordered)
        {
            if (reviewUsed >= reviewCap) break;
            var dueCount = course.Reviews.Cards.Values.Count(c => c.State != "new" && c.DueUtc <= utcNow);
            if (dueCount <= 0) continue;
            var need = Math.Max(1, (int)Math.Ceiling(dueCount * MinutesPerFlashcard));
            var alloc = Math.Min(need, reviewCap - reviewUsed);
            items.Add(new DailyPlanItemPayload(
                course.Manifest.Id, "review", course.Manifest.Id,
                $"复习《{course.Manifest.Title}》到期闪卡（约 {dueCount} 张）",
                alloc, daysLeft is <= 7 ? 100 : 80, "due_review"));
            reviewUsed += alloc;
            planned += alloc;
        }

        // 2. 到期错题重现（上限 30%）
        var mistakeCap = Math.Max(1, (int)Math.Floor(budgetMinutes * MistakeBudgetShare));
        var mistakeUsed = 0;
        foreach (var (course, daysLeft) in ordered)
        {
            if (mistakeUsed >= mistakeCap) break;
            var dueMistakes = course.Progress.MistakeBook.Values.Count(m => m.NextDueUtc <= utcNow);
            if (dueMistakes <= 0) continue;
            var need = Math.Max(2, (int)Math.Ceiling(dueMistakes * MinutesPerMistake));
            var alloc = Math.Min(need, mistakeCap - mistakeUsed);
            items.Add(new DailyPlanItemPayload(
                course.Manifest.Id, "mistakes", course.Manifest.Id,
                $"重练《{course.Manifest.Title}》到期错题（{dueMistakes} 道）",
                alloc, daysLeft is <= 7 ? 95 : 75, "due_mistake"));
            mistakeUsed += alloc;
            planned += alloc;
        }

        // 3. 阶段规则（冷启动诊断 / 考前 3–7 天模拟考 / 考前 ≤2 天收口公式表）
        foreach (var (course, daysLeft) in ordered)
        {
            if (planned >= budgetMinutes) break;
            var readyTopics = course.Manifest.Topics
                .Where(t => t.Status == LearnFastDomainConstants.TopicStatuses.Ready)
                .ToList();
            if (readyTopics.Count == 0) continue;

            var prediction = _mastery.PredictCourseScore(readyTopics, course.Progress.TopicMastery, utcNow);

            if (prediction.AttemptedWeightRatio < 0.01)
            {
                var diagMin = Math.Min(10, budgetMinutes - planned);
                items.Add(new DailyPlanItemPayload(
                    course.Manifest.Id, "diagnostic", readyTopics[0].Id,
                    $"快速诊断：《{course.Manifest.Title}》摸底", diagMin, 90, "cold_start_diagnostic"));
                planned += diagMin;
            }
            else if (daysLeft is >= 3 and <= 7 && prediction.AttemptedWeightRatio >= 0.60 && budgetMinutes - planned >= 10)
            {
                var examMin = Math.Min(20, budgetMinutes - planned);
                items.Add(new DailyPlanItemPayload(
                    course.Manifest.Id, "mock_exam", course.Manifest.Id,
                    $"推荐模拟考：《{course.Manifest.Title}》（距考试 {daysLeft} 天）", examMin, 88, "pre_exam_mock"));
                planned += examMin;
            }
            else if (daysLeft is <= 2 && budgetMinutes - planned >= 5)
            {
                var cramMin = Math.Min(10, budgetMinutes - planned);
                items.Add(new DailyPlanItemPayload(
                    course.Manifest.Id, "formula_review", course.Manifest.Id,
                    $"考前收口：《{course.Manifest.Title}》核心公式表速查", cramMin, 92, "final_cram"));
                planned += cramMin;
            }
        }

        // 4. 剩余时间按「每分钟期望提分」贪心排入就绪主题（跳过写作中/草稿主题）
        var topicCandidates = new List<(string CourseId, TopicSummaryPayload Topic, double GainPerMin)>();
        foreach (var (course, daysLeft) in ordered)
        {
            if (daysLeft is <= 2) continue; // 考前 2 天内不再新开重课。
            var readyTopics = course.Manifest.Topics
                .Where(t => t.Status == LearnFastDomainConstants.TopicStatuses.Ready)
                .ToList();
            var masteryMap = readyTopics.ToDictionary(
                t => t.Id,
                t => _mastery.Summarize(
                    course.Progress.TopicMastery.TryGetValue(t.Id, out var s) ? s : new TopicMasteryPayload(),
                    utcNow).Mean,
                StringComparer.Ordinal);

            var unlockedBy = new HashSet<string>(StringComparer.Ordinal);
            foreach (var other in readyTopics)
            {
                foreach (var prereq in other.PrereqTopicIds)
                {
                    unlockedBy.Add(prereq);
                }
            }

            foreach (var topic in readyTopics)
            {
                var unlockBonus = unlockedBy.Contains(topic.Id) ? 1.15 : 1.0;
                var urgency = daysLeft is > 0 ? 1.0 + 7.0 / (daysLeft.Value + 3.0) : 1.0;
                var gainPerMin = Math.Max(1, topic.Weight) * (1.0 - masteryMap[topic.Id]) * unlockBonus * urgency
                    / Math.Max(5, topic.EstimatedMinutes);
                topicCandidates.Add((course.Manifest.Id, topic, gainPerMin));
            }
        }

        foreach (var cand in topicCandidates
            .OrderByDescending(c => c.GainPerMin)
            .ThenBy(c => c.CourseId, StringComparer.Ordinal)
            .ThenBy(c => c.Topic.Id, StringComparer.Ordinal))
        {
            if (planned >= budgetMinutes) break;
            var remaining = budgetMinutes - planned;
            var alloc = Math.Min(Math.Max(5, cand.Topic.EstimatedMinutes), remaining);
            items.Add(new DailyPlanItemPayload(
                cand.CourseId, "lesson", cand.Topic.Id,
                $"学习：{cand.Topic.Title}", alloc, cand.GainPerMin * 100.0, "highest_gain_per_minute"));
            planned += alloc;
        }

        return new DailyPlanPayload(localDate, budgetMinutes, planned, items);
    }

    private static int? ComputeDaysUntilExam(string? examDate, string localDate)
    {
        if (!DateOnly.TryParseExact(examDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exam)
            || !DateOnly.TryParseExact(localDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var today))
        {
            return null;
        }

        // 已过期考试不再占领“距考试 ≤2 天”最高优先级，避免永久阻塞常规新课学习。
        var diff = exam.DayNumber - today.DayNumber;
        return diff < 0 ? null : diff;
    }
}

/// <summary>
/// 75% 答对概率阶梯选题器（纯函数）：避开近期做过的题，答对升难度、答错降难度。
/// </summary>
public static class AdaptiveExerciseSelector
{
    public static ExercisePayload? SelectNext(
        IReadOnlyList<ExercisePayload> pool,
        double estimatedMastery,
        IReadOnlySet<string> recentExerciseIds,
        bool? lastWasCorrect = null)
    {
        var eligible = pool
            .Where(e => e.Review.Status != "disputed")
            .ToList();
        if (eligible.Count == 0)
        {
            return null;
        }

        var preferred = eligible.Where(e => !recentExerciseIds.Contains(e.Id)).ToList();
        var candidates = preferred.Count > 0 ? preferred : eligible;

        // 掌握度越高目标难度越高；上一题答对则 +0.5 级，答错则 -0.5 级。
        var targetDifficulty = 1.0 + Math.Clamp(estimatedMastery, 0.0, 1.0) * 4.0;
        if (lastWasCorrect == true) targetDifficulty += 0.5;
        else if (lastWasCorrect == false) targetDifficulty -= 0.5;
        targetDifficulty = Math.Clamp(targetDifficulty, 1.0, 5.0);

        return candidates
            .OrderBy(e => Math.Abs(e.Difficulty - targetDifficulty))
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .First();
    }
}
