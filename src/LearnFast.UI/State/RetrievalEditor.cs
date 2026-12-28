using LearnFast.App.UI.Localization;
using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;

namespace LearnFast.App.State;

/// <summary>检索配置草稿。在线模型只有显式同意后才可测试或启用。更换服务地址时禁止沿用已保存的密钥。</summary>
public sealed class RetrievalEditor : ConsentedProviderEditor
{
    public string Candidates { get; set; } = "";
    public string TopK { get; set; } = "";
    public string Timeout { get; set; } = "";

    public RetrievalEditor(EmbeddingConfigPayload config)
        : base(config.ProviderType, config.LocalModelDir, config.Endpoint, config.ApiKey,
            config.Endpoint is null ? null : config.Model, config.OnlineConsent) { }

    public RetrievalEditor(RerankConfigPayload config)
        : base(config.Mode, config.LocalModelDir, config.Endpoint, config.ApiKey, config.Model, config.OnlineConsent)
    {
        var limits = RetrievalWindow.From(config);
        Candidates = limits.Candidates.ToString();
        TopK = limits.TopK.ToString();
        Timeout = limits.TimeoutSeconds.ToString();
    }

    public EmbeddingConfigPayload Embedding(EmbeddingConfigPayload previous)
    {
        var next = previous with { ProviderType = Mode, OnlineConsent = false };
        if (Mode == "disabled") return next;
        if (Mode == "local")
        {
            var local = new EmbeddingConfigPayload();
            return next with
            {
                Model = local.Model, LocalModelDir = ModelDirectory(), QueryPrefix = local.QueryPrefix, Dimensions = local.Dimensions,
                ProviderKey = null, ApiKey = null, Endpoint = null
            };
        }
        var provider = ReadOnline();
        return next with
        {
            Endpoint = provider.Url, Model = provider.Model, ApiKey = provider.Key, ProviderKey = new Uri(provider.Url).IdnHost,
            QueryPrefix = "", OnlineConsent = true
        };
    }

    public RerankConfigPayload Rerank(RerankConfigPayload previous)
    {
        var next = previous with { Mode = Mode, OnlineConsent = false };
        if (Mode == "disabled") return next;
        if (!int.TryParse(Candidates, out var candidates) || !int.TryParse(TopK, out var topK) || !int.TryParse(Timeout, out var timeout))
            throw new FormatException(AppStrings.Get("settings.rerank_limits"));
        next = next with { CandidateCount = candidates, TopK = topK, TimeoutSeconds = timeout };
        if (RetrievalWindow.From(next) != new RetrievalWindow(candidates, topK, timeout))
            throw new FormatException(AppStrings.Get("settings.rerank_limits"));
        if (Mode == "local") return next with { LocalModelDir = ModelDirectory() };
        var provider = ReadOnline();
        return next with { Endpoint = provider.Url, Model = provider.Model, ApiKey = provider.Key, OnlineConsent = true };
    }
}
