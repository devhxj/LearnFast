using System.Runtime.CompilerServices;
using LearnFast.App.Composition;
using LearnFast.Infrastructure.Git;

namespace LearnFast.App.Platform;

/// <summary>
/// 桌面头工程模块初始化器：向共享 <see cref="DesktopAppRuntime"/> 注册桌面专属实现
/// （Windows 文件对话框与 <c>LibGit2Sharp</c> Git 版本历史），保持 <c>LearnFast.UI</c> 零桌面平台耦合。
/// </summary>
internal static class DesktopPlatformInitializer
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        DesktopAppRuntime.DefaultFileDialogFactory = static () => new WindowsPlatformFileDialogService();
        DesktopAppRuntime.DefaultHistoryServiceFactory = static () => new GitCourseHistoryService();
    }
}
