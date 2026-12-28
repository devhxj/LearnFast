using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;

namespace LearnFast.Core.Cook;

/// <summary>
/// 课程生成单元确定性复用键（<c>ReuseKey</c>）与提示安全围栏工具。
/// </summary>
/// <remarks>
/// 复用键严格遵循 04 定义：<c>SHA-256(algorithm_version | prompt_version | role | model_version_digest | reasoning_effort | capability_flags | sorted_input_hashes)</c>。
/// 上游任意字段变化即自动失效受影响单元，未变化单元直接跳过零重复请求。
/// </remarks>
public static class ReuseKeyCalculator
{
    public const string CurrentAlgorithmVersion = "m1.4-a1";
    public const string CurrentPromptVersion = "0.1.0-p6";

    /// <summary>只使实际更换了协议的生成单元失效，保留旧版已编辑的大纲与未变的闪卡。</summary>
    public static string PromptVersionFor(string role) => role is "planner" or "cards" ? "0.1.0-p5" : CurrentPromptVersion;

    public static string Compute(
        string algorithmVersion,
        string promptVersion,
        string role,
        string modelVersionDigest,
        string? reasoningEffort,
        CapabilityProfile capabilities,
        IEnumerable<string> inputHashes)
    {
        ArgumentNullException.ThrowIfNull(capabilities);
        ArgumentNullException.ThrowIfNull(inputHashes);

        var capFlags = $"tools={(capabilities.SupportsTools ? 1 : 0)},so={(capabilities.SupportsStructuredOutput ? 1 : 0)},emb={(capabilities.EmbeddingAvailable ? 1 : 0)},rr={(capabilities.RerankAvailable ? 1 : 0)},vis={(capabilities.VisionAvailable ? 1 : 0)},img={(capabilities.ImageGenerationAvailable ? 1 : 0)},ctx={capabilities.ContextWindowTokens}";
        if (capabilities.SupportsTools && capabilities.LocalOcrAvailable) capFlags += ",ocr=1";
        var sortedInputs = string.Join(',', inputHashes.OrderBy(h => h, StringComparer.Ordinal));
        var canonical = string.Join('|',
            algorithmVersion,
            promptVersion,
            role,
            modelVersionDigest,
            reasoningEffort ?? "default",
            capFlags,
            sortedInputs);

        return $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))}";
    }

    public static string ComputeTextSha256(string text)
    {
        var normalized = (text ?? string.Empty).TrimStart('\uFEFF').Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        return $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)))}";
    }

    /// <summary>复用键的输入会被排序。显式编码人工调整的阅读顺序及时间区间，原顺序普通页兼容旧键。</summary>
    public static IReadOnlyList<string> CollectConfirmedSourceHashes(IReadOnlyList<SourceManifestPayload> sources)
    {
        var hashes = new List<string>();
        foreach (var source in sources)
        {
            var pages = SourceEvidence.ConfirmedPages(source).ToArray();
            var reordered = !pages.Select(e => e.Page.PageNumber).SequenceEqual(pages.Select(e => e.Page.PageNumber).Order());
            for (var index = 0; index < pages.Length; index++)
            {
                var evidence = pages[index];
                var position = reordered ? $":order{index}" : string.Empty;
                var location = evidence.Locator.Kind == "page" ? string.Empty :
                    ":" + ComputeTextSha256(JsonSerializer.Serialize(evidence.Locator, ContractsJsonContext.Default.SourceLocatorPayload));
                var subtitle = source.CompanionSubtitle is { } file ? $":{file.Sha256}" : string.Empty;
                var purpose = source.IsExamPaper ? ":exam" : string.Empty;
                hashes.Add($"{source.SourceId}:p{evidence.Page.PageNumber}{position}{location}{purpose}:{source.RawSha256}{subtitle}:{ComputeTextSha256(evidence.Text)}");
            }
        }
        hashes.Sort(StringComparer.Ordinal);
        return hashes;
    }

    /// <summary>将不可信外部资料正文包裹在随机编号围栏内，委托 <see cref="PromptFenceBuilder"/> 统一执行防注入转义。</summary>
    public static string WrapUntrustedSourceFence(string label, string content, string? nonce = null) =>
        PromptFenceBuilder.WrapUntrustedData(content, label, nonce);
}
