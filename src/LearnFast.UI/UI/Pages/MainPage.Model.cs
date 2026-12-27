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
        var config = old with
        {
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
