using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.UI.Components;

/// <summary>
/// 输入框旁复用的口述麦克风状态条与操作组件（统一等高对齐，支持按住 <c>F9</c> 与撤销术语纠偏）。
/// </summary>
public sealed partial class DictationMicButton : Component
{
    public required DictationController Controller { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action? OnProbeRequested { get; init; }
    public Action? OnUndoRequested { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var accent = Controller.State switch
        {
            DictationState.Listening => p.Cinnabar,
            DictationState.Unavailable or DictationState.Error => p.Ochre,
            _ => p.Indigo
        };

        var actions = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 8px; flex-shrink: 0;" };
        actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("onboarding.probe_mic"), UiButtonVariant.Secondary, () => OnProbeRequested?.Invoke(), compact: true));
        if (Controller.CanUndoCorrection)
        {
            actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("mic.undo"), UiButtonVariant.TintDanger, () => OnUndoRequested?.Invoke(), compact: true));
        }

        return new Div
        {
            Style = $"min-height: 44px; padding: 8px 14px; border-radius: {UiDesignTokens.RadiusMd}px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 12px; width: 100%; box-sizing: border-box;",
            Children =
            {
                new Div
                {
                    Style = "display: flex; flex-direction: row; align-items: center; gap: 8px; flex: 1; min-width: 160px;",
                    Children =
                    {
                        new Div { Style = $"width: 8px; height: 8px; border-radius: 999px; background-color: {accent}; flex-shrink: 0;" },
                        new Text(Controller.StatusMessage) { Style = $"font-size: 13px; color: {p.MutedInk};" }
                    }
                },
                actions
            }
        };
    }
}
