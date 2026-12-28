using System.Globalization;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Infrastructure.Llm;

namespace LearnFast.App.State;

/// <summary>设置和引导共用的表单快照。服务地址、协议、模型或凭据变更时，工具检测结论不再有效。</summary>
public sealed class TextModelEditor
{
    private readonly LlmProviderConfigPayload _saved;
    public string Endpoint { get; private set; }
    public string Model { get; private set; }
    public string Protocol { get; private set; }
    public string Provider { get; set; }
    public string NewKey { get; private set; } = "";
    public string ContextTokens { get; set; }
    public string OutputTokens { get; set; }
    public bool SupportsTools { get; set; }
    public string InputRate { get; set; }
    public string CachedRate { get; set; }
    public string OutputRate { get; set; }
    public string RunTokens { get; set; }
    public string RunCost { get; set; }
    public string DailyCost { get; set; }
    public string? Preview => LlmEndpoint.Preview(Endpoint, Protocol, Model);

    public TextModelEditor(LlmProviderConfigPayload saved)
    {
        _saved = saved;
        Endpoint = saved.Endpoint.TrimEnd('/');
        Provider = saved.ProviderKey;
        Model = saved.Model;
        Protocol = saved.Protocol;
        SupportsTools = saved.SupportsTools;
        ContextTokens = saved.ContextWindowTokens.ToString();
        OutputTokens = saved.MaxOutputTokens.ToString();
        InputRate = saved.InputPricePerMillion?.ToString() ?? "";
        CachedRate = saved.CachedInputPricePerMillion?.ToString() ?? "";
        OutputRate = saved.OutputPricePerMillion?.ToString() ?? "";
        RunTokens = saved.MaxRunTokens?.ToString() ?? "";
        RunCost = saved.MaxRunCost?.ToString() ?? "";
        DailyCost = saved.MaxDailyCost?.ToString() ?? "";
    }

    public void ChangeEndpoint(string value)
    {
        if (Endpoint == value) return;
        Endpoint = value;
        Provider = SameEndpoint ? _saved.ProviderKey :
            LlmEndpoint.TryValidatePublicHttpsUri(value, out var uri) ? uri!.IdnHost : "";
        NewKey = "";
        SupportsTools = false;
    }

    public void ChangeModel(string value)
    {
        if (Model != value) SupportsTools = false;
        Model = value;
    }

    public void ChangeProtocol(string value)
    {
        if (Protocol != value) SupportsTools = false;
        Protocol = value;
    }

    public void ChangeKey(string value)
    {
        if (NewKey != value) SupportsTools = false;
        NewKey = value;
    }

    private bool SameEndpoint => string.Equals(_saved.Endpoint.TrimEnd('/'), Endpoint.Trim().TrimEnd('/'), StringComparison.Ordinal);

    public void ApplyLimits(ModelLimits limits)
    {
        if (limits.ContextTokens is { } context) ContextTokens = context.ToString();
        if (limits.OutputTokens is { } output) OutputTokens = output.ToString();
    }

    /// <summary>检测请求不依赖尚未填完的价格和预算。更换地址时绝不沿用已保存的密钥。</summary>
    public LlmProviderConfigPayload ReadConnection()
    {
        if (Preview is null || string.IsNullOrWhiteSpace(Provider) || Provider.Any(char.IsControl))
            throw new FormatException(AppStrings.Get("settings.invalid_provider"));
        var key = string.IsNullOrWhiteSpace(NewKey) && SameEndpoint ? _saved.ApiKey : NewKey.Trim();
        if (string.IsNullOrWhiteSpace(key) || key.Any(char.IsControl))
            throw new FormatException(AppStrings.Get(SameEndpoint ? "settings.key_required" : "settings.replace_key"));
        var sameModel = SameEndpoint && _saved.Model == Model.Trim() && _saved.Protocol == Protocol;
        return _saved with
        {
            ProviderKey = Provider.Trim(), Endpoint = Endpoint.Trim().TrimEnd('/'), Protocol = Protocol,
            Model = Model.Trim(), ApiKey = key, SupportsTools = SupportsTools,
            SupportsStructuredOutput = sameModel && _saved.SupportsStructuredOutput,
            SupportsReasoningEffort = sameModel && _saved.SupportsReasoningEffort,
            ReasoningEffort = sameModel ? _saved.ReasoningEffort : null
        };
    }

    public LlmProviderConfigPayload ReadConfiguration()
    {
        var config = ReadConnection();
        if (!int.TryParse(ContextTokens, out var context) || !int.TryParse(OutputTokens, out var outputLimit) ||
            context < 1 || outputLimit < 1)
            throw new FormatException(AppStrings.Get("settings.invalid_limits"));

        static decimal? Price(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (!decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.CurrentCulture, out var amount) || amount < 0)
                throw new FormatException(AppStrings.Get("price.invalid"));
            return amount;
        }
        var input = Price(InputRate);
        var output = Price(OutputRate);
        var cached = Price(CachedRate);
        var max = Price(RunTokens);
        var run = Price(RunCost);
        var day = Price(DailyCost);
        if (input.HasValue != output.HasValue || (input is null && (run.HasValue || day.HasValue || cached.HasValue))
            || max is <= 0 or > long.MaxValue || max % 1 is > 0 || day is <= 0 || run is <= 0)
            throw new FormatException(AppStrings.Get("price.invalid"));
        var samePricing = config.Model == _saved.Model && SameEndpoint && input == _saved.InputPricePerMillion &&
            output == _saved.OutputPricePerMillion && cached == _saved.CachedInputPricePerMillion;
        return config with
        {
            ContextWindowTokens = context, MaxOutputTokens = outputLimit,
            InputPricePerMillion = input, OutputPricePerMillion = output, CachedInputPricePerMillion = cached,
            MaxRunTokens = (long?)max, MaxRunCost = run, MaxDailyCost = day,
            PriceSource = samePricing ? _saved.PriceSource : input is null ? LearnFastDomainConstants.PriceSources.Unknown
                : LearnFastDomainConstants.PriceSources.User,
            PriceVerifiedDate = samePricing ? _saved.PriceVerifiedDate : null
        };
    }
}
