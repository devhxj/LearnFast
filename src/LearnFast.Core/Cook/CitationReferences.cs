using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Core.Exercises;

namespace LearnFast.Core.Cook;

/// <summary>从已通过结构校验的教学内容枚举实际使用的引用。提交、复用和装配共用同一规则。</summary>
/// <remarks>只解释当前版本认识的块。未来扩展中的同名字段不授予对资料的访问权。</remarks>
public static class CitationReferences
{
    public static IEnumerable<string> FromOutline(CookOutlinePayload outline) =>
        outline.Topics.SelectMany(t => t.SourceRefs).Concat(outline.FormulaSheet.SelectMany(f => f.Refs ?? []))
            .Concat(outline.ExamTemplate?.SourceRefs ?? []);

    public static IEnumerable<string> FromLessons(IEnumerable<LessonPayload> lessons) =>
        lessons.SelectMany(l => l.Steps).SelectMany(s => s)
            .Where(b => LearnFastDomainConstants.BlockTypes.IsKnown(b.Type)).SelectMany(b => b.Refs);

    public static IEnumerable<string> FromExercises(IEnumerable<ExercisePayload> exercises) => exercises.SelectMany(e => e.Refs);

    public static IEnumerable<string> FromCards(IEnumerable<CardPayload> cards) => cards.SelectMany(c => c.Refs);

    public static IEnumerable<string> FromTopic(TopicFilePayload topic) =>
        FromLessons(topic.Lessons).Concat(FromExercises(topic.Exercises)).Concat(FromCards(topic.Cards))
            .Concat(topic.Templates.Where(ExerciseTemplateEngine.CanOffer)
                .SelectMany(t => t.Refs));
}
