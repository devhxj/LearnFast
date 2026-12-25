using System.Text.Json.Serialization;
using LearnFast.Agent.Tools;
using LearnFast.Contracts.Cook;

namespace LearnFast.Agent.Serialization;

/// <summary>
/// 代理层源生成 JSON 上下文，用于工具入参 Schema 与草稿载荷。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CookWorkflowCheckpointPayload))]
[JsonSerializable(typeof(AgentRunOutcome))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(TutorExerciseProposalDto))]
[JsonSerializable(typeof(TutorMemoryProposalDto))]
[JsonSerializable(typeof(TutorGoalProposalDto))]
[JsonSerializable(typeof(TutorStructuredReplyDto))]
public sealed partial class AgentToolJsonContext : JsonSerializerContext
{
}
