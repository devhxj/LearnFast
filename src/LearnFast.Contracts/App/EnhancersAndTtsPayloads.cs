using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Contracts.App;

/// <summary>单张增强模型供应商卡片（视觉理解、图像生成、在线 ASR、在线 TTS 各自独立开关与显式同意）。</summary>
public sealed record EnhancerProviderCardPayload
{
    public bool Enabled { get; init; }
    public string ProviderType { get; init; } = "disabled";
    public string? Endpoint { get; init; }
    public string? ApiKey { get; init; }
    public string? Model { get; init; }
    public bool OnlineConsent { get; init; }
    public string? Voice { get; init; }
    public double Speed { get; init; } = 1.0;
    public string? LocalModelDir { get; init; }
}

/// <summary>加密配置文件 <c>enhancers/config.enc</c> 契约（缺省全部关闭）。</summary>
public sealed record EnhancersConfigPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentConfigSchemaVersion;
    public EnhancerProviderCardPayload Vision { get; init; } = new();
    public EnhancerProviderCardPayload ImageGeneration { get; init; } = new();
    public EnhancerProviderCardPayload OnlineAsr { get; init; } = new();
    public EnhancerProviderCardPayload Tts { get; init; } = new();

    /// <summary>按配置卡标识读取，视图不根据展示文字推断供应商类型。</summary>
    public EnhancerProviderCardPayload Card(string id) => id switch
    {
        "vision" => Vision, "image_gen" => ImageGeneration, "online_asr" => OnlineAsr, "tts" => Tts,
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    public EnhancersConfigPayload WithCard(string id, EnhancerProviderCardPayload value) => id switch
    {
        "vision" => this with { Vision = value }, "image_gen" => this with { ImageGeneration = value },
        "online_asr" => this with { OnlineAsr = value }, "tts" => this with { Tts = value },
        _ => throw new ArgumentOutOfRangeException(nameof(id))
    };

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary><c>.lfpack</c> 封闭分享清单中的单个文件条目。</summary>
public sealed record LfpackEntryPayload(string RelativePath, long SizeBytes, string Sha256);

/// <summary><c>.lfpack</c> 课程包封闭分享清单（不含密钥、模型配置、<c>.git</c> 与检索索引）。</summary>
public sealed record LfpackManifestPayload
{
    public int FormatVersion { get; init; } = 1;
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string CourseId { get; init; }
    public required string Title { get; init; }
    public bool IncludesProgress { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public IReadOnlyList<LfpackEntryPayload> Entries { get; init; } = [];
}
