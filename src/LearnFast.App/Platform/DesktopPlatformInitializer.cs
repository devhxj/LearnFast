using System.Runtime.CompilerServices;
using LearnFast.App.Composition;
using LearnFast.Infrastructure.Git;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.App.Platform;

/// <summary>
/// 桌面头工程模块初始化器：向共享 <see cref="DesktopAppRuntime"/> 注册桌面专属实现
/// （系统文件对话框、Linux 钥匙串与 <c>LibGit2Sharp</c> Git 版本历史），保持 <c>LearnFast.UI</c> 零桌面平台耦合。
/// </summary>
internal static class DesktopPlatformInitializer
{
    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static IMasterKeyProvider CreateLinuxKeyProvider(string directory) => new LinuxSecretServiceKeyProvider(directory);

    [ModuleInitializer]
    internal static void Initialize()
    {
        if (OperatingSystem.IsLinux())
        {
            DesktopAppRuntime.DefaultFileDialogFactory = static () => new LinuxPlatformFileDialogService();
            DesktopAppRuntime.DefaultMasterKeyProviderFactory = CreateLinuxKeyProvider;
        }
        else
        {
            DesktopAppRuntime.DefaultFileDialogFactory = static () => new WindowsPlatformFileDialogService();
        }
        DesktopAppRuntime.DefaultHistoryServiceFactory = static () => new GitCourseHistoryService();
    }
}
