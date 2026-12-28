using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.UI.Pages;

namespace LearnFast.App;

/// <summary>数据操作提交后重建工作区，使用新的课程仓储、检索服务与定时器。窗口和 UI 线程保持不变。</summary>
public sealed partial class DesktopWorkspaceHost : Component
{
    public required Func<DesktopAppRuntime> GetRuntime { get; init; }
    public required Action Reload { get; init; }
    public bool SoftwareMode { get; init; }
    public Action<string, int>? OnPagePresented { get; init; }

    protected override Node Build()
    {
        var runtime = GetRuntime();
        return new MainPage
        {
            Key = runtime,
            Runtime = runtime,
            SoftwareMode = SoftwareMode,
            // Linux OpenGL ES 每帧为重叠纸面重采样背景，循环装饰还会让静置的 4K 窗口持续提交全屏画面。
            // 保留纸面、滚动和课内播放。后端支持局部合成后，用空闲帧数和 1×、2× 滚动基准复核默认值。
            AllowBackdropBlur = !OperatingSystem.IsLinux(),
            PreferStaticDecorations = OperatingSystem.IsLinux(),
            OnPagePresented = OnPagePresented,
            InitialTab = runtime.Onboarding.Completed ? MainPage.TabToday : MainPage.TabOnboarding,
            OnReopenData = Reopen
        };
    }

    private void Reopen()
    {
        Reload();
        Invalidate();
    }
}
