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
            // Linux OpenGL ES 每帧为重叠纸面重采样背景。保留半透明底色和水彩动效，
            // 仅省去这一步。上游能复用背景时，按 1× 和 2× 窗口的滚动基准复核。
            AllowBackdropBlur = !OperatingSystem.IsLinux(),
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
