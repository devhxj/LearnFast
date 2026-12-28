using System.Text.Json;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExerciseReviewStatuses;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Core.Cook;

/// <summary>将独立审题结论绑定到完整题面、选项、答案、评分规则与出处。</summary>
/// <remarks>
/// 出题模型无权确认自己的题目。检查点里的指纹仅用于发现内容变化，不能代替对导入包的校验。
/// 历史课程可以直接学习，重新生成课程时缺少指纹的题须重新审题。
/// </remarks>
public static class ExerciseReview
{
    public static string Fingerprint(ExercisePayload exercise) => ReuseKeyCalculator.ComputeTextSha256(
        JsonSerializer.Serialize(exercise with { Review = new() }, ContractsJsonContext.Default.ExercisePayload));

    public static bool IsCurrent(ExercisePayload exercise) =>
        (RequiresAnswer(exercise) ? exercise.Review.Status is Status.Verified or Status.Corrected or Status.Disputed
            : exercise.Review.Status == Status.RubricValidated)
        && exercise.Review.Fingerprint is { } stored && stored == Fingerprint(exercise);

    public static ExercisePayload Record(ExercisePayload exercise, string status) =>
        exercise with { Review = new() { Status = status, Fingerprint = Fingerprint(exercise) } };

    /// <summary>开放题由本地校验评分细则，没有可供独立答题者核对的唯一答案。</summary>
    public static bool RequiresAnswer(ExercisePayload exercise) => exercise.Type != Types.OpenEnded;

    /// <summary>人工和裁判更正共用。只替换答案及配套解析，不得偷偷改变选项、配对目标或采样数量。</summary>
    public static ExercisePayload? Correct(ExercisePayload original, JsonElement key, string? solution, IGradingEngine grading)
    {
        if (!RequiresAnswer(original) || !GradingEngine.FitsAnswerShape(original, key)) return null;
        var changed = original with
        {
            Answer = key.Clone(),
            // 判分会同时接受 Answer 和 AcceptedAnswers，改键时必须作废旧同义词及基于旧答案的诊断。
            AcceptedAnswers = null, Diagnosis = null, Solution = solution?.Trim() ?? string.Empty
        };
        return CourseValidator.CanReplaceAnswer(changed)
            && grading.SelfCheckAnswerKey(changed).Outcome == Contracts.LearnFastDomainConstants.GradingOutcomes.Correct
            ? Record(changed, Status.Corrected) : null;
    }
}

/// <summary>用户针对屏幕上这份具体题目选择的处理方式。仅用于生成待审批差异。</summary>
public enum ReviewAction { Confirm, Correct, Delete, Recheck }

/// <summary>审核请求绑定原题内容的指纹。用户输入只在明确提交后转换成课程包答案键。</summary>
public sealed record ExerciseResolution(string TopicId, string ExerciseId, string Fingerprint, ReviewAction Action,
    string? Answer = null, string? Solution = null)
{
    public static ExerciseResolution For(ExercisePayload exercise, ReviewAction action, string? answer = null, string? solution = null) =>
        new(exercise.TopicId, exercise.Id, ExerciseReview.Fingerprint(exercise), action, answer, solution);

    public bool Matches(ExercisePayload exercise) =>
        exercise.TopicId == TopicId && exercise.Id == ExerciseId && !ExerciseEligibility.CanPractice(exercise)
        && ExerciseReview.Fingerprint(exercise) == Fingerprint;
}
