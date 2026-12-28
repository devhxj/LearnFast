using AwAUI.Platform;
using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>短按开关录音，长按松手结束。指针捕获保证移出控件后松手也能停止，取消手势丢弃本次录音。</summary>
public sealed partial class DictationTrigger : Component
{
    public required ThemePalette Palette { get; set; }
    public required string Hotkey { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public bool Recording { get; set; }
    public required Action Start { get; init; }
    public required Action Finish { get; init; }
    public required Action Cancel { get; init; }
    private long? _pointer;
    private TimeSpan _pressed;
    private bool _stopOnRelease;
    private static readonly TimeSpan Hold = TimeSpan.FromMilliseconds(350);

    protected override Node Build()
    {
        var title = Recording ? AppStrings.Get("mic.stop") : AppStrings.Format("speech.hold", Hotkey);
        var p = Palette;
        return new Div
        {
            AriaLabel = title, Class = "lf-btn",
            Style = $"{ResponsiveLayoutStyle.ButtonMetrics(Layout, true)} border-radius:999px; background-color:{p.Paper}; border:1px solid {p.Border}; cursor:pointer;",
            Children = { new Text(title) { Style = $"color:{(Recording ? p.CinnabarText : p.Ink)}; font-size:13px;" } },
            OnPointerDown = ev =>
            {
                if (_pointer is not null || ev.PointerType == PointerType.Mouse && ev.Button != PointerButtons.Left) return;
                _pointer = ev.PointerId;
                _pressed = ev.Timestamp;
                _stopOnRelease = Recording;
                ev.CurrentTarget?.SetPointerCapture(ev.PointerId);
                if (!Recording) Start();
            },
            OnPointerUp = ev =>
            {
                if (_pointer != ev.PointerId) return;
                _pointer = null;
                ev.CurrentTarget?.ReleasePointerCapture(ev.PointerId);
                if (_stopOnRelease || ev.Timestamp - _pressed >= Hold) Finish();
            },
            OnPointerCancel = ev =>
            {
                if (_pointer != ev.PointerId) return;
                _pointer = null;
                Cancel();
            }
        };
    }
}
