using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Core.Cook;
using LearnFast.Core.Exercises;
using LearnFast.Core.Validation;
using Operations = LearnFast.Contracts.LearnFastDomainConstants.CourseEditOperations;

namespace LearnFast.Core.Editing;

/// <summary>把单项改课意图映射为主题变更。课次已有显式列表时随题卡一起更新，空列表继续表示整主题。</summary>
public static class TopicRevision
{
    public static bool IsAddition(string operation) => operation is Operations.AddExercise or Operations.AddCard;

    public static bool RequiresSecondConfirmation(string operation, bool untrusted) => untrusted || !IsAddition(operation);

    /// <summary>只允许引用当前主题已经用到并且能展示原文的依据。按课文、习题、闪卡顺序去重。</summary>
    public static Dictionary<string, CitationPayload> Evidence(CourseManifestPayload manifest, TopicFilePayload topic) =>
        CitationReferences.FromTopic(topic).Distinct(StringComparer.Ordinal)
            .Where(id => manifest.Citations.TryGetValue(id, out var citation) && !string.IsNullOrWhiteSpace(citation.Quote))
            .ToDictionary(id => id, id => manifest.Citations[id], StringComparer.Ordinal);

    /// <summary>只从草稿提取指定操作允许的字段。更新不能更换原有编号，删除同步移除全部课次的关联。</summary>
    public static TopicFilePayload Apply(TopicFilePayload topic, string operation, TopicFilePayload draft, CourseEditOptions options)
    {
        if (draft.TopicId != topic.TopicId || !CourseValidator.IsReadableTopic(draft))
            throw new InvalidDataException("改课草案的主题或内容结构不符。");
        var lessonId = options.LessonId ?? topic.Lessons.FirstOrDefault()?.Id;
        if (lessonId is not null && !topic.Lessons.Any(l => l.Id == lessonId))
            throw new InvalidDataException("改课目标课次不存在。");
        var exerciseId = options.ExerciseId ?? topic.Exercises.FirstOrDefault()?.Id;
        if (operation is Operations.UpdateExercise or Operations.DeleteExercise && !topic.Exercises.Any(e => e.Id == exerciseId))
            throw new InvalidDataException("改课目标题目不存在。");

        return operation switch
        {
            Operations.AddExercise when draft.Exercises.Count > 0 => topic with
            {
                Exercises = [.. topic.Exercises, .. draft.Exercises],
                Lessons = topic.Lessons.Select(l => l.Id != lessonId || l.ExerciseIds.Count == 0 ? l :
                    l with { ExerciseIds = [.. l.ExerciseIds, .. draft.Exercises.Select(e => e.Id)] }).ToArray()
            },
            Operations.AddCard when draft.Cards.Count > 0 => topic with
            {
                Cards = [.. topic.Cards, .. draft.Cards],
                Lessons = topic.Lessons.Select(l => l.Id != lessonId || l.CardIds.Count == 0 ? l :
                    l with { CardIds = [.. l.CardIds, .. draft.Cards.Select(c => c.Id)] }).ToArray()
            },
            Operations.UpdateExercise when draft.Exercises is [var replacement] && replacement.Id == exerciseId => topic with
            {
                Exercises = topic.Exercises.Select(e => e.Id == exerciseId ? replacement : e).ToArray()
            },
            Operations.DeleteExercise => topic with
            {
                Exercises = topic.Exercises.Where(e => e.Id != exerciseId).ToArray(),
                Lessons = topic.Lessons.Select(l => l with { ExerciseIds = l.ExerciseIds.Where(id => id != exerciseId).ToArray() }).ToArray()
            },
            Operations.UpdateLesson when draft.Lessons is [var lesson] && lesson.Id == lessonId => topic with
            {
                Lessons = topic.Lessons.Select(l => l.Id == lessonId ? l with { Title = lesson.Title, Steps = lesson.Steps } : l).ToArray()
            },
            _ => throw new InvalidDataException("当前操作与提交的课、题、卡不匹配。")
        };
    }

    /// <summary>离线、无模型环境从真实引文生成可判分的题卡，遇到重复内容继续选取下一个位置。</summary>
    public static TopicFilePayload FromExcerpts(TopicFilePayload topic, IReadOnlyDictionary<string, CitationPayload> evidence,
        string planId, string operation, CourseEditOptions options)
    {
        var draft = new TopicFilePayload { TopicId = topic.TopicId };
        if (operation == Operations.DeleteExercise) return draft;
        if (operation == Operations.UpdateExercise)
        {
            var exercise = options.ExerciseId is null ? topic.Exercises.FirstOrDefault() : topic.Exercises.FirstOrDefault(e => e.Id == options.ExerciseId);
            if (exercise is null) throw new InvalidDataException("目标题目不存在。");
            var difficulty = options.Difficulty ?? Math.Min(5, exercise.Difficulty + 1);
            if (difficulty == exercise.Difficulty) throw new InvalidDataException("题目已是选定难度。");
            return draft with { Exercises = [exercise with { Difficulty = difficulty }] };
        }
        if (evidence.Count == 0) throw new InvalidDataException("当前主题缺少有出处的原文，无法生成改课草稿。");
        if (operation == Operations.UpdateLesson)
        {
            var lesson = options.LessonId is null ? topic.Lessons.FirstOrDefault() : topic.Lessons.FirstOrDefault(l => l.Id == options.LessonId);
            if (lesson is null) throw new InvalidDataException("目标课次不存在。");
            var (id, citation) = evidence.First();
            var callout = new ContentBlockPayload { Type = Contracts.LearnFastDomainConstants.BlockTypes.Callout, Markdown = citation.Quote, Refs = [id] };
            return draft with { Lessons = [lesson with { Steps = [.. lesson.Steps, new[] { callout }] }] };
        }

        var count = options.Count ?? 1;
        var exercises = new List<ExercisePayload>();
        var cards = new List<CardPayload>();
        var existing = topic.Exercises.Select(e => e.Prompt).Concat(topic.Cards.Select(c => c.Front)).ToHashSet(StringComparer.Ordinal);
        // 一次循环每条引文只取一处，避免第一句长引文独占整批。候选数受每主题配额限制。
        for (var variant = 0; variant < CourseScaleLimits.Default.MaxExercises * 3; variant++)
        {
            foreach (var (reference, citation) in evidence)
            {
                var index = exercises.Count + cards.Count + 1;
                var candidate = ExcerptExercise.Create($"e_{planId}_{index}", topic.TopicId, reference, citation.Quote, variant, options.Difficulty ?? 3);
                if (candidate is null || !existing.Add(candidate.Prompt)) continue;
                if (operation == Operations.AddCard)
                    cards.Add(new CardPayload { Id = $"c_{planId}_{index}", TopicId = topic.TopicId, Front = candidate.Prompt, Back = candidate.Solution, Refs = candidate.Refs });
                else exercises.Add(candidate);
                if (index == count) return draft with { Exercises = exercises, Cards = cards };
            }
        }
        throw new InvalidDataException("当前主题没有足够的不同原文可用于本次改课，请减少数量。");
    }
}
