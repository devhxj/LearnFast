using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;

namespace LearnFast.Core.Grading;

/// <summary>按课程中的细则验收各项原始分。模型和自评都不能增删评分项、改动权重或指定总分。</summary>
public static class RubricScoring
{
    /// <summary>多评分者的归一化分差超过四分之一时，交给独立裁判按同一套细则重评。</summary>
    public static bool NeedsJudge(IReadOnlyList<OpenEndedGradePayload> grades) =>
        grades.Count > 1 && grades.Max(g => g.NormalizedScore) - grades.Min(g => g.NormalizedScore) > 0.25;

    public static bool HasValidCriteria(ExercisePayload exercise) =>
        exercise.Type == LearnFastDomainConstants.ExerciseTypes.OpenEnded &&
        exercise.RubricCriteria is { Count: > 0 } rules &&
        rules.All(c => c is { MaxPoints: > 0 } && !string.IsNullOrWhiteSpace(c.Id) && !string.IsNullOrWhiteSpace(c.Title)) &&
        rules.DistinctBy(c => c.Id, StringComparer.Ordinal).Count() == rules.Count &&
        double.IsFinite(rules.Sum(c => c.MaxPoints));

    /// <summary>按细则顺序重排、换算得分。缺项、重复、未知项、非有限值或模型未说明理由时拒绝整份答复。</summary>
    public static OpenEndedGradePayload Grade(ExercisePayload exercise, IReadOnlyList<CriterionGradePayload> points,
        bool selfGraded, string feedback = "")
    {
        if (!TryScore(exercise, points, selfGraded, out var ordered, out var max, out var ratio))
            throw new InvalidDataException("invalid_rubric_score");
        return new(ratio, false, false, selfGraded, [ratio], feedback) { MaxPoints = max, Criteria = ordered };
    }

    /// <summary>读取历史记录时只核对分项和原卷的可解释性，不重新请求评分。兼容只保存总分的旧评分者。</summary>
    public static bool IsValid(OpenEndedGradePayload? grade, ExercisePayload? exercise = null)
    {
        if (grade is not { NormalizedScore: >= 0 and <= 1, GraderScores.Count: > 0, Feedback: not null }
            || !grade.GraderScores.All(s => s is >= 0 and <= 1)
            || grade.MaxPoints is { } total && (!double.IsFinite(total) || total <= 0)
            || grade.UsedJudgeTieBreak && !grade.UsedMultiGrader || grade.SelfGraded && grade.UsedMultiGrader
            || grade.UsedMultiGrader != (grade.GraderScores.Count > 1)) return false;
        if (grade.Criteria is not { } entries) return true;
        if (exercise is null)
            return entries.Count > 0 && entries.All(c => c is { Points: >= 0 } && double.IsFinite(c.Points)
                && !string.IsNullOrWhiteSpace(c.Id) && (grade.SelfGraded || !string.IsNullOrWhiteSpace(c.Reason)))
                && entries.DistinctBy(c => c.Id, StringComparer.Ordinal).Count() == entries.Count;
        return TryScore(exercise, entries, grade.SelfGraded, out _, out var max, out var ratio)
            && max == grade.MaxPoints && ratio == grade.NormalizedScore;
    }

    private static bool TryScore(ExercisePayload exercise, IReadOnlyList<CriterionGradePayload> points, bool selfGraded,
        out CriterionGradePayload[] ordered, out double max, out double ratio)
    {
        ordered = [];
        max = ratio = 0;
        if (!HasValidCriteria(exercise) || points.Count != exercise.RubricCriteria!.Count) return false;
        var byId = new Dictionary<string, CriterionGradePayload>(StringComparer.Ordinal);
        foreach (var point in points)
            if (point is null || string.IsNullOrWhiteSpace(point.Id) || !byId.TryAdd(point.Id, point)
                || !selfGraded && string.IsNullOrWhiteSpace(point.Reason)) return false;
        ordered = new CriterionGradePayload[points.Count];
        double earned = 0;
        for (var i = 0; i < ordered.Length; i++)
        {
            var rule = exercise.RubricCriteria[i];
            if (!byId.TryGetValue(rule.Id, out var item) || !double.IsFinite(item.Points)
                || item.Points < 0 || item.Points > rule.MaxPoints) return false;
            ordered[i] = item;
            max += rule.MaxPoints;
            earned += item.Points;
        }
        ratio = earned / max;
        return true;
    }

    /// <summary>以整份评分的中位数为准，不能把不同评分者各自最宽松的分项拼在一起。</summary>
    /// <remarks>偶数份取中间两份逐项平均。旧协议没有分项时，保留中位总分，避免杜撰理由。</remarks>
    public static OpenEndedGradePayload Combine(ExercisePayload exercise, IReadOnlyList<OpenEndedGradePayload> grades,
        OpenEndedGradePayload? judge = null)
    {
        if (grades.Count == 0 || grades.Any(g => !IsValid(g, exercise) || g.SelfGraded || g.UsedMultiGrader)
            || NeedsJudge(grades) != (judge is not null)
            || judge is not null && (!IsValid(judge, exercise) || judge.SelfGraded || judge.UsedMultiGrader))
            throw new InvalidDataException("invalid_rubric_score");
        if (grades.Count == 1) return grades[0];
        var ordered = grades.OrderBy(g => g.NormalizedScore).ToArray();
        var a = ordered[(grades.Count - 1) / 2];
        var b = ordered[grades.Count / 2];
        var selected = judge ?? a;
        if (judge is null && grades.Count % 2 == 0)
        {
            if (a.Criteria is { } left && b.Criteria is { } right)
            {
                var other = right.ToDictionary(p => p.Id, StringComparer.Ordinal);
                selected = Grade(exercise, left.Select(item =>
                {
                    var second = other[item.Id];
                    // 两个合法原始分相加仍可能溢出，使用差值求中点。
                    return new CriterionGradePayload(item.Id, item.Points + (second.Points - item.Points) / 2,
                        Join([item.Reason, second.Reason]));
                }).ToArray(), false);
            }
            else selected = new((a.NormalizedScore + b.NormalizedScore) / 2, false, false, false, [], "");
        }
        return selected with
        {
            UsedMultiGrader = true, UsedJudgeTieBreak = judge is not null, JudgeFeedback = judge?.Feedback,
            GraderScores = grades.Select(g => g.NormalizedScore).ToArray(),
            Feedback = Join(grades.Select(g => g.Feedback))
        };

        static string Join(IEnumerable<string?> lines) => string.Join("\n", lines.Where(l => !string.IsNullOrWhiteSpace(l))
            .Distinct(StringComparer.Ordinal));
    }
}
