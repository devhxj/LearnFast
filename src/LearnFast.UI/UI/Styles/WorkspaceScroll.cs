using AwAUI.Css.Values;
using AwAUI.Platform;
using AwAUI.UI;

namespace LearnFast.App.UI.Styles;

/// <summary>隔离各页的滚动手势，在连续的普通滚轮刻度之间保留主工作区已经走过的动画时间。</summary>
/// <remarks>
/// AwAUI 0.3.28 在每个刻度到来时从上一帧的位置重新计时。输入若刚好在绘制前到达，
/// 一整帧的位移就会丢失。沿用框架的缓动和帧调度，只在下个刻度到达时补采样上一段曲线。
/// 上游普通滚轮也按事件时刻采样后，可移除此适配并保留帧边界回归测试。
/// </remarks>
internal sealed class WorkspaceScroll
{
    private sealed record Segment(Task Motion, SmoothScrollSimulation Curve, TimeSpan Start);
    private Segment? _segment;

    /// <summary>主工作区在同一页的各次重绘中使用同一控制器，保留位置和输入焦点。</summary>
    public ScrollController Controller { get; private set; } = new();

    /// <summary>切页时断开触控板惯性与旧页的绑定，新页从顶部开始。</summary>
    public void ChangePage()
    {
        Stop();
        // AwAUI 将带相位的手势锁定到控制器。仅在旧控制器上归零仍会收到后续惯性包。
        // 全新的控制器若未明确指定偏移，挂接时会继承同一元素上一次的滚动位置。
        Controller = new ScrollController();
        Controller.JumpTo(0, 0);
    }

    /// <summary>只停止本页发起且尚未被其他输入接管的平滑滚动。</summary>
    public void Stop()
    {
        if (_segment is { Motion.IsCompleted: false }) Controller.Stop();
        _segment = null;
    }

    /// <summary>仅挂在主工作区，保留触控板、横向和带修饰键的滚动事件的默认行为。</summary>
    public void OnWheel(WheelEvent input)
    {
        if (input is not { DefaultPrevented: false, IsPrecise: false, DeltaMode: WheelDeltaMode.Line,
                DeltaX: 0, ScrollPhase: ScrollPhase.None, MomentumPhase: ScrollPhase.None, Modifiers: KeyModifiers.None,
                CurrentTarget: { } workspace }
            || input.DeltaY == 0 || !float.IsFinite(input.DeltaY)
            || workspace.Root is not { Clock: { } clock, Host.Pipeline: { SmoothScrolling: true } pipeline, IsScrollLockActive: false })
            return;

        // 资料列表等子容器由框架判断边界、滚动链与吸附，外层不能抢先消费它们的事件。
        for (var node = input.Target; node is not null && node != workspace; node = node.Parent)
            if (node.ComputedStyle?.OverflowY is CssOverflow.Auto or CssOverflow.Scroll && node.ScrollController.MaxOffset.Y > 0)
                return;

        var scroll = Controller;
        if (workspace.ScrollController != scroll) return;
        // ScrollTo 的任务在结束、拖动、触控板、键盘或程序跳转打断时都会完成。旧目标不可跨操作复用。
        var active = _segment is { Motion.IsCompleted: false } last ? last : null;
        if (scroll.NestedConnection is not null || (scroll.IsScrolling && active is null)) return;
        var animation = scroll.WheelAnimation ?? pipeline.WheelAnimation
            ?? (scroll.Physics ?? pipeline.DefaultScrollPhysics).GetWheelAnimation();
        if (animation.Duration <= TimeSpan.Zero) return;
        var now = clock.Now;
        var limit = scroll.MaxOffset.Y;
        var previous = Math.Clamp(active?.Curve.Target ?? scroll.OffsetY, 0, limit);
        var target = Math.Clamp(previous + input.DeltaY, 0, limit);
        if (target == previous) return;
        if (active is not null)
            scroll.JumpTo(scroll.OffsetX, active.Curve.Position((now - active.Start).TotalSeconds));
        var curve = new SmoothScrollSimulation(scroll.OffsetY, target, animation.Duration, animation.Easing);
        _segment = new Segment(scroll.ScrollTo(scroll.OffsetX, target, animation), curve, now);
        input.PreventDefault();
    }
}
