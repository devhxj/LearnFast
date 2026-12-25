using System.Text.Json.Serialization;

namespace LearnFast.Infrastructure.Serialization;

/// <summary>
/// 基础设施层源生成 JSON 上下文（内部缓存、子进程帧、单价目录等）。
/// </summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true,
    ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(Dictionary<string, string>))]
public sealed partial class InfrastructureJsonContext : JsonSerializerContext
{
}
