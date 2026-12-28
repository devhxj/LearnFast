using AwAUI.UI;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Layout;
using Modes = LearnFast.Contracts.LearnFastDomainConstants.OcrModes;

namespace LearnFast.App.UI.Pages;

/// <summary>页面几何处理、文字模型与设备策略独立。自动模式只表示允许加速，不能断言实际使用了 GPU。</summary>
public sealed partial class OcrSettingsView : Component
{
    public required ThemePalette Palette { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public required AppSettingsPayload Settings { get; set; }
    public Action<string>? OnMode { get; init; }
    public Action<OcrEngineProfile>? OnEngine { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var engine = OcrEngineProfile.Resolve(Settings.OcrEngine);
        Node Row(string caption, string hint, IEnumerable<UiSegmentItem> choices) =>
            UiPrimitives.AlignedRow(p, layout, AppStrings.Get(caption), AppStrings.Get(hint),
                UiPrimitives.SegmentedControl(p, layout, choices.ToList()));

        return UiPrimitives.SectionListCard(p, layout, AppStrings.Get("settings.section.ocr"), null, null,
        [
            Row("ocr.preprocessing", "ingest.modes_hint", new[] { Modes.Fast, Modes.Document, Modes.Photo }
                .Select(mode => new UiSegmentItem(AppStrings.Get("ingest.mode_" + mode), mode == Settings.OcrMode,
                    () => OnMode?.Invoke(mode)))),
            Row("ocr.model", "ocr.model_hint", OcrEngineProfile.Models.Select(size =>
                new UiSegmentItem(AppStrings.Get("ocr." + size), size == engine.Model,
                    () => OnEngine?.Invoke(engine with { Model = size })))),
            Row("ocr.device", "ocr.device_hint", new[] { true, false }.Select(gpu =>
                new UiSegmentItem(AppStrings.Get(gpu ? "ocr.auto" : "ocr.cpu"), gpu == engine.AllowGpu,
                    () => OnEngine?.Invoke(engine with { AllowGpu = gpu }))))
        ]);
    }
}
