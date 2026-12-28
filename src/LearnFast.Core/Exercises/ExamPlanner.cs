using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;

namespace LearnFast.Core.Exercises;

/// <summary>一次实际组卷的预览。分节数量按可用题库截断，开考直接使用同一份试题和分值。</summary>
public sealed record ExamPlan(string Title, IReadOnlyList<ExamSectionBlueprintPayload> Sections, ExamInstancePayload Instance)
{
    public long TotalPoints => Instance.QuestionPoints.Values.Sum(value => (long)value);
    public long MissingQuestions { get; init; }
    public bool UsedCourseFallback { get; init; }
}

/// <summary>模拟考、专项练习与阶梯选题共用题库的裁决边界。</summary>
public static class ExerciseEligibility
{
    public static bool CanPractice(ExercisePayload exercise) =>
        exercise.Review.Status != LearnFastDomainConstants.ExerciseReviewStatuses.Disputed;

    /// <summary>没有实测用时的题目，按五级难度折算分钟数，供组卷和限时诊断共同使用。</summary>
    public static int EstimatedMinutes(ExercisePayload exercise) => Math.Clamp(exercise.Difficulty, 1, 5);
}

/// <summary>根据分节模板或课程权重确定试卷。保留随机种子，以便用同一题库复现。</summary>
public static class ExamPlanner
{
    /// <summary>空主题集合表示涵盖全课。出题与组卷按同一范围判断是否需要某个题型。</summary>
    public static bool CoversTopic(ExamSectionBlueprintPayload section, string topicId) =>
        section.TopicIds.Count == 0 || section.TopicIds.Contains(topicId, StringComparer.Ordinal);

    /// <summary>没有样卷时每个主题一节，每题分值按主题权重计，难度等级折算为预计答题分钟数。</summary>
    public static ExamPlan Plan(string examId, CourseManifestPayload course, IReadOnlyCollection<ExercisePayload> pool, int seed)
    {
        ExamPlan? sample = null;
        if (course.ExamTemplates.FirstOrDefault() is { } template)
        {
            sample = Plan(examId, course.Id, template, pool, seed);
            if (sample.Instance.QuestionIds.Count > 0) return sample;
        }

        var available = pool.Where(ExerciseEligibility.CanPractice).ToLookup(e => e.TopicId, StringComparer.Ordinal);
        var sections = new List<ExamSectionBlueprintPayload>();
        long minutes = 0;
        foreach (var topic in course.Topics)
        {
            var items = available[topic.Id].ToList();
            if (items.Count == 0) continue;
            sections.Add(new(topic.Title, [topic.Id], items.Count, Math.Max(1, topic.Weight)));
            minutes += items.Sum(item => (long)ExerciseEligibility.EstimatedMinutes(item));
        }
        return Plan(examId, course.Id, new ExamTemplatePayload
        {
            Id = examId, Title = course.Title, Sections = sections, DurationMinutes = (int)Math.Min(minutes, int.MaxValue / 60)
        }, pool, seed) with { UsedCourseFallback = sample is not null, MissingQuestions = sample?.MissingQuestions ?? 0 };
    }

    /// <summary>先按题目 ID 排序消除文件枚举顺序影响，带种子抽样后按原节序和难度渐进排列。</summary>
    public static ExamPlan Plan(string examId, string courseId, ExamTemplatePayload template,
        IReadOnlyCollection<ExercisePayload> pool, int seed)
    {
        var eligible = pool.Where(ExerciseEligibility.CanPractice).DistinctBy(e => e.Id)
            .OrderBy(e => e.Id, StringComparer.Ordinal).ToArray();
        new Random(seed).Shuffle(eligible);
        var bySection = Allocate(template.Sections, eligible);
        var ids = new List<string>();
        var points = new Dictionary<string, int>(StringComparer.Ordinal);
        var sections = new List<ExamSectionBlueprintPayload>();
        for (var i = 0; i < template.Sections.Count; i++)
        {
            var section = template.Sections[i];
            var selected = bySection[i].OrderBy(e => e.Difficulty).ToArray();
            if (selected.Length == 0) continue;
            var weight = Math.Max(1, section.PointsPerQuestion);
            foreach (var exercise in selected)
            {
                ids.Add(exercise.Id);
                points.Add(exercise.Id, weight);
            }
            sections.Add(section with { QuestionCount = selected.Length, PointsPerQuestion = weight });
        }
        return new(template.Title, sections, new ExamInstancePayload
        {
            ExamId = examId, CourseId = courseId, Seed = seed,
            RemainingSeconds = Math.Clamp(template.DurationMinutes, 1, int.MaxValue / 60) * 60,
            QuestionPoints = points, QuestionIds = ids, CurrentQuestionId = ids.FirstOrDefault()
        }) { MissingQuestions = template.Sections.Sum(section => (long)section.QuestionCount) - ids.Count };
    }

    /// <summary>按分节容量做二分图匹配。先保留原节序的配额，再尽量填满后续节。</summary>
    /// <remarks>综合题区可能先抽走数值题区唯一可选的题。沿交替路径把综合区的题换成别的题，
    /// 可避免题库实际足够时误报缺题。按题库分配空间，不按外部模板声明的题量创建槽位。</remarks>
    private static ILookup<int, ExercisePayload> Allocate(IReadOnlyList<ExamSectionBlueprintPayload> sections, ExercisePayload[] pool)
    {
        var owner = new int[pool.Length];
        Array.Fill(owner, -1);
        var queue = new Queue<int>();
        var via = new Dictionary<int, (int From, int Question)>();
        var filled = 0;
        for (var i = 0; i < sections.Count && filled < pool.Length; i++)
        {
            for (var j = 0; j < sections[i].QuestionCount && filled < pool.Length; j++)
            {
                if (!TryFill(i)) break;
                filled++;
            }
        }
        return Enumerable.Range(0, pool.Length).Where(i => owner[i] >= 0).ToLookup(i => owner[i], i => pool[i]);

        bool TryFill(int start)
        {
            queue.Clear();
            via.Clear();
            queue.Enqueue(start);
            while (queue.TryDequeue(out var current))
            {
                var section = sections[current];
                for (var q = 0; q < pool.Length; q++)
                {
                    var assigned = owner[q];
                    if (assigned == start || via.ContainsKey(assigned) ||
                        (section.ExerciseType is not null && pool[q].Type != section.ExerciseType) ||
                        !CoversTopic(section, pool[q].TopicId)) continue;
                    if (assigned == -1)
                    {
                        owner[q] = current;
                        while (current != start)
                        {
                            var (from, question) = via[current];
                            owner[question] = from;
                            current = from;
                        }
                        return true;
                    }
                    via.Add(assigned, (current, q));
                    queue.Enqueue(assigned);
                }
            }
            return false;
        }
    }
}
