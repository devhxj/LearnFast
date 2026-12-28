using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Grading;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Core.Validation;

/// <summary>课程写入校验和外部课包显示共享的内容块解析规则。</summary>
public static class LessonContent
{
    private static readonly GradingEngine Grading = new();
    /// <summary>可视化配额只计入有渲染路径的块，图形参数由对应校验器继续检查。</summary>
    public static bool IsVisual(ContentBlockPayload block) => block.Type switch
    {
        LearnFastDomainConstants.BlockTypes.FunctionPlot => true,
        LearnFastDomainConstants.BlockTypes.Film => IsUnitCircle(block) || block.Primitives is { Count: > 0 },
        LearnFastDomainConstants.BlockTypes.Diagram => block.Kind is LearnFastDomainConstants.AssetSourceKinds.Primitives
            or LearnFastDomainConstants.AssetSourceKinds.Svg or LearnFastDomainConstants.AssetSourceKinds.Mermaid
            or LearnFastDomainConstants.AssetSourceKinds.Image || IsUnitCircle(block),
        _ => false
    };

    /// <summary>学习页、动画与导出共用的封闭几何。主题配色由各自的渲染器选择。</summary>
    public static readonly DiagramSpec UnitCircle = new("单位圆与参考角",
    [
        new AxisPrimitive(ShowGrid: true, Step: 25) { PartId = "axes", Label = "坐标轴", StrokeToken = "muted_ink", StrokeWidth = 0.8 },
        new CirclePrimitive(0, 0, 30) { PartId = "unit_circle", Label = "单位圆", StrokeToken = "indigo", FillToken = "card", StrokeWidth = 1.6, Opacity = 0.9 },
        new ArrowPrimitive(0, 0, -26, -15) { PartId = "ray", Label = "终边", StrokeToken = "cinnabar", StrokeWidth = 1.8 },
        new LinePrimitive(-26, -15, -26, 0) { PartId = "sin_proj", Label = "正弦投影", StrokeToken = "moss", StrokeWidth = 1.4 }
    ]);

    /// <summary>只为有封闭几何的插图构建图形。外部 SVG、照片和 Mermaid 不走原语序列化。</summary>
    public static DiagramSpec? ResolveIllustration(ContentBlockPayload block) => block.Kind switch
    {
        _ when block.Type == LearnFastDomainConstants.BlockTypes.Film && block.Primitives is not null => ResolveDiagram(block),
        _ when IsUnitCircle(block) => UnitCircle,
        LearnFastDomainConstants.AssetSourceKinds.Primitives => ResolveDiagram(block),
        _ => null
    };

    public static bool IsUnitCircle(ContentBlockPayload block) =>
        block.Kind == LearnFastDomainConstants.AssetSourceKinds.Builtin && block.Variant == "unit_circle";

    /// <summary>只把本机能显示、作答并判分的块设为分步门槛。坏题在外部课程中也不能卡住阅读。</summary>
    public static bool TryCreateQuestion(ContentBlockPayload block, [NotNullWhen(true)] out ExercisePayload? exercise)
    {
        exercise = null;
        if (block.Type != LearnFastDomainConstants.BlockTypes.Ask || string.IsNullOrWhiteSpace(block.Prompt)
            || block.Kind is not (Types.SingleChoice or Types.MultiChoice or Types.Numeric)
            || block.Answer is not { } answer) return false;
        if (block.Kind == Types.Numeric && (block.Options is { Count: > 0 } || answer.ValueKind != JsonValueKind.Number)) return false;
        var question = new ExercisePayload
        {
            Id = "ask", TopicId = "", Type = block.Kind, Options = block.Options, Answer = answer, Prompt = block.Prompt,
            Diagnosis = block.Diagnosis, Refs = block.Refs, Unit = block.Unit, Tolerance = block.Tolerance,
            UnitTable = block.UnitTable, IsApproximateData = block.IsApproximateData == true
        };
        if (Grading.SelfCheckAnswerKey(question).Outcome != LearnFastDomainConstants.GradingOutcomes.Correct) return false;
        exercise = question;
        return true;
    }

    public static bool ValidPlot(ContentBlockPayload block) => FunctionPlot.Create(block)?.Draw() is not null;

    /// <summary>资料图片只通过块内的已核引用定位。导入课程没有原件时由显示端保留图注。</summary>
    public static string? PictureReference(ContentBlockPayload block) =>
        block.Kind == LearnFastDomainConstants.AssetSourceKinds.Image && block.ImageRef is { Length: > 0 } id
        && block.Refs.Contains(id, StringComparer.Ordinal) ? id : null;

    /// <summary>Mermaid 仅交给本地渲染器。限制输入规模，排除外链、配置指令和原始标记，失败时可显示图注。</summary>
    public static bool ValidMermaid(string? source) =>
        !string.IsNullOrWhiteSpace(source) && source.Length <= CourseScaleLimits.Default.MaxBlockChars
        && source.Count(c => c == '\n') < DiagramBudgets.MaxPrimitives
        && !source.Contains("%%{", StringComparison.Ordinal) && !source.Contains("://", StringComparison.Ordinal)
        && !source.Contains("javascript:", StringComparison.OrdinalIgnoreCase)
        && !source.AsSpan().TrimStart().StartsWith("---");

    public static string? ValidSvg(ContentBlockPayload block) =>
        block.ExtraFields?.TryGetValue("svg", out var element) == true && element.ValueKind == JsonValueKind.String
            && SvgProfileValidator.Validate(element.GetString()).IsValid ? element.GetString() : null;

    public static DiagramSpec? ResolveDiagram(ContentBlockPayload block) => ResolveDiagram(block.Primitives, block.Title);

    /// <summary>课文和题面从相同的坐标格式构建图形，并遵守相同的原语和预算限制。</summary>
    public static DiagramSpec? ResolveDiagram(IReadOnlyList<DiagramPartPayload>? primitivesPayload, string? title)
    {
        if (primitivesPayload is not { Count: > 0 and <= DiagramBudgets.MaxPrimitives } parts) return null;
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
        var spec = new DiagramSpec(title ?? "", primitives);
        return DiagramSerializer.Validate(spec).IsValid ? spec : null;
    }
}
