using AwAUI.Headless;
using AwAUI.Threading;
using AwAUI.UI;

namespace LearnFast.App;

/// <summary>为离屏渲染暂存当前 UI 调度器。只在创建窗口的同步代码中使用。</summary>
/// <remarks>
/// AwAUI 在构造 UIRoot 时登记线程调度器，关窗后同一线程上新建的 State 仍会捕获它。
/// 若不恢复，线程池复用该线程后，跨线程写入会投递到已停止运行的离屏窗口。
/// ref struct 确保作用域不会越过 await 后在另一条线程上恢复。
/// </remarks>
public readonly ref struct HeadlessSession()
{
    private readonly IDispatcher? _previous = Reactive.CurrentThreadDispatcher;

    public HeadlessPlatform Platform { get; } = new();

    public void Dispose() => Reactive.CurrentThreadDispatcher = _previous;
}
