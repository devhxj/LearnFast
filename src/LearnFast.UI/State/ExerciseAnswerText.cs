using System.Text.Json;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Course;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.App.State;

/// <summary>仅在学习者明确查看答案、交卷或人工核对时，将课程包答案键转换成可读选项、单位与配对。</summary>
internal static class ExerciseAnswerText
{
    /// <summary>显示当时的作答。保留原单位、格式错误和部分输入，只有选择项和结构化格子转成可读文字。</summary>
    internal static string FormatResponse(ExercisePayload? ex, string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return AppStrings.Get("exam.unanswered");
        if (ex is null) return input;
        if (ex.Type == Types.CurvePrediction)
            return Samples(ex, GradingEngine.ReadSamples(ex, input));
        if (ex.Type == Types.Ordering && GradingEngine.ReadOrder(ex, input) is { Count: > 0 } order)
            return string.Join(" → ", order.Select(index => OptionLabel(ex, index)));
        if (ex.Type is Types.SingleChoice or Types.MultiChoice or Types.TrueFalse or Types.DiagramLabeling or Types.Matching
            && GradingEngine.ParseAnswerKey(ex, input) is { } draft)
        {
            var text = Format(ex with { Answer = draft });
            if (!string.IsNullOrWhiteSpace(text)) return text;
        }
        return input;
    }

    private static string Samples(ExercisePayload ex, IEnumerable<string> samples) =>
        string.Join(" · ", GradingEngine.SamplePositions(ex).Zip(samples, (x, y) => $"({x:G}, {(string.IsNullOrWhiteSpace(y) ? "—" : y)})"));

    internal static string Format(ExercisePayload ex)
    {
        string Option(JsonElement index) => index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var i)
            ? OptionLabel(ex, i) : index.ToString();
        if (ex.Type == Types.ShortAnswer && ex.AcceptedAnswers is { Count: > 0 } answers)
            return string.Join(" / ", answers.Append(ex.Answer?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        if (ex.Answer is not { } key) return AppStrings.Get("common.unknown");
        if (ex.Type == Types.CurvePrediction && key.ValueKind == JsonValueKind.Array)
            return Samples(ex, key.EnumerateArray().Select(sample => sample.ToString()));
        if (key.ValueKind == JsonValueKind.Object && ExerciseDiagram.Create(ex) is { } diagram)
        {
            var pairs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in key.EnumerateObject()) pairs[pair.Name] = pair.Value.ToString();
            return string.Join(" · ", diagram.KeysByMarker.Select(k => $"{k.Key} → {pairs.GetValueOrDefault(k.Value, "—")}"));
        }
        return key.ValueKind switch
        {
            JsonValueKind.True => "✓", JsonValueKind.False => "✗",
            JsonValueKind.Array => string.Join(ex.Type == Types.Ordering ? " → " : " · ",
                key.EnumerateArray().Select(i => ex.Type is Types.Ordering or Types.MultiChoice ? Option(i) : i.ToString())),
            JsonValueKind.Object => string.Join(" · ", key.EnumerateObject().Select(p => $"{p.Name} → {p.Value}")),
            _ => ex.Type == Types.SingleChoice ? Option(key) : $"{key} {ex.Unit}".Trim()
        };
    }

    /// <summary>旧排序题没有选项文本，选择按钮和查看答案都使用同一组编号。</summary>
    internal static string OptionLabel(ExercisePayload ex, int index) =>
        ex.Options is { } options && index >= 0 && index < options.Count ? options[index] :
        ex.Type == Types.Ordering && index is >= 0 and < 26 ? ((char)('A' + index)).ToString() :
            index.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
