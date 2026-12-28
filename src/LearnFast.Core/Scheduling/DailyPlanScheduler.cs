using LearnFast.Core.Calendar;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Exercises;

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
    public static int ReviewMinutes(int count) => (int)Math.Ceiling(Math.Max(0, count) * MinutesPerFlashcard);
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
        var today = StudyDate.Parse(localDate);
        var ordered = courses
            .Select(c => (Input: c, DaysLeft: StudyDate.DaysUntilExam(c.Manifest.ExamDate, today)))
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
            var need = ReviewMinutes(dueCount);
            var alloc = Math.Min(need, reviewCap - reviewUsed);
            items.Add(new DailyPlanItemPayload(
                course.Manifest.Id, "review", course.Manifest.Id,
                course.Manifest.Title, alloc, daysLeft is <= 7 ? 100 : 80, "due_review") { Count = dueCount });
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
                course.Manifest.Title, alloc, daysLeft is <= 7 ? 95 : 75, "due_mistake") { Count = dueMistakes });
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
                    course.Manifest.Title, diagMin, 90, "cold_start_diagnostic"));
                planned += diagMin;
            }
            else if (daysLeft is >= 3 and <= 7 && prediction.AttemptedWeightRatio >= 0.60 && budgetMinutes - planned >= 10)
            {
                var examMin = Math.Min(20, budgetMinutes - planned);
                items.Add(new DailyPlanItemPayload(
                    course.Manifest.Id, "mock_exam", course.Manifest.Id,
                    course.Manifest.Title, examMin, 88, "pre_exam_mock"));
                planned += examMin;
            }
            else if (daysLeft is <= 2 && budgetMinutes - planned >= 5)
            {
                var cramMin = Math.Min(10, budgetMinutes - planned);
                items.Add(new DailyPlanItemPayload(
                    course.Manifest.Id, "formula_review", course.Manifest.Id,
                    course.Manifest.Title, cramMin, 92, "final_cram"));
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

        // 每轮每门课只分到一个主题。考试近的先排，同一考试日按收益排序，同课仍先选预期收益最高的主题。
        var dates = ordered.ToDictionary(pair => pair.Input.Manifest.Id, pair => pair.DaysLeft ?? int.MaxValue, StringComparer.Ordinal);
        foreach (var cand in topicCandidates.GroupBy(c => c.CourseId, StringComparer.Ordinal)
            .SelectMany(group => group.OrderByDescending(c => c.GainPerMin).ThenBy(c => c.Topic.Id, StringComparer.Ordinal)
                .Select((candidate, round) => (candidate, round)))
            .OrderBy(c => c.round).ThenBy(c => dates[c.candidate.CourseId]).ThenByDescending(c => c.candidate.GainPerMin)
            .ThenBy(c => c.candidate.CourseId, StringComparer.Ordinal).Select(c => c.candidate))
        {
            if (planned >= budgetMinutes) break;
            var remaining = budgetMinutes - planned;
            var alloc = Math.Min(Math.Max(5, cand.Topic.EstimatedMinutes), remaining);
            items.Add(new DailyPlanItemPayload(
                cand.CourseId, "lesson", cand.Topic.Id,
                cand.Topic.Title, alloc, cand.GainPerMin * 100.0, "highest_gain_per_minute"));
            planned += alloc;
        }

        return new DailyPlanPayload(localDate, budgetMinutes, planned, items)
        {
            Study = LearningStatsCalculator.SummarizeToday(courses, localDate),
            Exams = ordered.Where(x => x.DaysLeft.HasValue).Select(x =>
            {
                var course = x.Input.Manifest;
                return new ExamCountdownPayload(course.Id, course.Title, course.ExamDate!, x.DaysLeft!.Value);
            }).ToArray()
        };
    }
}

/// <summary>用衰减后的主题掌握度和近期首答推荐练习。题库缺少实测难度参数时，使用统一的五级估计。</summary>
public static class AdaptiveExerciseSelector
{
    /// <summary>冷启动时按考纲权重在未测主题各取一道代表题。时间不足时允许继续尝试其他主题的短题。</summary>
    public static IReadOnlyList<ExercisePayload> Diagnostic(CourseManifestPayload course, IEnumerable<ExercisePayload> pool,
        ProgressPayload progress, IMasteryCalculator mastery, DateTimeOffset now, int minutes)
    {
        var available = pool.Where(ExerciseEligibility.CanPractice).ToLookup(e => e.TopicId, StringComparer.Ordinal);
        var result = new List<ExercisePayload>();
        foreach (var topic in course.Topics.Where(t => t.Status == LearnFastDomainConstants.TopicStatuses.Ready)
            .OrderByDescending(t => t.Weight))
        {
            if (minutes <= 0) break;
            var estimate = mastery.Summarize(progress.TopicMastery.GetValueOrDefault(topic.Id) ?? new(), now);
            if (estimate.Level != "unseen") continue;
            var candidates = available[topic.Id].Where(e => ExerciseEligibility.EstimatedMinutes(e) <= minutes).ToList();
            var question = SelectNext(candidates, estimate.Mean, progress.PracticeHistory.GetValueOrDefault(topic.Id));
            if (question is null) continue;
            minutes -= ExerciseEligibility.EstimatedMinutes(question);
            result.Add(question);
        }
        return result;
    }

    /// <summary>保留最近的不同题目。在完整练习一轮后优先重练最早的题目。</summary>
    public static ProgressPayload Record(ProgressPayload current, ExercisePayload question, bool independentCorrect)
    {
        var previous = current.PracticeHistory.GetValueOrDefault(question.TopicId)?.ExerciseIds ?? [];
        var recent = previous.Where(id => id != question.Id).Append(question.Id).TakeLast(12).ToArray();
        return current with { PracticeHistory = new(current.PracticeHistory, StringComparer.Ordinal)
            { [question.TopicId] = new(recent, independentCorrect, question.Difficulty) } };
    }

    public static ExercisePayload? SelectNext(IReadOnlyList<ExercisePayload> pool,
        double estimatedMastery, PracticeHistoryPayload? history)
    {
        var recent = history?.ExerciseIds ?? [];
        var eligible = pool.Where(ExerciseEligibility.CanPractice).ToArray();
        var ids = eligible.Select(e => e.Id).ToHashSet(StringComparer.Ordinal);
        var excluded = recent.Where(ids.Contains).TakeLast(Math.Max(0, ids.Count - 1)).ToHashSet(StringComparer.Ordinal);
        return SelectNext(eligible, estimatedMastery, excluded, history?.LastCorrect, history?.LastDifficulty);
    }

    public static ExercisePayload? SelectNext(
        IReadOnlyList<ExercisePayload> pool,
        double estimatedMastery,
        IReadOnlySet<string> recentExerciseIds,
        bool? lastWasCorrect = null,
        int? lastDifficulty = null)
    {
        var eligible = pool
            .Where(ExerciseEligibility.CanPractice)
            .ToList();
        if (eligible.Count == 0)
        {
            return null;
        }

        var preferred = eligible.Where(e => !recentExerciseIds.Contains(e.Id)).ToList();
        var candidates = preferred.Count > 0 ? preferred : eligible;

        // 当前课程没有逐题校准参数。以掌握度对应的五级位置为 75% 锚点，每增加一级预计答对赔率减半。
        // 相邻档可选时优先沿首答方向调整，缺档时仍按接近目标的程度选题，避免从最难直接跳到最易。
        const double target = 0.75;
        var anchor = 1.0 + Math.Clamp(estimatedMastery, 0.0, 1.0) * 4.0;
        var direction = lastWasCorrect switch { true => 1, false => -1, null => 0 };
        var previous = lastDifficulty is >= 1 and <= 5 ? lastDifficulty.Value : (int)Math.Round(anchor);
        var adjacent = previous + direction;
        if (direction != 0 && candidates.Any(e => e.Difficulty == adjacent))
            candidates = candidates.Where(e => e.Difficulty == adjacent).ToList();
        double Probability(int difficulty) => 1 / (1 + (1 - target) / target * Math.Pow(2, difficulty - anchor));
        return candidates
            .OrderBy(e => Math.Abs(Probability(e.Difficulty) - target))
            .ThenBy(e => e.Id, StringComparer.Ordinal)
            .First();
    }
}
