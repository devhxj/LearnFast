using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.UI.Components;

/// <summary>
/// 输入框旁复用的口述麦克风按钮与状态角标（支持按住 <c>F9</c>、灰色中间结果与撤销术语纠偏）。
/// </summary>
public sealed class DictationMicButton : Component
{
    public required DictationController Controller { get; init; }
    public required ThemePalette Palette { get; init; }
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

        return new Div
        {
            Style = $"display: flex; flex-direction: row; align-items: center; gap: 8px; padding: 6px 12px; border-radius: 999px; background-color: {p.Card}; border: 1px solid {p.Border};",
            Children =
            {
                new Div
                {
                    Style = $"width: 8px; height: 8px; border-radius: 999px; background-color: {accent};"
                },
                new Text(Controller.StatusMessage)
                {
                    Style = $"font-size: 12px; color: {p.MutedInk};"
                },
                new Div
                {
                    Style = $"padding: 2px 8px; border-radius: 6px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer;",
                    OnClick = _ => OnProbeRequested?.Invoke(),
                    Children = { new Text(AppStrings.Get("onboarding.probe_mic")) { Style = $"font-size: 12px; color: {p.Indigo};" } }
                },
                Controller.CanUndoCorrection
                    ? new Div
                    {
                        Style = $"padding: 2px 8px; border-radius: 6px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer;",
                        OnClick = _ => OnUndoRequested?.Invoke(),
                        Children = { new Text(AppStrings.Get("mic.undo")) { Style = $"font-size: 12px; color: {p.Cinnabar};" } }
                    }
                    : new Div()
            }
        };
    }
}
