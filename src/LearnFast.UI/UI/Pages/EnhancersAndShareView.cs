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
public sealed class EnhancersAndShareView : Component
{
    public required EnhancersConfigPayload Config { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public bool IncludeProgressOnExport { get; set; }
    public string? StatusMessage { get; init; }
    public Action<string>? OnToggleEnhancer { get; init; }
    public Action<string>? OnToggleConsent { get; init; }
    public Action? OnPreviewTts { get; init; }
    public Action? OnTranscribeAudio { get; init; }
    public Action<bool>? OnExportLfpack { get; init; }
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

        // 2. 本地朗读与录音离线转写
        var mediaRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
        mediaRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("share.preview_tts"), UiButtonVariant.Primary, () => OnPreviewTts?.Invoke()));
        mediaRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("share.transcribe_audio"), UiButtonVariant.Secondary, () => OnTranscribeAudio?.Invoke()));
        root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("share.media_heading"), children: [mediaRow]));

        // 3. .lfpack 课程包分享与导入
        var shareRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
        shareRow.Children.Add(UiPrimitives.Button(p, layout, IncludeProgressOnExport ? AppStrings.Get("share.include_progress_on") : AppStrings.Get("share.include_progress_off"), IncludeProgressOnExport ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary, () => IncludeProgressOnExport = !IncludeProgressOnExport));
        shareRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("share.export_lfpack"), UiButtonVariant.Primary, () => OnExportLfpack?.Invoke(IncludeProgressOnExport)));
        shareRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("share.import_lfpack"), UiButtonVariant.Secondary, () => OnImportLfpack?.Invoke()));
        root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("share.lfpack_heading"), children: [shareRow]));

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
                    UiPrimitives.Button(p, layout, card.Enabled ? AppStrings.Get("share.enabled") : AppStrings.Get("share.disabled"), card.Enabled ? UiButtonVariant.TintSuccess : UiButtonVariant.Secondary, () => OnToggleEnhancer?.Invoke(id), compact: true),
                    UiPrimitives.Button(p, layout, card.OnlineConsent ? AppStrings.Get("share.consent_yes") : AppStrings.Get("share.consent_no"), card.OnlineConsent ? UiButtonVariant.TintInfo : UiButtonVariant.TintDanger, () => OnToggleConsent?.Invoke(id), compact: true)
                }
            });
}
