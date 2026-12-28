using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Course;
using LearnFast.Core.Exercises;

namespace LearnFast.App.State;

/// <summary>仅在学习者明确查看答案、交卷或人工核对时，将课程包答案键转换成可读选项、单位与配对。</summary>
internal static class ExerciseAnswerText
{
    public static string FormatResponse(ExercisePayload? ex, string? input) =>
        ExerciseAnswer.FormatResponse(ex, input, AppStrings.Get("exam.unanswered"));

    public static string Format(ExercisePayload ex) => ExerciseAnswer.Format(ex, AppStrings.Get("common.unknown"));
}
