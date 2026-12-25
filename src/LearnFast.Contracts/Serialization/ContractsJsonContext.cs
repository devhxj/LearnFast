using System.Text.Json.Serialization;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Events;

namespace LearnFast.Contracts.Serialization;

/// <summary>
/// 契约层源生成 JSON 上下文，统一使用 <c>snake_case</c> 字段命名，避免 NativeAOT 反射序列化。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CourseManifestPayload))]
[JsonSerializable(typeof(TopicSummaryPayload))]
[JsonSerializable(typeof(CookStageEventPayload))]
[JsonSerializable(typeof(CookProgressEventPayload))]
[JsonSerializable(typeof(CookAgentEventPayload))]
[JsonSerializable(typeof(AgentRunOutcome))]
[JsonSerializable(typeof(CookWorkflowCheckpointPayload))]
public sealed partial class ContractsJsonContext : JsonSerializerContext
{
}
