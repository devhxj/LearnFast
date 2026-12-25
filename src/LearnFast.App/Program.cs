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
            Console.Error.WriteLine("[ingest-worker] M0 Batch A 骨架占位：读取与 OCR 子进程协议将在 Batch C（V6–V8）接入。");
            return 0;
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

        return builder.Run(args, _ => new MainPage { SoftwareMode = softwareMode });
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
}
