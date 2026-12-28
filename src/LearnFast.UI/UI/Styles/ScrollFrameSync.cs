using AwAUI.Css.Values;
using AwAUI.UI;

namespace LearnFast.App.UI.Styles;

/// <summary>让滚动容器的几何和命中区域在逻辑偏移变化的同一帧更新。</summary>
/// <remarks>
/// AwAUI 0.3.27–0.3.28 的纯合成路径先推进滚动时钟，再跳过应用偏移的布局阶段。
/// 装饰动画若抢先请求了帧，随后到达的输入会被合并，单靠 FrameRequested 观察不到这次滚动。
/// 直接订阅滚动控制器，不依赖下一帧或上一帧的状态。上游在合成前检查待应用位移后可移除。
/// </remarks>
internal sealed class ScrollFrameSync : IDisposable
{
    private List<ScrollController> _tracked = [];
    private List<ScrollController> _visible = [];
    private IDisposable? _subscription;
    private bool _pending;

    /// <summary>只有布局变化才重新查找滚动容器。页面内的题号、资料列表和正文使用同一个订阅。</summary>
    public void Update(UIHost host)
    {
        if (_subscription is not null && !host.Pipeline.LastTimings.LayoutRan) return;
        Collect(host.Root.RootElement);
        if (_subscription is null || !_visible.SequenceEqual(_tracked))
        {
            _subscription?.Dispose();
            (_tracked, _visible) = (_visible, _tracked);
            var initial = true;
            _subscription = Reactive.Effect(() =>
            {
                // 只跟踪位移，避免订阅组件的其他状态或因初次收集而申请空帧。
                foreach (var scroll in _tracked)
                {
                    _ = scroll.ReactiveOffsetX;
                    _ = scroll.ReactiveOffsetY;
                }
                if (initial || _pending) return;
                _pending = true;
                host.Root.RequestAfterLayout(Applied);
            });
            initial = false;
        }
        _visible.Clear();
    }

    private void Applied() => _pending = false;

    private void Collect(Element element)
    {
        if (element.ComputedStyle is { } style && (style.OverflowY is CssOverflow.Auto or CssOverflow.Scroll
            || style.OverflowX is CssOverflow.Auto or CssOverflow.Scroll))
            _visible.Add(element.ScrollController);
        for (var child = element.FirstChild; child is not null; child = child.NextSibling) Collect(child);
    }

    public void Dispose()
    {
        _subscription?.Dispose();
        _subscription = null;
        _tracked.Clear();
    }
}
