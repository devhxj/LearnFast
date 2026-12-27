using AwAUI;
using AwAUI.Desktop;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;

namespace LearnFast.App;

/// <summary>
/// 应用入口：按命令行参数路由桌面模式、读取子进程、无窗口自检、软件渲染与调试器。
/// </summary>
public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--lms-browser"] or ["--browser-test"])
        {
            try { return LearnFast.Infrastructure.Lms.WindowsSchoolBrowser.Run(args[0] == "--browser-test"); }
            catch (Exception error) { Console.Error.WriteLine(error.GetType().Name); return 1; }
        }
        if (HasFlag(args, "--speech-test"))
        {
            try { return DistributionChecks.SpeechAsync().GetAwaiter().GetResult(); }
            catch (Exception error)
            {
                // 测试仅处理内置句子，明确返回失败码，避免在无人值守的桌面等待系统错误报告。
                Console.Error.WriteLine($"[speech-test] {error.GetType().Name} {error.Message}");
                return 1;
            }
        }
        if (HasFlag(args, "--smoke-test"))
        {
            return SmokeTestRunner.RunAsync().GetAwaiter().GetResult();
        }

        if (HasFlag(args, "--ingest-worker"))
        {
            return LearnFast.Infrastructure.Ingest.IngestWorkerHost.Run(Console.In, Console.Out);
        }

        var softwareMode = HasFlag(args, "--software");
        // 运行时要先于窗口配置创建：它按保存的设置或系统区域选定界面语言，窗口标题随后才能取到对应语言的 app.title。
        // 框架依赖方式启动时需带上入口 DLL；NativeAOT 和 apphost 可直接启动自身。
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException(nameof(Environment.ProcessPath));
        string[] prefix = string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? [Environment.GetCommandLineArgs()[0]] : [];
        using var runtime = new LearnFast.App.Composition.DesktopAppRuntime(
            ingestWorker: new LearnFast.Infrastructure.Ingest.IngestWorkerClient(exe, prefix));
        var builder = AwAppBuilder.Create()
            .UseAppId("LearnFast")
            .UseWindow(options =>
            {
                options.Title = AppStrings.Get("app.title");
                options.Size = new Size(1024, 680);
            });

        if (softwareMode)
        {
            builder.UseSoftwareRenderer();
        }

        return builder.Run(args, _ => new MainPage
        {
            SoftwareMode = softwareMode,
            Runtime = runtime,
            InitialTab = runtime.Onboarding.Completed ? MainPage.TabToday : MainPage.TabOnboarding
        });
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
}
