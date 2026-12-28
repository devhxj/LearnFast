using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.Core.Layout;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>通过可访问名称定位真实布局框，点击窗口内的控件。测试不需要知道组件内部的事件处理器。</summary>
internal ref struct InteractionWindow
{
    private readonly LearnFast.App.HeadlessSession _session = new();
    private readonly SoftwareRenderBackend _backend = new();
    private readonly HeadlessWindow _window;
    private readonly Size _size;
    private long _clock;
    public UIHost Host { get; }
    public AdaptiveLayoutProfile Layout { get; }

    // 结构的隐式无参构造只做清零。显式转发确保每种窗口尺寸都拥有可释放的平台与后端。
    public InteractionWindow() : this(420, 1000) { }

    public InteractionWindow(int width, int height)
    {
        LearnFast.App.UI.Styles.LearnFastStyleSheet.EnsureRegistered();
        var platform = _session.Platform;
        _size = new Size(width, height);
        var options = new WindowOptions { Size = _size };
        Layout = AdaptiveLayoutProfile.Resolve(ViewportMetrics.DesktopDefault with { WidthDp = width, HeightDp = height });
        _window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        Host = new UIHost(_window, _backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
    }

    public void Mount(Node view)
    {
        Host.Mount(view);
        Frame();
    }

    public bool Has(string name) => Host.Root.Accessibility.FindFirstByName(name) is not null;

    /// <summary>从实际内容向上寻找有垂直滚动范围的最近一层，兼容不同窗口的导航布局和内嵌列表。</summary>
    public static Element VerticalScrollContainer(Element content)
    {
        for (Element? node = content; node is not null; node = node.Parent)
            if (node.ScrollController.MaxOffset.Y > 0) return node;
        throw new InvalidOperationException("No vertically scrollable ancestor.");
    }

    /// <summary>把指定控件移至其滚动视口中央，后续点击仍走窗口的真实命中测试。</summary>
    public ScrollController Reveal(string name, string role)
    {
        var target = Host.Root.Accessibility.FindByName(name).First(node => node.Role == role).Element;
        var container = VerticalScrollContainer(target);
        var scroll = container.ScrollController;
        var delta = target.GetBoundingClientRect().Center.Y - container.GetBoundingClientRect().Center.Y;
        scroll.JumpTo(scroll.OffsetX, scroll.OffsetY + delta);
        Frame();
        return scroll;
    }

    public Rect Bounds(string name, string? role = null)
    {
        var target = Host.Root.Accessibility.FindByName(name).FirstOrDefault(node => role is null || node.Role == role);
        Assert.True(target is not null, name);
        var rect = target.Element.GetBoundingClientRect();
        Assert.True(rect.Width > 0 && rect.Height > 0 && rect.X >= 0 && rect.Y >= 0
            && rect.X + rect.Width <= _size.Width && rect.Y + rect.Height <= _size.Height, $"{name} {rect}");
        return rect;
    }

    public void Click(string name)
    {
        var rect = Bounds(name);
        Click(new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2));
    }

    public void Click(Point point) => Press(point, 20);

    /// <summary>每个采样点单独过一帧，覆盖组件重建时手势是否中断。</summary>
    public void Drag(Point from, Point to, params Point[] via)
    {
        _window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1,
            from, PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(_clock += 20)));
        Frame();
        foreach (var point in via)
        {
            _window.SendPointer(new RawPointerEvent(RawPointerEventType.Move, PointerType.Mouse, 1,
                point, PointerButtons.None, PointerButtons.Left, default, TimeSpan.FromMilliseconds(_clock += 20)));
            Frame();
        }
        _window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1,
            to, PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(_clock += 20)));
        Frame();
    }

    public void TypeFocused(string content)
    {
        _window.SendText(content);
        Frame();
    }

    /// <summary>按键投递到当前焦点，覆盖实际的冒泡、默认动作和导航拦截。</summary>
    public void TypeKey(PhysicalKey key, KeyModifiers modifiers = KeyModifiers.None)
    {
        _window.TypeKey(key, modifiers);
        Frame();
    }

    /// <summary>长按产生的重复按下事件没有新的抬起，不应二次选择或提交。</summary>
    public void RepeatKey(PhysicalKey key, string logical)
    {
        _window.SendKey(new RawKeyEvent(RawKeyEventType.Down, key, KeyModifiers.None, true, 0, TimeSpan.Zero, logical));
        Frame();
    }

    public void Press(Point point, int milliseconds)
    {
        _window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1,
            point, PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(_clock += 20)));
        _window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1,
            point, PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(_clock += milliseconds)));
        Frame();
    }

    public void Type(string name, string content)
    {
        // 题注和输入框可能同名，必须真正点击可编辑控件。
        Click(Bounds(name, "textbox").Center);
        _window.SendText(content);
        Frame();
    }

    public void Frame()
    {
        _session.Platform.RunFrame();
        Host.RunFrame();
        _session.Platform.RunFrame();
    }

    /// <summary>在创建窗口的线程泵送后台工作回调，直到指定的实际控件出现或测试超时。</summary>
    public void WaitFor(string name)
    {
        var root = Host.Root;
        WaitUntil(() => root.Accessibility.FindFirstByName(name) is not null, name);
    }

    public void WaitUntil(Func<bool> ready, string description)
    {
        var limit = Environment.TickCount64 + 10000;
        while (!ready() && Environment.TickCount64 < limit)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            Thread.Yield();
            Frame();
        }
        Assert.True(ready(), description);
    }

    public void Capture(string name, bool compare = false)
    {
        using var snapshot = Host.CaptureSnapshot(1);
        Assert.NotNull(snapshot);
        VisualEvidence.Capture(snapshot, name, compare);
    }

    public void Dispose()
    {
        Host.Dispose();
        _window.Dispose();
        _backend.Dispose();
        _session.Dispose();
    }
}
