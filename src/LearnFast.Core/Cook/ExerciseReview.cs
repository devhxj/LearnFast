using System.Text.Json;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;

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
        exercise.Review.Status is "verified" or "corrected" or "disputed"
        && exercise.Review.Fingerprint is { } stored && stored == Fingerprint(exercise);

    public static ExercisePayload Record(ExercisePayload exercise, string status) =>
        exercise with { Review = new() { Status = status, Fingerprint = Fingerprint(exercise) } };
}
