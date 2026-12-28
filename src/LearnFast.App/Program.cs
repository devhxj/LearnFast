using AwAUI;
using AwAUI.Desktop;
using LearnFast.App.UI.Localization;
using LearnFast.App.Composition;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Persistence;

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
        if (OperatingSystem.IsLinux()) softwareMode = Platform.LinuxRendering.Configure(softwareMode);
        // 运行时要先于窗口配置创建：它按保存的设置或系统区域选定界面语言，窗口标题随后才能取到对应语言的 app.title。
        // 框架依赖方式启动时需带上入口 DLL；NativeAOT 和 apphost 可直接启动自身。
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException(nameof(Environment.ProcessPath));
        string[] prefix = string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase)
            ? [Environment.GetCommandLineArgs()[0]] : [];
        DesktopAppRuntime OpenRuntime() => new(
            ingestWorker: new LearnFast.Infrastructure.Ingest.IngestWorkerClient(exe, prefix));
        // 主进程独占配置与课程目录。读取子进程和自检在前面的分支返回，不参与写锁。
        // 持锁期间才能读取或替换目录指针，避免另一窗口在迁移完成后继续写旧课程。
        Directory.CreateDirectory(DesktopAppRuntime.DefaultConfigDirectory);
        using var configLease = AcquireLease(DesktopAppRuntime.DefaultConfigDirectory, ".learnfast-config.lock");
        if (configLease is null) return 1;
        var runtime = OpenRuntime();
        FileStream? dataLease = null;
        try
        {
            dataLease = AcquireLease(runtime.DataDirectory);
            if (dataLease is null) return 1;
            // 恢复必须在持有两把写锁后、首次加载课程前完成。若有同名冲突则保留隔离区与日志。
            try
            {
                if (runtime.LearningData.RecoverRemovalAsync().GetAwaiter().GetResult() is { } remainder)
                    Console.Error.WriteLine(AppStrings.Format("data.remainder", remainder));
            }
            catch (LearningDataRecoveryException recovery)
            {
                Console.Error.WriteLine(AppStrings.Format("data.recovery", recovery.DirectoryPath));
                return 1;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or
                UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
            {
                Console.Error.WriteLine(AppStrings.Format("data.recovery", runtime.DataDirectory));
                return 1;
            }
            return RunDesktop(args, softwareMode, () => runtime, () =>
            {
                var next = OpenRuntime();
                if (next.DataDirectory != runtime.DataDirectory)
                {
                    var lease = AcquireLease(next.DataDirectory);
                    if (lease is null)
                    {
                        next.Dispose();
                        throw new IOException(AppStrings.Get("data.locked"));
                    }
                    dataLease.Dispose();
                    dataLease = lease;
                }
                runtime.Dispose();
                runtime = next;
            });
        }
        finally
        {
            runtime.Dispose();
            dataLease?.Dispose();
        }
    }

    private static FileStream? AcquireLease(string directory, string fileName = ".learnfast.lock")
    {
        try
        {
            return new FileStream(PathSandbox.ResolveSafePath(directory, fileName), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine(AppStrings.Get("data.locked"));
            return null;
        }
    }

    private static int RunDesktop(string[] args, bool softwareMode, Func<DesktopAppRuntime> getRuntime, Action reload)
    {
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

        if (OperatingSystem.IsLinux())
        {
            builder.ConfigureHost(static (host, context) =>
            {
                Platform.WaylandTextInputRegistration.Prepare(host.Window);
                // 在后端选择完成后接入，包括驱动不可用时由框架选择的软件后端。
                if (context.Renderer is AwAUI.Render.SoftwareRenderBackend software)
                    Platform.SoftwareRasterPolicy.Attach(host, software, Environment.ProcessorCount);
            });
        }

        if (HasFlag(args, "--trace-timings"))
        {
            // 仅性能采样时输出逐帧数值，避免常规使用时的 I/O 及记录任何页面文字。
            builder.ConfigureHost(static host => host.FrameCompleted += static frame =>
            {
                var sample = frame.LastFrame;
                if (!sample.Rendered) return;
                Console.WriteLine(FormattableString.Invariant(
                    $"[timing] {frame.BackendName} {Environment.TickCount64} {(frame.Pipeline.LastFrameScrolled ? 1 : 0)} {sample.BuildMs:F2} {sample.Pipeline.StyleMs:F2} {sample.Pipeline.LayoutMs:F2} {sample.Pipeline.PaintMs:F2} {sample.RasterMs:F2} {sample.TotalMs:F2}"));
            });
        }

        return builder.Run(args, context => new DesktopWorkspaceHost
        {
            SoftwareMode = softwareMode || (context.Renderer.Capabilities & AwAUI.Graphics.BackendCapabilities.Gpu) == 0,
            GetRuntime = getRuntime,
            OnPagePresented = HasFlag(args, "--trace-frames")
                ? (tab, count) => Console.WriteLine($"[frame] {tab} {count}") : null,
            Reload = reload
        });
    }

    private static bool HasFlag(string[] args, string flag) =>
        args.Any(a => string.Equals(a, flag, StringComparison.OrdinalIgnoreCase));
}
