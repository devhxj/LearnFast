using LearnFast.Contracts;
using LearnFast.Contracts.Course;

namespace LearnFast.Core.Validation;

public sealed partial class CourseValidator
{
    /// <summary>仅校验读取所需的结构。缺失的可选字段、未知扩展和旧版的数量配额不影响打开已有课程。</summary>
    /// <remarks>JSON 的显式 null 可以覆盖非空集合初始化器，不能仅依赖 C# 可空注解。</remarks>
    public static bool IsReadableManifest(CourseManifestPayload? manifest) =>
        manifest is not null && !string.IsNullOrWhiteSpace(manifest.Id) && manifest.Title is not null &&
        manifest.Language is not null && manifest.Topics is not null && manifest.Citations is not null &&
        (manifest.CoverSha256 is null || IsCoverDigest(manifest.CoverSha256)) &&
        manifest.Glossary is not null && manifest.FormulaSheet is not null && manifest.ExamTemplates is not null &&
        manifest.Topics.All(t => t is not null && IsValidTopicId(t.Id) && t.Title is not null && Strings(t.PrereqTopicIds)) &&
        manifest.Topics.Select(t => t.Id).Distinct(StringComparer.Ordinal).Count() == manifest.Topics.Count &&
        manifest.Citations.Values.All(c => c?.Locator?.Kind is not null && !string.IsNullOrWhiteSpace(c.SourceId)) &&
        manifest.Glossary.All(ValidGlossaryEntry) &&
        manifest.FormulaSheet.All(f => f is not null && f.Title is not null && f.Latex is not null && OptionalStrings(f.Refs)) &&
        manifest.ExamTemplates.All(e => ReadableExamTemplate(e, id => manifest.Topics.Any(t => t.Id == id))
            && e.SourceRefs.All(id => manifest.Citations.TryGetValue(id, out var citation) && !string.IsNullOrWhiteSpace(citation.Quote)));

    /// <summary>封面引用是宿主生成的规范摘要，不能包含文件路径、URL 或模型给出的标识。</summary>
    public static bool IsCoverDigest(string? value) => value is { Length: 71 } &&
        value.StartsWith("sha256:", StringComparison.Ordinal) && !value.AsSpan(7).ContainsAnyExcept("0123456789abcdef");

    /// <summary>课、题、卡内部的数组和对象必须可被显示、检索与评分。未知块按不透明数据保留。</summary>
    public static bool IsReadableTopic(TopicFilePayload? topic) =>
        topic is { Lessons: not null, Exercises: not null, Cards: not null, Templates: not null }
        && topic.Lessons.All(l => l is { Steps: not null, Title: not null, Id: not null }
            && Strings(l.CardIds) && Strings(l.ExerciseIds)
            && l.Steps.All(step => step is not null && step.All(ReadableBlock)))
        && topic.Exercises.All(IsReadableExercise)
        && topic.Cards.All(c => c is { Id: not null, Front: not null, Back: not null, TopicId: not null }
            && Strings(c.Refs) && c.Cloze?.Any(part => part?.Text is null) != true)
        && topic.Templates.All(t => t is { Pattern: not null } && Strings(t.Refs)
            && t.Parameters?.Values.Any(p => p is null || !OptionalStrings(p.Choices)) != true);

    /// <summary>主题、历史对话和已开考的试卷均可持有独立题目快照。这里只确认字段可读取，新增题目仍须通过草稿校验。</summary>
    public static bool IsReadableExercise(ExercisePayload? e) =>
        e is { Type: not null, Id: not null, TopicId: not null, Prompt: not null, Review: not null, Solution: not null }
        && Strings(e.Hints) && Strings(e.Refs) && OptionalStrings(e.Options) && OptionalStrings(e.Variables)
        && OptionalStrings(e.AcceptedAnswers) && e.Domain?.Values.Any(domain => domain is null) != true
        && e.Diagnosis?.Values.Any(value => value is null) != true
        && e.RubricCriteria?.Any(r => r is null || string.IsNullOrWhiteSpace(r.Id) || r.Title is null) != true
        && e.Primitives?.Any(p => p is null || p.Coordinates is null) != true
        && e.LabelTargets?.Any(t => t is null || string.IsNullOrWhiteSpace(t.PartId) || t.Label is null) != true;

    private static bool ReadableBlock(ContentBlockPayload? block) =>
        block is { Type: not null } && (!LearnFastDomainConstants.BlockTypes.IsKnown(block.Type) ||
            (Strings(block.Refs) && OptionalStrings(block.Options) &&
            block.Scenes?.Any(scene => scene is null || scene.Title is null || scene.Caption is null || scene.Focus is null) != true &&
            block.Primitives?.Any(p => p is null || p.Coordinates is null) != true
            && block.Diagnosis?.Values.Any(value => value is null) != true));

    private static bool ValidGlossaryEntry(GlossaryEntryPayload? entry) =>
        entry is { Term: not null, Definition: not null } && OptionalStrings(entry.Aliases);

    private static bool Strings(IReadOnlyList<string>? items) => items is not null && items.All(item => item is not null);
    private static bool OptionalStrings(IReadOnlyList<string>? items) => items is null || Strings(items);
}
