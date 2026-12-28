using System.Text.Json;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Course;
using LearnFast.Core.Exercises;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.App.State;

/// <summary>仅在学习者明确查看答案、交卷或人工核对时，将课程包答案键转换成可读选项、单位与配对。</summary>
internal static class ExerciseAnswerText
{
    internal static string Format(ExercisePayload ex)
    {
        string Option(JsonElement index) => index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var i)
            ? OptionLabel(ex, i) : index.ToString();
        if (ex.Type == Types.ShortAnswer && ex.AcceptedAnswers is { Count: > 0 } answers)
            return string.Join(" / ", answers.Append(ex.Answer?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        if (ex.Answer is not { } key) return AppStrings.Get("common.unknown");
        if (key.ValueKind == JsonValueKind.Object && ExerciseDiagram.Create(ex) is { } diagram)
        {
            var pairs = key.EnumerateObject().ToDictionary(k => k.Name, k => k.Value, StringComparer.OrdinalIgnoreCase);
            return string.Join(" · ", diagram.KeysByMarker.Select(k => $"{k.Key} → {pairs.GetValueOrDefault(k.Value)}"));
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
