using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 二期 M2.4 增强模型、本地朗读与 <c>.lfpack</c> 课程包分享面板。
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
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };
        root.Children.Add(new Text(AppStrings.Get("share.title")) { Style = $"font-size: 20px; font-weight: 700; color: {p.Ink};" });

        // 1. 增强模型独立开关与隐私同意卡片
        var enhancersCard = new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 10px;",
            Children =
            {
                new Text(AppStrings.Get("share.enhancers_heading")) { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" },
                BuildCardRow(p, "vision", AppStrings.Get("share.vision_title"), Config.Vision),
                BuildCardRow(p, "image_gen", AppStrings.Get("share.image_gen_title"), Config.ImageGeneration),
                BuildCardRow(p, "online_asr", AppStrings.Get("share.online_asr_title"), Config.OnlineAsr),
                BuildCardRow(p, "tts", AppStrings.Get("share.tts_title"), Config.Tts)
            }
        };
        root.Children.Add(enhancersCard);

        // 2. 本地朗读与录音离线转写
        var mediaRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 10px;" };
        mediaRow.Children.Add(Btn(p, AppStrings.Get("share.preview_tts"), p.Indigo, () => OnPreviewTts?.Invoke()));
        mediaRow.Children.Add(Btn(p, AppStrings.Get("share.transcribe_audio"), p.Moss, () => OnTranscribeAudio?.Invoke()));
        root.Children.Add(new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;",
            Children =
            {
                new Text(AppStrings.Get("share.media_heading")) { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" },
                mediaRow
            }
        });

        // 3. .lfpack 课程包分享与导入
        var shareRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 10px; align-items: center;" };
        shareRow.Children.Add(Btn(p, IncludeProgressOnExport ? AppStrings.Get("share.include_progress_on") : AppStrings.Get("share.include_progress_off"), p.MutedInk, () => IncludeProgressOnExport = !IncludeProgressOnExport));
        shareRow.Children.Add(Btn(p, AppStrings.Get("share.export_lfpack"), p.Indigo, () => OnExportLfpack?.Invoke(IncludeProgressOnExport)));
        shareRow.Children.Add(Btn(p, AppStrings.Get("share.import_lfpack"), p.Ochre, () => OnImportLfpack?.Invoke()));
        root.Children.Add(new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;",
            Children =
            {
                new Text(AppStrings.Get("share.lfpack_heading")) { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" },
                shareRow
            }
        });

        if (!string.IsNullOrWhiteSpace(StatusMessage))
        {
            root.Children.Add(new Div
            {
                Style = $"padding: 10px 14px; border-radius: 8px; background-color: {p.Card}; border: 1px solid {p.Indigo};",
                Children = { new Text(StatusMessage) { Style = $"font-size: 12px; color: {p.Ink};" } }
            });
        }

        return root;
    }

    private Node BuildCardRow(ThemePalette p, string id, string title, EnhancerProviderCardPayload card) => new Div
    {
        Style = $"padding: 8px 10px; border-radius: 6px; background-color: {p.Paper}; border: 1px solid {p.Border}; display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 8px;",
        Children =
        {
            new Text($"{title}（{card.ProviderType}）") { Style = $"font-size: 12px; color: {p.Ink};" },
            new Div
            {
                Style = "display: flex; flex-direction: row; gap: 6px;",
                Children =
                {
                    Btn(p, card.Enabled ? AppStrings.Get("share.enabled") : AppStrings.Get("share.disabled"), card.Enabled ? p.Moss : p.MutedInk, () => OnToggleEnhancer?.Invoke(id)),
                    Btn(p, card.OnlineConsent ? AppStrings.Get("share.consent_yes") : AppStrings.Get("share.consent_no"), card.OnlineConsent ? p.Indigo : p.Cinnabar, () => OnToggleConsent?.Invoke(id))
                }
            }
        }
    };

    private static Node Btn(ThemePalette p, string text, string bg, Action onClick) => new Div
    {
        Style = $"padding: 6px 12px; border-radius: 6px; background-color: {bg}; cursor: pointer;",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {p.Card};" } }
    };
}
