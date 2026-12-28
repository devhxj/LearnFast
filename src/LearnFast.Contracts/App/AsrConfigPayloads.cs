using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Contracts.App;

/// <summary>口述语音识别配置载荷（随 <c>asr/config.enc</c> 加密保存，不含明文密钥到日志/导出）。</summary>
public sealed record AsrConfigPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentConfigSchemaVersion;
    /// <summary>分派类型：<c>local</c> / <c>online</c> / <c>disabled</c>。</summary>
    public string ProviderType { get; init; } = "local";
    /// <summary>识别语言：<c>auto</c> / <c>zh</c> / <c>en</c>。</summary>
    public string Language { get; init; } = "auto";
    public const string DefaultHotkey = "F9";
    public string Hotkey { get; init; } = DefaultHotkey;
    /// <summary>SenseVoice 模型目录。与实时口述的 Zipformer 目录独立。</summary>
    public string? OfflineModelDir { get; init; }
    /// <summary>自动检测语言时，优先用已安装的整段模型确认文字。关闭后只用流式结果，指定语言不受此项影响。</summary>
    public bool ConfirmAutoDictation { get; init; } = true;
    public string? LocalModelDir { get; init; }
    public string? Endpoint { get; init; }
    public string? Model { get; init; }
    public string? ApiKey { get; init; }
    public bool OnlineConsent { get; init; }
    public bool EnableGlossaryCorrection { get; init; } = true;
    /// <summary>整理段落的句末标点、常用数量与时间。逐字输入框无论此设置如何都不做格式转换。</summary>
    public bool FormatProse { get; init; } = true;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>首次启动五步向导状态（<c>onboarding.json</c>）。</summary>
public sealed record OnboardingStatePayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentConfigSchemaVersion;
    public bool Completed { get; init; }
    public int CurrentStep { get; init; } = 1;
    public bool SampleCourseCopied { get; init; }
    public bool MicChecked { get; init; }
    public bool MicAvailable { get; init; }
    public string? LastCompletedUtc { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}
