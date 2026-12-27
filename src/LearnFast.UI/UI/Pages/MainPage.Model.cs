using AwAUI.UI;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Llm;

namespace LearnFast.App.UI.Pages;

/// <summary>引导与设置共用同一模型表单。保存和主动联网探测是两个独立动作。</summary>
public sealed partial class MainPage
{
    private string _endpoint = "";
    private string _model = "";
    private string _newKey = "";

    private string _inputRate = "", _cachedRate = "", _outputRate = "", _runTokens = "", _runCost = "", _dailyCost = "";

    private void LoadPrices(LearnFast.Contracts.Cook.LlmProviderConfigPayload config)
    {
        _inputRate = config.InputPricePerMillion?.ToString() ?? "";
        _cachedRate = config.CachedInputPricePerMillion?.ToString() ?? "";
        _outputRate = config.OutputPricePerMillion?.ToString() ?? "";
        _runTokens = config.MaxRunTokens?.ToString() ?? "";
        _runCost = config.MaxRunCost?.ToString() ?? "";
        _dailyCost = config.MaxDailyCost?.ToString() ?? "";
    }

    private Node BuildModelEditor(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        string[] protocols = ["chat_completions", "responses", "anthropic_messages", "google_interactions", "google_generate_content"];
        var segments = protocols.Select(proto => new UiSegmentItem(proto, _selectedProtocol.Value == proto,
            () => _selectedProtocol.Value = proto)).ToList();
        Input Field(string caption, string value, Action<string> update, bool secret = false) => new()
        {
            Placeholder = caption, Value = value, InputType = secret ? "password" : "text",
            Style = $"height:38px; width:100%; padding:8px; border:1px solid {p.Border}; border-radius:8px; background-color:{p.Paper}; color:{p.Ink};",
            OnInput = ev => update(ev.Value ?? string.Empty)
        };
        Node NumberField(string label, string value, Action<string> update) => new Div
        {
            Style = "display:flex; flex-direction:column; gap:4px; flex:1; min-width:120px;",
            Children = { new Text(AppStrings.Get(label)) { Style = $"font-size:12px; color:{p.MutedInk};" }, Field("—", value, update) }
        };
        return UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("settings.section.llm"),
            subtitle: $"{AppStrings.Get("settings.preview_url")} · {_runtime?.PreviewLlmRequestUri()}",
            headerRight: UiPrimitives.Button(p, layout, AppStrings.Get("settings.probe_tools"), UiButtonVariant.Secondary,
                () => RunUiAction(() => SaveModelAsync(true)), compact: true),
            children:
            [
                UiPrimitives.SegmentedControl(p, layout, segments),
                Field("HTTPS", _endpoint, value => _endpoint = value),
                Field(AppStrings.Get("settings.model_id"), _model, value => _model = value),
                Field("API Key", _newKey, value => _newKey = value, true),
                UiPrimitives.EqualGrid(layout.IsCompactPhone ? 1 : 3, 8,
                    [NumberField("price.in", _inputRate, s => _inputRate = s),
                     NumberField("price.out", _outputRate, s => _outputRate = s),
                     NumberField("price.cached", _cachedRate, s => _cachedRate = s),
                     NumberField("price.tokens", _runTokens, s => _runTokens = s),
                     NumberField("price.run", _runCost, s => _runCost = s),
                     NumberField("price.daily", _dailyCost, s => _dailyCost = s)]),
                UiPrimitives.Button(p, layout, AppStrings.Get("settings.save_model"), UiButtonVariant.Primary,
                    () => RunUiAction(() => SaveModelAsync(false)))
            ]);
    }

    private async Task SaveModelAsync(bool probe)
    {
        if (_runtime is null) return;
        var old = _runtime.LlmConfig;
        var endpoint = LlmEndpoint.ValidatePublicHttpsUri(_endpoint);
        var sameEndpoint = string.Equals(old.Endpoint.TrimEnd('/'), _endpoint.Trim().TrimEnd('/'), StringComparison.Ordinal);
        if (!sameEndpoint && string.IsNullOrWhiteSpace(_newKey) && !string.IsNullOrEmpty(old.ApiKey))
        {
            SetStatusAndRefresh(AppStrings.Get("settings.replace_key"));
            return;
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(_model);
        decimal? Price(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            if (!decimal.TryParse(text, System.Globalization.NumberStyles.AllowDecimalPoint,
                System.Globalization.CultureInfo.CurrentCulture, out var amount) || amount < 0)
                throw new FormatException(AppStrings.Get("price.invalid"));
            return amount;
        }
        var input = Price(_inputRate);
        var output = Price(_outputRate);
        var cached = Price(_cachedRate);
        var max = Price(_runTokens);
        var run = Price(_runCost);
        var day = Price(_dailyCost);
        if (input.HasValue != output.HasValue || (input is null && (run.HasValue || day.HasValue || cached.HasValue))
            || max is <= 0 or > long.MaxValue || max % 1 is > 0 || day is <= 0 || run is <= 0)
            throw new FormatException(AppStrings.Get("price.invalid"));
        var config = old with
        {
            InputPricePerMillion = input, OutputPricePerMillion = output, CachedInputPricePerMillion = cached,
            MaxRunTokens = (long?)max, MaxRunCost = run, MaxDailyCost = day,
            PriceSource = input is null ? LearnFast.Contracts.LearnFastDomainConstants.PriceSources.Unknown
                : LearnFast.Contracts.LearnFastDomainConstants.PriceSources.User,
            PriceVerifiedDate = null,
            ProviderKey = sameEndpoint ? old.ProviderKey : endpoint.IdnHost,
            Endpoint = _endpoint.Trim(), Protocol = _selectedProtocol.Value, Model = _model.Trim(),
            ApiKey = string.IsNullOrWhiteSpace(_newKey) ? old.ApiKey : _newKey.Trim(),
            SupportsTools = sameEndpoint && old.Protocol == _selectedProtocol.Value && old.Model == _model.Trim() && old.SupportsTools
        };
        var tools = await _runtime.ConfigureModelAsync(config, probe);
        DispatchUi(() =>
        {
            _newKey = "";
            _statusBanner.Value = AppStrings.Get("settings.model_saved") + (probe ? $" · {AppStrings.Get("settings.probe_tools")} {(tools ? "✓" : "×")}" : "");
            _workflowVersion.Value++;
        });
    }
}
