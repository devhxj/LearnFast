using System.Globalization;
using System.Text.Json;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Core.Grading;

public sealed partial class GradingEngine
{
    /// <summary>改答案沿用答题控件的输入协议。转换成功后仍须自检并校验整份课程。</summary>
    public static JsonElement? ParseAnswerKey(ExercisePayload exercise, string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var text = input.Trim();
        var json = ContractsJsonContext.Default;
        switch (exercise.Type)
        {
            case Types.SingleChoice:
                return TryParseChoiceIndex(text, exercise.Options?.Count ?? 0, out var index)
                    ? JsonSerializer.SerializeToElement(index, json.Int32) : null;
            case Types.MultiChoice or Types.Ordering:
                var tokens = exercise.Type == Types.Ordering ? SplitOrdering(text) : SplitChoices(text);
                var indices = new int[tokens.Length];
                for (var i = 0; i < tokens.Length; i++)
                    if (!TryParseChoiceIndex(tokens[i], exercise.Options?.Count ?? 0, out indices[i])) return null;
                return JsonSerializer.SerializeToElement(indices, json.Int32Array);
            case Types.TrueFalse:
                return bool.TryParse(text, out var flag) ? JsonSerializer.SerializeToElement(flag, json.Boolean) : null;
            case Types.ShortAnswer or Types.Expression:
                return JsonSerializer.SerializeToElement(text, json.String);
            case Types.Numeric:
                if (!TryParseNumericWithUnit(text, out var value, out var unit)) return null;
                if (!string.IsNullOrEmpty(unit) && !TryConvertUnit(exercise, unit, ref value)) return null;
                return double.IsFinite(value) ? JsonSerializer.SerializeToElement(value, json.Double) : null;
            case Types.Matching or Types.DiagramLabeling:
                return TryParseKeyValuePairs(text, out var pairs, unique: true)
                    ? JsonSerializer.SerializeToElement(pairs, json.DictionaryStringString) : null;
            case Types.CurvePrediction:
                var samples = SplitSamples(text);
                var values = new double[samples.Length];
                for (var i = 0; i < samples.Length; i++)
                    if (!double.TryParse(samples[i], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])
                        || !double.IsFinite(values[i])) return null;
                return JsonSerializer.SerializeToElement(values, json.DoubleArray);
            default:
                return null;
        }
    }

    /// <summary>自答能判断答案是否可判，不能发现少写一个配对、缩短采样序列等对原题约束的改变。</summary>
    internal static bool FitsAnswerShape(ExercisePayload original, JsonElement answer)
    {
        switch (original.Type)
        {
            case Types.MultiChoice or Types.Ordering:
                if (answer.ValueKind != JsonValueKind.Array || answer.GetArrayLength() == 0) return false;
                var seen = new HashSet<int>();
                foreach (var item in answer.EnumerateArray())
                    if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out var idx) || !seen.Add(idx)) return false;
                return original.Type != Types.Ordering || seen.Count == ItemCount(original);
            case Types.CurvePrediction:
                return answer.ValueKind == JsonValueKind.Array && answer.GetArrayLength() == ItemCount(original);
            case Types.Matching or Types.DiagramLabeling:
                if (answer.ValueKind != JsonValueKind.Object) return false;
                var required = PairKeys(original).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var property in answer.EnumerateObject())
                    if (!required.Remove(property.Name) || property.Value.ValueKind != JsonValueKind.String ||
                        string.IsNullOrWhiteSpace(property.Value.GetString())) return false;
                return required.Count == 0;
            case Types.ShortAnswer or Types.Expression:
                return answer.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(answer.GetString());
            default:
                return true;
        }
    }

    /// <summary>优先使用公开题面声明的数量。旧题面仅有答案数组时只取长度，不能将标准值预填给学习者。</summary>
    public static int ItemCount(ExercisePayload exercise) => exercise switch
    {
        { Type: Types.Ordering, Options.Count: > 0 } => exercise.Options.Count,
        { Type: Types.CurvePrediction, PredictionSamplePoints.Count: > 0 } => exercise.PredictionSamplePoints.Count,
        { Answer: { ValueKind: JsonValueKind.Array } key } => key.GetArrayLength(),
        _ => 0
    };

    /// <summary>只展示需要填写的项目名。旧课程没有锚点数组时按名称排序，避免按标准答案的顺序提示。</summary>
    public static IReadOnlyList<string> PairKeys(ExercisePayload exercise) =>
        exercise is { Type: Types.DiagramLabeling, LabelTargets.Count: > 0 }
            ? exercise.LabelTargets.Select(t => t.PartId).ToArray()
            : exercise.Answer is { ValueKind: JsonValueKind.Object } key
                ? key.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray() : [];

    private static string[] SplitOrdering(string text) =>
        text.Split([',', '，', ' ', ';', '；', '>', '→'], StringSplitOptions.RemoveEmptyEntries);

    private static string[] SplitSamples(string text) =>
        text.Trim().TrimStart('[').TrimEnd(']').Split([',', '，', ' ', ';'], StringSplitOptions.RemoveEmptyEntries);

    private static bool TryConvertUnit(ExercisePayload exercise, string actualUnit, ref double value)
    {
        var target = exercise.Unit?.Trim();
        if (string.IsNullOrEmpty(target)) return false;
        if (string.Equals(actualUnit, target, StringComparison.OrdinalIgnoreCase)) return true;
        if (!TryLookupUnitFactor(exercise.UnitTable, actualUnit, out var factor) ||
            !TryLookupUnitFactor(exercise.UnitTable, target, out var basis) || basis == 0) return false;
        value = value * factor / basis;
        return double.IsFinite(value);
    }
}
