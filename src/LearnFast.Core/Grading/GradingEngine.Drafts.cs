using System.Globalization;
using System.Text.Json;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Exercises;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Core.Grading;

public sealed partial class GradingEngine
{
    /// <summary>供交卷前检查使用。只看公开的填写要求和语法，不比较标准答案，也不调用评分服务。</summary>
    public static bool IsResponseComplete(ExercisePayload exercise, string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return false;
        switch (exercise.Type)
        {
            case Types.Ordering:
                return ReadOrder(exercise, input) is { Count: > 0 } order && order.Count == ItemCount(exercise);
            case Types.Matching or Types.DiagramLabeling:
                var pairs = ReadPairs(input);
                var keys = PairKeys(exercise);
                return keys.Count > 0 && keys.Count == pairs.Count && keys.All(k => !string.IsNullOrWhiteSpace(pairs.GetValueOrDefault(k)));
            case Types.CurvePrediction:
                var samples = SplitSamples(input);
                return samples.Length == ItemCount(exercise) && samples.Length > 0 && samples.All(v => TrySample(v, out _));
            default:
                return true;
        }
    }

    /// <summary>按判分器的输入语法恢复选项。数字草稿为零基编号，判断题的“1”始终表示对。</summary>
    public static HashSet<int> ReadChoices(ExercisePayload exercise, string draft)
    {
        if (string.IsNullOrWhiteSpace(draft)) return [];
        return exercise.Type switch
        {
            Types.TrueFalse when ReadBoolean(draft) is { } flag => [flag ? 0 : 1],
            Types.SingleChoice when TryParseChoiceIndex(draft, exercise.Options?.Count ?? 0, out var index) => [index],
            Types.MultiChoice when TryReadMultiple(exercise, draft, out var indices, out _) => indices,
            _ => []
        };
    }

    private static bool? ReadBoolean(string? input) => NormalizeBasic(input) switch
    {
        "true" or "t" or "1" or "对" or "正确" or "是" or "yes" or "y" => true,
        "false" or "f" or "0" or "错" or "错误" or "否" or "no" or "n" => false,
        _ => null
    };

    private static bool TryReadMultiple(ExercisePayload exercise, string input, out HashSet<int> indices, out string? invalid)
    {
        indices = [];
        invalid = null;
        foreach (var part in SplitChoices(input))
        {
            if (!TryParseChoiceIndex(part, exercise.Options?.Count ?? 0, out var index))
            {
                invalid = part;
                return false;
            }
            indices.Add(index);
        }
        return true;
    }

    /// <summary>恢复部分排序，兼容字母与零基编号。损坏、重复和越界的序列无法作为按钮状态。</summary>
    public static IReadOnlyList<int> ReadOrder(ExercisePayload exercise, string input)
    {
        var count = ItemCount(exercise);
        var seen = new HashSet<int>();
        var order = new List<int>();
        foreach (var token in SplitOrdering(input))
        {
            if (count == 0 || !TryParseChoiceIndex(token, count, out var index) || !seen.Add(index)) return [];
            order.Add(index);
        }
        return order;
    }

    /// <summary>读兼容旧的键值串，写固定为 JSON，避免标点、空格和正在输入的半个答案改变分组。</summary>
    public static Dictionary<string, string> ReadPairs(string input) =>
        TryParseKeyValuePairs(input, out var pairs, unique: true) ? pairs : new(StringComparer.OrdinalIgnoreCase);

    public static string WritePairs(Dictionary<string, string> pairs) => pairs.Values.All(string.IsNullOrEmpty) ? "" :
        JsonSerializer.Serialize(pairs, ContractsJsonContext.Default.DictionaryStringString);

    /// <summary>横坐标仅来自题面。未声明采样位置的旧题按采样序号排列。</summary>
    public static IReadOnlyList<double> SamplePositions(ExercisePayload exercise) =>
        exercise.PredictionSamplePoints is { Count: > 0 } points ? points :
            Enumerable.Range(0, ItemCount(exercise)).Select(i => (double)i).ToArray();

    /// <summary>恢复与公开横坐标对齐的格子。未填项保留位置，不能左移相邻样本。</summary>
    public static string[] ReadSamples(ExercisePayload exercise, string input)
    {
        var raw = SplitSamples(input);
        return Enumerable.Range(0, ItemCount(exercise)).Select(i => i < raw.Length ? raw[i] : "").ToArray();
    }

    /// <summary>报告展示不能像输入格那样截去多余点或吞掉坏的序列。数量无法对齐时由调用方显示原文。</summary>
    public static bool TryReadSampleResponse(ExercisePayload exercise, string input, out string[] values)
    {
        values = SplitSamples(input);
        return values.Length > 0 && values.Length == ItemCount(exercise);
    }

    /// <summary>完整数字仍使用原有数值串。部分草稿用字符串数组承载空格、逗号及未输完的指数。</summary>
    public static string WriteSamples(string[] samples) => samples.All(string.IsNullOrEmpty) ? "" :
        samples.All(v => TrySample(v, out _) && v == v.Trim()) ? string.Join(',', samples) :
            JsonSerializer.Serialize(samples, ContractsJsonContext.Default.StringArray);

    public static bool TrySample(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    /// <summary>共用采样坐标约束。端点各自有限仍可能在计算跨度时溢出，画板也必须能表示跨度。</summary>
    public static bool ValidPredictionAxes(IReadOnlyList<double> x, PredictionRangePayload? range)
    {
        if (x.Count == 0 || !double.IsFinite(x[^1] - x[0])) return false;
        for (var i = 1; i < x.Count; ++i)
            if (!(x[i] > x[i - 1])) return false;
        return range is null || (double.IsFinite(range.Max - range.Min) && range.Min < range.Max);
    }

    private static string[] SplitSamples(string text)
    {
        var content = text.Trim();
        if (content.StartsWith('[') != content.EndsWith(']')) return [];
        if (content.StartsWith('['))
        {
            if (content.Contains('"'))
            {
                try
                {
                    return JsonSerializer.Deserialize(content, ContractsJsonContext.Default.StringArray)?
                        .Select(s => s ?? "").ToArray() ?? [];
                }
                catch (JsonException) { return []; }
            }
            content = content[1..^1].Trim();
        }
        if (content.Length == 0) return [];
        return content.IndexOfAny([',', '，', ';', '；']) >= 0
            ? content.Split([',', '，', ';', '；'], StringSplitOptions.TrimEntries)
            : content.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    /// <summary>标准答案自检前核对公开题面约束，确保同一组控件可以填写、恢复和更正这道题。</summary>
    private static bool HasValidFields(ExercisePayload ex, JsonElement key)
    {
        if (!FitsAnswerShape(ex, key)) return false;
        switch (ex.Type)
        {
            case Types.Ordering:
                return ex.Options is null || (ex.Options.Count > 0 && ex.Options.All(o => !string.IsNullOrWhiteSpace(o))
                    && ex.Options.Distinct(StringComparer.Ordinal).Count() == ex.Options.Count);
            case Types.Matching or Types.DiagramLabeling:
                var keys = PairKeys(ex);
                if (keys.Count == 0 || keys.Any(k => string.IsNullOrWhiteSpace(k) || k != k.Trim())
                    || keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Count) return false;
                return ex.Type != Types.DiagramLabeling || ex.Primitives is null || ExerciseDiagram.Create(ex) is not null;
            case Types.CurvePrediction:
                if (ex.Tolerance is { } tolerance && (!double.IsFinite(tolerance) || tolerance < 0)) return false;
                if (!ValidPredictionAxes(ex.PredictionSamplePoints ?? SamplePositions(ex), ex.PredictionYRange)) return false;
                if (ex.PredictionYRange is not { } y) return true;
                return key.EnumerateArray().All(n =>
                    n.ValueKind == JsonValueKind.Number && n.TryGetDouble(out var v) && v >= y.Min && v <= y.Max);
            default:
                return true;
        }
    }
}
