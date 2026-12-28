using AwAUI.UI;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 二期 M2.4 增强模型、本地朗读与 <c>.lfpack</c> 课程包分享面板：统一细线开关列表与对齐动作栏。
/// </summary>
public sealed partial class EnhancersAndShareView : Component
{
    public required EnhancersConfigPayload Config { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    private readonly State<bool> _includeProgress = new(false);
    private readonly State<bool> _includeSources = new(false);
    public string? StatusMessage { get; init; }
    public Action<string>? OnToggleEnhancer { get; init; }
    public Action<string>? OnToggleConsent { get; init; }
    public Action<string, string, string, string, string>? OnSaveProvider { get; init; }
    public Action<string>? OnGenerate { get; init; }
    // 组件重绘时沿用同一份草稿。切换配置卡就丢弃输入，绝不把已有密钥回填到输入框。
    private sealed class ProviderDraft(string id, EnhancerProviderCardPayload card)
    {
        public string Id { get; } = id;
        public string Endpoint { get; set; } = card.Endpoint ?? "";
        public string Model { get; set; } = card.Model ?? "";
        public string Voice { get; set; } = card.Voice ?? "";
        public string Key { get; set; } = "";
    }

    private ProviderDraft? _editor;
    private string _description = "";
    public Action? OnPreviewTts { get; init; }
    public Action? OnTranscribeAudio { get; init; }
    public Action<LfpackExportOptions>? OnExportLfpack { get; init; }
    public Action? OnImportLfpack { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };
        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("share.title")));

        // 1. 增强模型独立开关与隐私同意（单层细线对齐列表，无双重嵌套边框）
        root.Children.Add(UiPrimitives.SectionListCard(
            p,
            layout,
            title: AppStrings.Get("share.enhancers_heading"),
            subtitle: null,
            headerRight: null,
            rows:
            [
                BuildCardRow(p, layout, "vision", AppStrings.Get("share.vision_title"), Config.Vision),
                BuildCardRow(p, layout, "image_gen", AppStrings.Get("share.image_gen_title"), Config.ImageGeneration),
                BuildCardRow(p, layout, "online_asr", AppStrings.Get("share.online_asr_title"), Config.OnlineAsr),
                BuildCardRow(p, layout, "tts", AppStrings.Get("share.tts_title"), Config.Tts)
            ]));

        if (_editor is { } draft)
        {
            var id = draft.Id;
            var fields = new List<Node>
            {
                Field("HTTPS", draft.Endpoint, s =>
                {
                    if (s == draft.Endpoint) return;
                    draft.Endpoint = s;
                    if (draft.Key.Length == 0) return;
                    draft.Key = "";
                    Invalidate();
                }),
                Field(AppStrings.Get("settings.model_id"), draft.Model, s => draft.Model = s),
                Field("API Key", draft.Key, s => draft.Key = s, true)
            };
            if (id == "tts") fields.Add(Field(AppStrings.Get("share.voice"), draft.Voice, s => draft.Voice = s));
            fields.Add(UiPrimitives.Button(p, layout, AppStrings.Get("settings.save_model"), UiButtonVariant.Primary,
                () => { OnSaveProvider?.Invoke(id, draft.Endpoint, draft.Model, draft.Key, draft.Voice); draft.Key = ""; _editor = null; Invalidate(); }));
            root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get($"share.{id}_title"),
                subtitle: id == "tts" ? AppStrings.Get("share.tts_local") : null, children: fields.ToArray()));
        }

        if (OnGenerate is not null)
            root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("share.image_gen_title"), children:
                [Field(AppStrings.Get("share.image_prompt"), _description, value => _description = value),
                 UiPrimitives.Button(p, layout, AppStrings.Get("share.image_save"), UiButtonVariant.Primary, () => OnGenerate(_description))]));

        Input Field(string caption, string value, Action<string> set, bool hidden = false) => new()
        {
            Placeholder = caption, Value = value, InputType = hidden ? "password" : "text",
            Style = $"padding:8px; width:100%; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border};",
            OnInput = e => set(e.Value ?? "")
        };

        // 2. 本地朗读与录音离线转写
        var mediaRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
        mediaRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("share.preview_tts"), UiButtonVariant.Primary, () => OnPreviewTts?.Invoke()));
        mediaRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("share.transcribe_audio"), UiButtonVariant.Secondary, () => OnTranscribeAudio?.Invoke()));
        root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("share.media_heading"), children: [mediaRow]));

        // 3. .lfpack 课程包分享与导入
        var shareRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
        shareRow.Children.Add(UiPrimitives.Button(p, layout, _includeProgress.Value ? AppStrings.Get("share.include_progress_on") : AppStrings.Get("share.include_progress_off"), _includeProgress.Value ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary, () => _includeProgress.Value = !_includeProgress.Value));
        shareRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(_includeSources.Value ? "share.sources_on" : "share.sources_off"),
            _includeSources.Value ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary, () => _includeSources.Value = !_includeSources.Value));
        shareRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("share.export_lfpack"), UiButtonVariant.Primary,
            () => OnExportLfpack?.Invoke(new(_includeSources.Value, _includeProgress.Value))));
        shareRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("share.import_lfpack"), UiButtonVariant.Secondary, () => OnImportLfpack?.Invoke()));
        root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("share.lfpack_heading"),
            subtitle: AppStrings.Get("share.scope"), children: [shareRow]));

        if (!string.IsNullOrWhiteSpace(StatusMessage))
        {
            root.Children.Add(UiPrimitives.AlertBanner(p, StatusMessage, UiTone.Info));
        }

        return root;
    }

    private Node BuildCardRow(ThemePalette p, AdaptiveLayoutProfile layout, string id, string title, EnhancerProviderCardPayload card) =>
        UiPrimitives.AlignedRow(
            p,
            layout,
            title,
            card.ProviderType,
            new Div
            {
                Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 8px;",
                Children =
                {
                    UiPrimitives.Button(p, layout, AppStrings.Get("nav.settings"), UiButtonVariant.Secondary,
                        () => { _editor = _editor?.Id == id ? null : new ProviderDraft(id, card); Invalidate(); }, compact: true),
                    UiPrimitives.Button(p, layout, card.Enabled ? AppStrings.Get("share.enabled") : AppStrings.Get("share.disabled"), card.Enabled ? UiButtonVariant.TintSuccess : UiButtonVariant.Secondary, () => OnToggleEnhancer?.Invoke(id), compact: true),
                    UiPrimitives.Button(p, layout, card.OnlineConsent ? AppStrings.Get("share.consent_yes") : AppStrings.Get("share.consent_no"), card.OnlineConsent ? UiButtonVariant.TintInfo : UiButtonVariant.TintDanger, () => OnToggleConsent?.Invoke(id), compact: true)
                }
            });
}
