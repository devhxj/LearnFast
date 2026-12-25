using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Contracts.App;

/// <summary>向量嵌入配置载荷（随 <c>embedding/config.enc</c> 加密保存，不含明文密钥到日志/导出）。</summary>
public sealed record EmbeddingConfigPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentConfigSchemaVersion;
    /// <summary>服务分派类型：<c>disabled</c> / <c>local</c> / <c>online</c>。</summary>
    public string ProviderType { get; init; } = "disabled";
    public string? ProviderKey { get; init; }
    public string? Endpoint { get; init; }
    public string? ApiKey { get; init; }
    public string Model { get; init; } = "bge-small-zh-v1.5-int8";
    public int Dimensions { get; init; } = 512;
    public string? LocalModelDir { get; init; }
    public int MaxSequenceLength { get; init; } = 512;
    public bool Normalize { get; init; } = true;
    public string QueryPrefix { get; init; } = "为这个句子生成表示以用于检索相关文章：";
    public bool OnlineConsent { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>检索重排配置载荷（随 <c>rerank.enc</c> 加密保存）。</summary>
public sealed record RerankConfigPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentConfigSchemaVersion;
    /// <summary>模式：<c>disabled</c> / <c>local</c> / <c>online</c>。</summary>
    public string Mode { get; init; } = "disabled";
    /// <summary>进入重排的候选数量，有效范围 2–40。</summary>
    public int CandidateCount { get; init; } = 30;
    /// <summary>最终返回条数，有效范围 1–20 且不超过 <see cref="CandidateCount"/>。</summary>
    public int TopK { get; init; } = 8;
    public int TimeoutSeconds { get; init; } = 15;
    public string? LocalModelDir { get; init; }
    public string? ExpectedModelSha256 { get; init; }
    public string? Endpoint { get; init; }
    public string? Model { get; init; }
    public string? ApiKey { get; init; }
    public bool OnlineConsent { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}
