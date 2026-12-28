using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;

namespace LearnFast.Core.Diagrams;

/// <summary>课程函数图的封闭绘制规格。先解析有界表达式和坐标，再按显式参数采样，滑杆不改写课程内容。</summary>
public sealed class FunctionPlot
{
    private static readonly string[] Colors = ["indigo", "cinnabar", "moss", "ochre"];
    private readonly List<MathExpressionEngine.ExprNode> _curves = [];
    public IReadOnlyList<string> Expressions { get; }
    public IReadOnlyList<PlotParameterPayload> Parameters { get; }
    public double XMin { get; }
    public double XMax { get; }
    private readonly double[]? _yRange;

    private FunctionPlot(ContentBlockPayload source, IReadOnlyList<string> expressions, double min, double max)
    {
        Expressions = expressions;
        Parameters = source.Parameters ?? [];
        XMin = min;
        XMax = max;
        _yRange = source.YRange;
    }

    private static bool ValidRange(double min, double max) => min < max && double.IsFinite(max - min);

    /// <summary>兼容旧课的 expression / x_min / x_max。新旧载荷同时出现时拒绝歧义，参数名沿用数学引擎的单字母变量。</summary>
    public static FunctionPlot? Create(ContentBlockPayload block)
    {
        if (block.Expressions is not null && block.Expression is not null
            || block.XRange is not null && (block.XMin is not null || block.XMax is not null)) return null;
        var expressions = block.Expressions ?? (block.Expression is { } expression ? [expression] : Array.Empty<string>());
        if (expressions.Count < 1 || expressions.Count > Colors.Length || block.Parameters?.Count > 6) return null;
        var range = block.XRange ?? (block.XMin is { } lo && block.XMax is { } hi ? [lo, hi] : null);
        if (range is not [var min, var max] || !ValidRange(min, max)
            || block.YRange is { } yr && (yr.Length != 2 || !ValidRange(yr[0], yr[1]))) return null;
        var result = new FunctionPlot(block, expressions, min, max);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in result.Parameters)
        {
            if (parameter?.Name is not [>= 'a' and <= 'z' or >= 'A' and <= 'Z'] || !names.Add(parameter.Name)
                || parameter.Name.ToLowerInvariant() is "x" or "e" || !ValidRange(parameter.Min, parameter.Max)
                || !(parameter.Step > 0 && parameter.Step <= parameter.Max - parameter.Min)
                || !double.IsFinite((parameter.Max - parameter.Min) / parameter.Step)
                || !(parameter.Value >= parameter.Min && parameter.Value <= parameter.Max)) return null;
        }
        var variables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in expressions)
        {
            if (!MathExpressionEngine.TryParse(item, out var parsed, out _) || parsed is null) return null;
            parsed.CollectVariables(variables);
            result._curves.Add(parsed);
        }
        variables.ExceptWith(["x", "pi", "e"]);
        return variables.SetEquals(names) ? result : null;
    }

    /// <summary>返回可交给 DiagramSerializer 的曲线。无定义点、超出纵轴范围的点和极点两侧断开，不能横跨渐近线。</summary>
    public DiagramSpec? Draw(IReadOnlyDictionary<string, double>? values = null, double zoom = 1)
    {
        if (!double.IsFinite(zoom) || zoom is < 0.25 or > 8) return null;
        var env = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in Parameters)
        {
            var value = values?.GetValueOrDefault(parameter.Name, parameter.Value) ?? parameter.Value;
            if (!(value >= parameter.Min && value <= parameter.Max)) return null;
            env[parameter.Name] = value;
        }
        var width = (XMax - XMin) / zoom;
        var min = XMin + (XMax - XMin - width) / 2;
        var max = min + width;
        if (!ValidRange(min, max)) return null;
        const int intervals = 160;
        var samples = new List<double[]>();
        var maxAbs = 1.0;
        foreach (var curve in _curves)
        {
            var ys = new double[intervals + 1];
            for (var i = 0; i <= intervals; ++i)
            {
                env["x"] = min + width * (i / (double)intervals);
                ys[i] = MathExpressionEngine.TryEvaluate(curve, env, out var value) ? value : double.NaN;
                if (double.IsFinite(ys[i])) maxAbs = Math.Max(maxAbs, Math.Abs(ys[i]));
            }
            samples.Add(ys);
        }

        var yMin = _yRange?[0] ?? -maxAbs;
        var yMax = _yRange?[1] ?? maxAbs;
        if (!ValidRange(yMin, yMax)) return null;
        const double extent = 46;
        double X(double x) => extent * (2 * ((x - min) / width) - 1);
        double Y(double y) => extent * (1 - 2 * ((y - yMin) / (yMax - yMin)));
        var parts = new List<DiagramPrimitive>();
        if (min <= 0 && max >= 0)
            parts.Add(new LinePrimitive(X(0), -extent, X(0), extent) { StrokeToken = "muted_ink", StrokeWidth = 0.8 });
        if (yMin <= 0 && yMax >= 0)
            parts.Add(new LinePrimitive(-extent, Y(0), extent, Y(0)) { StrokeToken = "muted_ink", StrokeWidth = 0.8 });

        for (var curve = 0; curve < samples.Count; ++curve)
        {
            var ys = samples[curve];
            var before = parts.Count;
            var segment = new List<(double, double)>();
            void Finish()
            {
                if (segment.Count >= 2)
                    parts.Add(new PolylinePrimitive(segment)
                    {
                        PartId = FormattableString.Invariant($"plot_{curve}_{parts.Count - before}"), Label = Expressions[curve],
                        SelectionGroup = FormattableString.Invariant($"plot_{curve}"),
                        StrokeToken = Colors[curve], StrokeWidth = 1.5
                    });
                segment = [];
            }
            for (var i = 0; i <= intervals; ++i)
            {
                var y = ys[i];
                if (!(y >= yMin && y <= yMax)) { Finish(); continue; }
                // 跨过陡峭间隔时再取中点，区分陡直线与位于两次采样之间的极点。
                if (segment.Count > 0 && Math.Abs(Y(y) - Y(ys[i - 1])) > extent / 2)
                {
                    env["x"] = min + width * ((i - 0.5) / intervals);
                    if (!MathExpressionEngine.TryEvaluate(_curves[curve], env, out var mid)
                        || mid < Math.Min(y, ys[i - 1]) || mid > Math.Max(y, ys[i - 1])) Finish();
                }
                segment.Add((extent * (2.0 * i / intervals - 1), Y(y)));
            }
            Finish();
            if (parts.Count == before) return null;
        }
        var spec = new DiagramSpec(string.Join(" · ", Expressions), parts);
        return DiagramSerializer.Validate(spec).IsValid ? spec : null;
    }
}
