using AwAUI.UI;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.LocalModels;

namespace LearnFast.App.UI.Pages;

/// <summary>模型管理只展示程序清单及当前数据目录的状态。选中模型时可先核对用途、来源和许可，下载是独立操作。</summary>
public sealed partial class LocalModelSettingsView : Component
{
    public required ThemePalette Palette { get; init; }
    public required AdaptiveLayoutProfile Layout { get; init; }
    public required IReadOnlyList<LocalModelPackage> Packages { get; init; }
    public LocalModelPackage? Selected { get; init; }
    public LocalModelInstallState Status { get; init; }
    public ModelTransferProgress? Progress { get; init; }
    public bool Busy { get; init; }
    public string? FeedbackKey { get; init; }
    public bool Failed { get; init; }
    public required Action<LocalModelPackage?> OnSelect { get; init; }
    public required Action OnDownload { get; init; }
    public Action? OnImport { get; init; }
    public required Action OnVerify { get; init; }
    public required Action OnCancel { get; init; }

    private static double MiB(long count) => count / 1048576d;

    protected override Node Build()
    {
        var p = Palette;
        var choices = Row();
        foreach (var model in Packages)
            choices.Children.Add(UiPrimitives.Button(p, Layout, model.Name,
                Selected == model ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary,
                () => OnSelect(Selected == model ? null : model), enabled: !Busy, compact: true));
        var body = new List<Node> { choices };
        if (Selected is { } package)
        {
            var state = Status switch
            {
                LocalModelInstallState.Present => "weights.present",
                LocalModelInstallState.Partial => "weights.partial",
                LocalModelInstallState.Inaccessible => "weights.inaccessible",
                _ => "weights.missing"
            };
            body.Add(Label(AppStrings.Get("weights.use." + package.Id), p.Ink));
            body.Add(Label(AppStrings.Format("weights.size", package.Source, MiB(package.DownloadBytes)), p.MutedInk));
            body.Add(Label(package.License + " · " + package.LicenseSource, p.MutedInk));
            if (package == LocalModelPackage.Transcription) body.Add(Label(AppStrings.Get("weights.terms"), p.OchreText));

            if (!Busy) body.Add(Label(AppStrings.Get(state), p.Ink));
            if (Progress is { Verifying: false } bytes)
            {
                body.Add(UiPrimitives.ProgressBar(p, bytes.Received / (double)bytes.Total));
                body.Add(Label(AppStrings.Format("weights.progress", MiB(bytes.Received), MiB(bytes.Total)), p.Ink));
            }
            if (FeedbackKey is not null)
                body.Add(UiPrimitives.AlertBanner(p, AppStrings.Get(FeedbackKey),
                    Busy ? UiTone.Info : Failed ? UiTone.Danger : UiTone.Success));

            var actions = Row();
            if (Busy)
                Add("cook.cancel", OnCancel, UiButtonVariant.Secondary);
            else if (Status == LocalModelInstallState.Present)
                Add("weights.verify", OnVerify);
            else if (Status != LocalModelInstallState.Inaccessible)
            {
                Add(Status == LocalModelInstallState.Partial ? "weights.resume" : "weights.download", OnDownload);
                if (OnImport is { } import) Add("weights.import", import, UiButtonVariant.Secondary);
            }
            if (actions.Children.Count > 0) body.Add(actions);

            void Add(string key, Action action, UiButtonVariant variant = UiButtonVariant.Primary) =>
                actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(key), variant, action, compact: true));
        }

        return UiPrimitives.SectionCard(p, Layout, AppStrings.Get("weights.title"),
            AppStrings.Get("weights.hint"), children: body.ToArray());
    }

    private static Div Row() => new() { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px; width:100%;" };

    private static Text Label(string text, string color) => new(text)
    {
        Style = $"font-size:13px; color:{color}; line-height:1.5; overflow-wrap:anywhere; width:100%;"
    };
}
