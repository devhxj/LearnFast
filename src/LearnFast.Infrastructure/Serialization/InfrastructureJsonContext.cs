using System.Text.Json.Serialization;
using LearnFast.Infrastructure.History;
using LearnFast.Infrastructure.Retrieval;

namespace LearnFast.Infrastructure.Serialization;

/// <summary>
/// 基础设施层源生成 JSON 上下文（内部缓存、子进程帧、单价目录、纯托管快照历史与在线检索 DTO）。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(OpenAiEmbeddingRequest))]
[JsonSerializable(typeof(OpenAiEmbeddingItem))]
[JsonSerializable(typeof(OpenAiEmbeddingResponse))]
[JsonSerializable(typeof(CohereRerankRequest))]
[JsonSerializable(typeof(CohereRerankResultItem))]
[JsonSerializable(typeof(CohereRerankResponse))]
[JsonSerializable(typeof(FileSnapshotCommitRecord))]
[JsonSerializable(typeof(FileSnapshotHistoryManifest))]
public sealed partial class InfrastructureJsonContext : JsonSerializerContext
{
}
