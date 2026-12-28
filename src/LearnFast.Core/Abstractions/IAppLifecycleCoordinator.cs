namespace LearnFast.Core.Abstractions;

/// <summary>
/// 跨平台应用生命周期与内存压力协调器（适配 Android OnPause/OnStop/OnTrimMemory 与桌面窗口关闭）。
/// </summary>
public interface IAppLifecycleCoordinator
{
    /// <summary>应用切入后台或即将挂起时落盘考试草稿与剩余时间，并安全暂停正在运行的课程生成任务。</summary>
    Task OnBackgroundingAsync(DateTimeOffset utcNow, CancellationToken cancellationToken = default);

    /// <summary>应用回到前台时恢复运行态标记。</summary>
    void OnResuming(DateTimeOffset utcNow);

    /// <summary>系统发出低内存警告（如 Android <c>OnTrimMemory</c>）时释放非关键预览缓存，绝不丢弃用户草稿。</summary>
    int OnLowMemory();
}
