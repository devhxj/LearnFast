using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 二期 M2.4 增强模型、本地朗读与 <c>.lfpack</c> 课程包分享面板。
/// </summary>
public sealed class EnhancersAndShareView : Component
{
    public required EnhancersConfigPayload Config { get; init; }
    public required ThemePalette Palette { get; init; }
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
                new Text("增强模型（逐项开启，缺省全部关闭，需显式隐私同意）") { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" },
                BuildCardRow(p, "vision", "视觉理解（公式/手写/图示转写）", Config.Vision),
                BuildCardRow(p, "image_gen", "图像生成（水彩位图与封面）", Config.ImageGeneration),
                BuildCardRow(p, "online_asr", "在线语音识别（长音频转写）", Config.OnlineAsr),
                BuildCardRow(p, "tts", "朗读与语音合成（本地 / 在线）", Config.Tts)
            }
        };
        root.Children.Add(enhancersCard);

        // 2. 本地朗读与录音离线转写
        var mediaRow = new Div { Style = "display: flex; flex-direction: row; gap: 10px;" };
        mediaRow.Children.Add(Btn(p, "试听朗读", p.Indigo, () => OnPreviewTts?.Invoke()));
        mediaRow.Children.Add(Btn(p, "录音离线转写为资料页", p.Moss, () => OnTranscribeAudio?.Invoke()));
        root.Children.Add(new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;",
            Children =
            {
                new Text("本地朗读与音视频转写（tts-cache/ 不进导出包）") { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" },
                mediaRow
            }
        });

        // 3. .lfpack 课程包分享与导入
        var shareRow = new Div { Style = "display: flex; flex-direction: row; gap: 10px; align-items: center;" };
        shareRow.Children.Add(Btn(p, IncludeProgressOnExport ? "含学习进度：开" : "含学习进度：关", p.MutedInk, () => IncludeProgressOnExport = !IncludeProgressOnExport));
        shareRow.Children.Add(Btn(p, "导出 .lfpack（不含密钥与 .git）", p.Indigo, () => OnExportLfpack?.Invoke(IncludeProgressOnExport)));
        shareRow.Children.Add(Btn(p, "导入外部 .lfpack（自动标 external）", p.Ochre, () => OnImportLfpack?.Invoke()));
        root.Children.Add(new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;",
            Children =
            {
                new Text("课程包分享（.lfpack 封闭清单与安全校验）") { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" },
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
        Style = $"padding: 8px 10px; border-radius: 6px; background-color: {p.Paper}; border: 1px solid {p.Border}; display: flex; flex-direction: row; justify-content: space-between; align-items: center; gap: 8px;",
        Children =
        {
            new Text($"{title}（{card.ProviderType}）") { Style = $"font-size: 12px; color: {p.Ink};" },
            new Div
            {
                Style = "display: flex; flex-direction: row; gap: 6px;",
                Children =
                {
                    Btn(p, card.Enabled ? "已开启" : "已关闭", card.Enabled ? p.Moss : p.MutedInk, () => OnToggleEnhancer?.Invoke(id)),
                    Btn(p, card.OnlineConsent ? "已同意在线" : "未同意在线", card.OnlineConsent ? p.Indigo : p.Cinnabar, () => OnToggleConsent?.Invoke(id))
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
