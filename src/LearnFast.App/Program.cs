using AwAUI;
using AwAUI.Desktop;
using LearnFast.App.UI.Pages;

namespace LearnFast.App;

/// <summary>
/// 应用入口：按命令行参数路由桌面模式、读取子进程、无窗口自检、软件渲染与调试器。
/// </summary>
public static class Program
{
    public static int Main(string[] args)
    {
        if (HasFlag(args, "--smoke-test"))
        {
            return SmokeTestRunner.RunAsync().GetAwaiter().GetResult();
        }

        if (HasFlag(args, "--ingest-worker"))
        {
            return LearnFast.Infrastructure.Ingest.IngestWorkerHost.Run(Console.In, Console.Out);
        }

        var softwareMode = HasFlag(args, "--software");
        var builder = AwAppBuilder.Create()
            .UseAppId("LearnFast")
            .UseWindow(options =>
            {
                options.Title = "LearnFast";
                options.Size = new Size(1024, 680);
            });

        if (softwareMode)
        {
            builder.UseSoftwareRenderer();
        }

        using var runtime = new LearnFast.App.Composition.DesktopAppRuntime();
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
