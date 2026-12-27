using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Grading;

namespace LearnFast.Core.Validation;

/// <summary>课程写入校验和外部课包显示共享的内容块解析规则。</summary>
public static class LessonContent
{
    public static bool TryCreateQuestion(ContentBlockPayload block, [NotNullWhen(true)] out ExercisePayload? exercise)
    {
        exercise = null;
        if (block.Type != LearnFastDomainConstants.BlockTypes.Ask || block.Kind != LearnFastDomainConstants.ExerciseTypes.SingleChoice
            || string.IsNullOrWhiteSpace(block.Prompt) || block.Options is not { Count: >= 2 } options
            || options.Any(string.IsNullOrWhiteSpace) || options.Distinct(StringComparer.Ordinal).Count() != options.Count
            || block.Answer is not { ValueKind: JsonValueKind.Number } answer || !answer.TryGetInt32(out var index)
            || index < 0 || index >= options.Count) return false;
        exercise = new ExercisePayload
        {
            Id = "ask", TopicId = "", Type = block.Kind, Options = options, Answer = answer, Prompt = block.Prompt,
            Diagnosis = block.Diagnosis, Refs = block.Refs
        };
        return true;
    }

    public static bool ValidPlot(ContentBlockPayload block) =>
        block.Expression is { Length: > 0 and <= 512 } expression && block.XMin is { } min && block.XMax is { } max
        && double.IsFinite(max - min) && min < max && MathExpressionEngine.SampleCurve(expression, "x", min, max, 41).Count >= 2;

    public static string? ValidSvg(ContentBlockPayload block) =>
        block.ExtraFields?.TryGetValue("svg", out var element) == true && element.ValueKind == JsonValueKind.String
            && SvgProfileValidator.Validate(element.GetString()).IsValid ? element.GetString() : null;

    public static DiagramSpec? ResolveDiagram(ContentBlockPayload block)
    {
        if (block.Primitives is not { Count: > 0 and <= DiagramBudgets.MaxPrimitives } parts) return null;
        var primitives = new List<DiagramPrimitive>(parts.Count);
        foreach (var part in parts)
        {
            if (part?.Coordinates is not { Count: <= DiagramBudgets.MaxTotalControlPoints * 2 } p) return null;
            DiagramPrimitive? item = (part.Type, p.Count) switch
            {
                ("axis", 0) => new AxisPrimitive(),
                ("circle", 3) => new CirclePrimitive(p[0], p[1], p[2]),
                ("ellipse", 4) => new EllipsePrimitive(p[0], p[1], p[2], p[3]),
                ("rect", 4) => new RectPrimitive(p[0], p[1], p[2], p[3]),
                ("arrow", 4) => new ArrowPrimitive(p[0], p[1], p[2], p[3]),
                ("line", 4) => new LinePrimitive(p[0], p[1], p[2], p[3]),
                ("polygon", >= 6) when p.Count % 2 == 0 => new PolygonPrimitive(Points()),
                ("polyline", >= 4) when p.Count % 2 == 0 => new PolylinePrimitive(Points()),
                _ => null
            };
            if (item is null || string.IsNullOrWhiteSpace(part.StrokeToken)) return null;
            primitives.Add(item with { PartId = part.PartId, Label = part.Label, StrokeToken = part.StrokeToken, FillToken = part.FillToken });
            (double, double)[] Points() => Enumerable.Range(0, p.Count / 2).Select(i => (p[2 * i], p[2 * i + 1])).ToArray();
        }
        var spec = new DiagramSpec(block.Title ?? "", primitives);
        return DiagramSerializer.Validate(spec).IsValid ? spec : null;
    }
}
