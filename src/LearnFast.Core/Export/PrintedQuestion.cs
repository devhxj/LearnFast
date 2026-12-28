using LearnFast.Contracts.Course;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Core.Export;

/// <summary>界面在导出前选择语言。无界面的调用方沿用英文标题，不必引用 UI 或加载本地化资源。</summary>
public sealed record ExportLabels
{
    public string Key { get; init; } = "Answer Key";
    public string Exercises { get; init; } = "Exercises";
    public string FormulaSheet { get; init; } = "Formula Sheet";
    public string Glossary { get; init; } = "Glossary";
    public string References { get; init; } = "Sources";
    public string ExamDate { get; init; } = "Exam Date";
    public string Language { get; init; } = "Language";
    public Func<string, string> ExerciseKind { get; init; } = kind => kind;
    public Func<int, int, string> QuestionTitle { get; init; } = (number, points) => $"{number}. ({points} pt)";
    public Func<int, long, string> Summary { get; init; } = (count, total) => $"Questions: {count} · {total} pt";
    public Func<SourceLocatorPayload, string> Location { get; init; } = loc => loc switch
    {
        { Kind: "page", Page: { } p } => $"p. {p}",
        { Kind: "slide", Slide: { } p } => $"slide {p}",
        { Kind: "time", Start: { } start, End: { } end } => $"{start:G}–{end:G} s",
        { Segment: { } segment } => $"#{segment}",
        _ => loc.Kind
    };
}

/// <summary>课程练习、Markdown 和 HTML 共用的公开题面。绝不携带参考答案、解析、作答或内部图元名。</summary>
internal sealed record PrintedQuestion(string Prompt, string Kind, IReadOnlyList<string> Options,
    IReadOnlyList<string> Fields, string? Diagram, IReadOnlyList<string> Criteria)
{
    public static PrintedQuestion Create(ExercisePayload ex, ExportLabels labels)
    {
        IReadOnlyList<string> options = ex.Type switch
        {
            Types.SingleChoice or Types.MultiChoice => ex.Options ?? [],
            Types.Ordering => Enumerable.Range(0, GradingEngine.ItemCount(ex)).Select(i => ExerciseAnswer.OptionLabel(ex, i)).ToArray(),
            Types.TrueFalse => ["✓", "✗"],
            _ => []
        };
        string? svg = null;
        IReadOnlyList<string> fields = [];
        IReadOnlyList<string> criteria = [];
        switch (ex.Type)
        {
            case Types.DiagramLabeling when ex.Primitives is not null:
                // 损坏题图不能降级为原始部件名，部件名本身可能就是答案。
                var diagram = ExerciseDiagram.Create(ex) ?? throw new InvalidDataException("invalid_diagram");
                svg = DiagramSerializer.RenderToSvg(diagram.Spec, WatercolorPalette.WarmPaper, showMarkers: true);
                fields = diagram.KeysByMarker.Keys.ToArray();
                break;
            case Types.DiagramLabeling or Types.Matching:
                fields = GradingEngine.PairKeys(ex);
                break;
            case Types.CurvePrediction:
                fields = GradingEngine.SamplePositions(ex).Select(x => FormattableString.Invariant($"x = {x:G}")).ToArray();
                if (ex.PredictionYRange is { } range)
                    criteria = [FormattableString.Invariant($"{range.Min:G} ≤ y ≤ {range.Max:G}")];
                break;
            case Types.OpenEnded:
                // 评分说明可能给出具体示例，空白试卷只展示项目名称和权重。
                criteria = (ex.RubricCriteria ?? []).Select(c => $"{c.Title} · {c.MaxPoints:G}").ToArray();
                break;
        }
        return new(ex.Prompt, labels.ExerciseKind(ex.Type), options, fields, svg, criteria);
    }
}
