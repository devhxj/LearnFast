using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Exercises;

namespace LearnFast.Core.Grading;

/// <summary>冻结的单题成绩。即使改课删除原题，仍可从持久化结果还原得分。</summary>
public sealed record ExamQuestionReport(string ExerciseId, string TopicId, string Outcome, double Score, double MaxScore);

/// <summary>模拟考报告。练习只从已评分的失分主题和当前可用题库中选取。</summary>
public sealed record ExamReportSummary(
    double TotalScore,
    double MaxScore,
    IReadOnlyDictionary<string, double> TopicScoreRatios,
    IReadOnlyList<ExamQuestionReport> Items)
{
    /// <summary>按原试卷顺序列出仍可作答的失分题。改课后已移除、移到其他主题或有争议的题不重练。</summary>
    public IReadOnlyList<ExercisePayload> WrongQuestions(IReadOnlyDictionary<string, ExercisePayload> pool) =>
        Items.Where(i => i.Score < i.MaxScore && pool.TryGetValue(i.ExerciseId, out var ex)
                && ex.TopicId == i.TopicId && ExerciseEligibility.CanPractice(ex))
            .Select(i => pool[i.ExerciseId]).ToList();

    /// <summary>按各主题失分分配专项练习名额。优先同类型未考题，题库不足时才重做失分题。</summary>
    public IReadOnlyList<ExercisePayload> Practice(IReadOnlyDictionary<string, ExercisePayload> pool, int maxCount)
    {
        if (maxCount <= 0 || TotalScore >= MaxScore) return [];
        var tested = Items.Select(i => i.ExerciseId).ToHashSet(StringComparer.Ordinal);
        var fresh = pool.Values.Where(e => !tested.Contains(e.Id) && ExerciseEligibility.CanPractice(e))
            .ToLookup(e => e.TopicId, StringComparer.Ordinal);
        var mistakes = WrongQuestions(pool).ToLookup(e => e.TopicId, StringComparer.Ordinal);
        // 每题满分已含分节权重。用失分除以本主题候选序号，按最高均数法给多个主题分配有限名额。
        return Items.Where(item => item.Score < item.MaxScore)
            .GroupBy(item => item.TopicId, StringComparer.Ordinal)
            .SelectMany(group =>
            {
                var lost = group.Sum(item => item.MaxScore - item.Score);
                var types = mistakes[group.Key].Select(e => e.Type).ToHashSet(StringComparer.Ordinal);
                return fresh[group.Key].OrderByDescending(e => types.Contains(e.Type)).ThenBy(e => e.Id, StringComparer.Ordinal)
                    .Concat(mistakes[group.Key]).Take(maxCount)
                    .Select((exercise, index) => (exercise, priority: lost / (index + 1)));
            })
            .OrderByDescending(candidate => candidate.priority)
            .Take(maxCount).Select(candidate => candidate.exercise).ToArray();
    }
}

/// <summary>集中处理试卷分值和判分。开放题先由调用方完成量规评分，历史结果不重复判分。</summary>
public static class ExamScoring
{
    public static int Points(ExamInstancePayload exam, string id) => Math.Max(1, exam.QuestionPoints.GetValueOrDefault(id, 1));

    public static IReadOnlyList<string> PendingRubrics(ExamInstancePayload exam, IReadOnlyDictionary<string, ExercisePayload> exercises) =>
        exam.QuestionIds.Where(id => !exam.Results.ContainsKey(id) && exercises.TryGetValue(id, out var item)
            && item.Type == LearnFastDomainConstants.ExerciseTypes.OpenEnded
            && !string.IsNullOrWhiteSpace(exam.DraftAnswers.GetValueOrDefault(id))).ToList();

    public static ExamReportSummary Score(ExamInstancePayload exam, IReadOnlyDictionary<string, ExercisePayload> exercises,
        IGradingEngine grading)
    {
        if (PendingRubrics(exam, exercises).Count > 0) throw new InvalidOperationException(nameof(PendingRubrics));
        var items = new List<ExamQuestionReport>(exam.QuestionIds.Count);
        foreach (var id in exam.QuestionIds)
        {
            var max = Points(exam, id);
            if (!exam.Results.TryGetValue(id, out var result))
            {
                if (!exercises.TryGetValue(id, out var ex)) throw new InvalidDataException(id);
                var grade = grading.Grade(ex, exam.DraftAnswers.GetValueOrDefault(id, ""));
                result = new(ex.TopicId, grade.Outcome, grade.Score * max);
            }
            items.Add(new(id, result.TopicId, result.Outcome, result.Earned, max));
        }
        var ratios = items.GroupBy(item => item.TopicId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Sum(i => i.Score) / group.Sum(i => i.MaxScore), StringComparer.Ordinal);
        return new(items.Sum(i => i.Score), items.Sum(i => i.MaxScore), ratios, items);
    }
}
