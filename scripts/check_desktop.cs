using System.Diagnostics;

// 在 Windows runner 的临时用户环境中确认 Win32 主窗口实际创建并响应消息。
if (!OperatingSystem.IsWindows() || args.Length != 1) return 2;
foreach (var mode in new[] { "--software", "--desktop" })
{
    var clock = Stopwatch.StartNew();
    var start = new ProcessStartInfo(Path.GetFullPath(args[0]), mode) { UseShellExecute = false };
    using var process = Process.Start(start) ?? throw new InvalidOperationException(mode);
    try
    {
        while (process.MainWindowHandle == IntPtr.Zero && !process.HasExited && clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            Thread.Sleep(20);
            process.Refresh();
        }
        if (process.HasExited || process.MainWindowHandle == IntPtr.Zero || !process.Responding)
            throw new InvalidOperationException($"窗口未就绪 {mode}");
        Console.WriteLine($"[desktop] {mode} {clock.ElapsedMilliseconds} ms");
        Thread.Sleep(600);
        process.Refresh();
        if (!process.Responding || !process.CloseMainWindow() || !process.WaitForExit(10000) || process.ExitCode != 0)
            throw new InvalidOperationException($"主窗口无法正常关闭 {mode}");
    }
    finally { if (!process.HasExited) process.Kill(entireProcessTree: true); }
}
return 0;
