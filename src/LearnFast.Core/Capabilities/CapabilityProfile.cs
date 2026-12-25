namespace LearnFast.Core.Capabilities;

/// <summary>
/// 汇总当前可用的本地能力、文本模型子能力与增强模型开关，作为全局能力与降级决策的单一事实来源。
/// </summary>
/// <remarks>
/// 做熟运行启动时读取一份不可变快照；运行期间若能力快照变化，编排器应暂停并提示用户确认。
/// </remarks>
public sealed record CapabilityProfile
{
    public bool SupportsTools { get; init; }
    public bool SupportsStructuredOutput { get; init; }
    public bool SupportsReasoningEffort { get; init; }
    public int ContextWindowTokens { get; init; } = 32_768;
    public bool EmbeddingAvailable { get; init; }
    public bool RerankAvailable { get; init; }
    public bool VisionAvailable { get; init; }
    public bool ImageGenerationAvailable { get; init; }
    public bool LocalAsrAvailable { get; init; }
    public bool OnlineAsrAvailable { get; init; }
    public bool LocalTtsAvailable { get; init; }
    public bool OnlineTtsAvailable { get; init; }

    /// <summary>基线降级配置：仅保留纯文本能力与本地功能。</summary>
    public static CapabilityProfile BaselineTextOnly { get; } = new()
    {
        SupportsTools = false,
        SupportsStructuredOutput = false,
        ContextWindowTokens = 16_384
    };
}
