#!/usr/bin/env dotnet
#:property PublishAot=false
#:property AllowUnsafeBlocks=true
#:project ../src/LearnFast.Infrastructure/LearnFast.Infrastructure.csproj
#:include benchmarks/X11Close.cs
using System.Diagnostics;
using System.Globalization;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;

// 在独立的 Xvfb、D-Bus、配置及数据目录内启动新进程。父进程计时包含 exec、窗口构造、读取示例课程库和实际绘制。
// 不驱逐系统文件缓存。另发送真实 Ctrl+2，再从独立 X 服务器取样动态帧与滚动前后的正文。
if (!OperatingSystem.IsLinux()) return 2;
if (args.Length == 1)
{
    var app = Path.GetFullPath(args[0]);
    if (!File.Exists(app)) throw new FileNotFoundException(app);
    var host = Environment.ProcessPath!;
    var isolated = new ProcessStartInfo("xvfb-run")
    {
        UseShellExecute = false, ArgumentList = { "-a", "dbus-run-session", "--", host }
    };
    if (Path.GetFileName(host) == "dotnet") isolated.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
    isolated.ArgumentList.Add("--isolated");
    isolated.ArgumentList.Add(app);
    isolated.Environment.Remove("WAYLAND_DISPLAY");
    isolated.Environment.Remove("WAYLAND_SOCKET");
    isolated.Environment.Remove("AWAUI_LINUX_BACKEND");
    isolated.Environment.Remove("AWAUI_X11_SHM");
    isolated.Environment.Remove("AWAUI_RENDERER");
    isolated.Environment["XDG_SESSION_TYPE"] = "x11";
    using var child = Process.Start(isolated)!;
    await child.WaitForExitAsync();
    return child.ExitCode;
}
if (args is not ["--isolated", var executable]) return 2;

var results = new List<long>();
foreach (var mode in new[] { "--software", "--desktop" })
{
    for (var iteration = 1; iteration <= 3; iteration++)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ct = timeout.Token;
        var home = Directory.CreateTempSubdirectory("learnfast-frame-");
        try
        {
            var config = home.CreateSubdirectory("config").CreateSubdirectory("LearnFast");
            var data = home.CreateSubdirectory("data").CreateSubdirectory("LearnFast");
            await File.WriteAllTextAsync(Path.Join(config.FullName, "onboarding.json"),
                """{"schema_version":1,"completed":true,"current_step":5}""", ct);
            // 两组固定使用同一语言，避免宿主区域设置与缺字回退开销混入动效对照。
            var fullMotion = iteration != 2;
            var motion = fullMotion ? "full" : "system";
            await File.WriteAllTextAsync(Path.Join(config.FullName, "ui-theme.json"),
                $$"""{"schema_version":1,"language":"zh-Hans","motion_level":"{{motion}}"}""", ct);
            await BuiltinSampleCourseFactory.SaveIntoRepositoryAsync(new FileSystemCourseRepository(data.FullName), ct);
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, ArgumentList = { mode, "--trace-frames" }, RedirectStandardOutput = true
            };
            // 与连续截屏分开，避免解码器的 CPU 开销和外部采样改变滚动的耗时分布。
            if (iteration != 1) start.ArgumentList.Add("--trace-timings");
            start.Environment["HOME"] = home.FullName;
            start.Environment["XDG_RUNTIME_DIR"] = home.FullName;
            start.Environment["XDG_CONFIG_HOME"] = config.Parent!.FullName;
            start.Environment["XDG_DATA_HOME"] = data.Parent!.FullName;
            start.Environment["XDG_CACHE_HOME"] = home.CreateSubdirectory("cache").FullName;
            start.Environment["LEARNFAST_FAKE_AI"] = "1";
            var timer = Stopwatch.StartNew();
            using var process = Process.Start(start)!;
            try
            {
                await WaitForPageAsync(process, "today", ct);
                var first = timer.ElapsedMilliseconds;
                results.Add(first);
                var id = (await XdotoolAsync(ct, "search", "--onlyvisible", "--class", "LearnFast")).Split('\n').Single();
                if (!nuint.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var window))
                    throw new IOException("LearnFast 窗口未找到。");
                await XdotoolAsync(ct, "windowfocus", "--sync", id, "key", "--clearmodifiers", "ctrl+2");
                await WaitForPageAsync(process, "courses", ct);
                Console.WriteLine($"[G5] {mode} {iteration} library_frame={first}ms courses_frame={timer.ElapsedMilliseconds}ms");
                if (iteration == 1)
                {
                    await XdotoolAsync(ct, "key", "--clearmodifiers", "ctrl+1");
                    await WaitForPageAsync(process, "today", ct);
                    await CheckPresentationAsync(process, id, ct);
                }
                else await MeasureScrollAsync(process, id, mode, motion, ct);
                // 继续排空逐帧日志，否则死锁的可能是重定向管道，并非窗口退出逻辑。
                var drain = process.StandardOutput.ReadToEndAsync(ct);
                var closing = Stopwatch.StartNew();
                X11Close.Request(window);
                await process.WaitForExitAsync(ct);
                await drain;
                if (process.ExitCode != 0) throw new IOException($"窗口关闭返回 {process.ExitCode}。");
                Console.WriteLine($"[G4] {mode} {iteration} close={closing.ElapsedMilliseconds}ms exit=0");
            }
            finally
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
        finally { home.Delete(recursive: true); }
    }
}

Console.WriteLine($"[G5] first frame max={results.Max()}ms, budget <800ms");
return results.Max() < 800 ? 0 : 1;

static async Task MeasureScrollAsync(Process app, string window, string mode, string motion, CancellationToken ct)
{
    await XdotoolAsync(ct, "key", "--clearmodifiers", "ctrl+comma");
    var first = await WaitForPageAsync(app, "settings", ct) ?? throw new InvalidDataException("缺少设置页首帧计时。");
    Console.WriteLine(FormattableString.Invariant(
        $"[G5] {mode} {motion} settings layout={first.LayoutMs:F2}ms raster={first.RasterMs:F2}ms total={first.TotalMs:F2}ms"));
    await XdotoolAsync(ct, "mousemove", "--window", window, "512", "380");
    var samples = new List<FrameTiming>();
    // 先消费管道，避免逐帧输出写满管道时阻塞正在测量的 UI 线程。切回今日页标记采样结束。
    var reader = WaitForPageAsync(app, "today", ct, samples);
    await Task.Delay(400, ct);
    await RollAsync("5");
    // 父子进程使用同一台 Linux 主机的单调时钟。按实际换向时刻分组，排除刻意停顿，保留手势内的长帧。
    var reversal = Environment.TickCount64;
    await RollAsync("4");
    await XdotoolAsync(ct, "key", "--clearmodifiers", "ctrl+1");
    await reader;
    var down = samples.Where(frame => frame.Tick < reversal).ToArray();
    var up = samples.Where(frame => frame.Tick >= reversal).ToArray();
    if (down.Length < 2 || up.Length < 2) throw new InvalidDataException("未能在两个方向采集到连续滚动的帧。");
    var elapsed = samples.Select(frame => frame.TotalMs).Order().ToArray();
    var intervals = Intervals(down).Concat(Intervals(up)).Order().ToArray();
    // 60 Hz 下 25 ms 是一帧与两帧的中点。单列长间隔次数，避免少量停顿隐没在 P95 中。
    Console.WriteLine(FormattableString.Invariant(
        $"[G5] {mode} {motion} scrolling frames={samples.Count} median={Percentile(elapsed, 0.5):F2}ms p95={Percentile(elapsed, 0.95):F2}ms max={elapsed[^1]:F2}ms interval_p95={Percentile(intervals, 0.95)}ms interval_max={intervals[^1]}ms gaps_gt_25ms={intervals.Count(gap => gap > 25)}/{intervals.Length}"));

    async Task RollAsync(string button)
    {
        await XdotoolAsync(ct, "click", "--repeat", "20", "--delay", "50", button);
        await Task.Delay(400, ct);
    }

    static IEnumerable<long> Intervals(FrameTiming[] frames) =>
        frames.Zip(frames.Skip(1), (earlier, later) => later.Tick - earlier.Tick);

    static T Percentile<T>(T[] sorted, double fraction) => sorted[(int)Math.Ceiling(sorted.Length * fraction) - 1];
}

static async Task CheckPresentationAsync(Process app, string window, CancellationToken ct)
{
    // 只看 X 服务器收到的窗口像素。应用内部截图和 FrameCompleted 都无法检测共享缓冲提交后的撕裂。
    await Task.Delay(750, ct);
    var frames = await SampleAsync(window, 60, ct);
    var ink = frames.Select(pixels => pixels.Count(x => x < 160)).ToArray();
    Console.WriteLine($"[G4] today samples={ink.Length} body_ink={ink.Min()}..{ink.Max()}");
    if (ink.Min() < 100 || ink.Min() * 2 < ink.Max())
        throw new InvalidDataException("连续帧中出现了空白或大面积缺失的正文。");

    await XdotoolAsync(ct, "key", "--clearmodifiers", "ctrl+comma");
    await WaitForPageAsync(app, "settings", ct);
    await XdotoolAsync(ct, "mousemove", "--window", window, "512", "380");
    await Task.Delay(750, ct);
    var before = (await SampleAsync(window, 1, ct))[0];
    await XdotoolAsync(ct, "click", "--repeat", "6", "--delay", "50", "5");
    await Task.Delay(450, ct);
    var after = (await SampleAsync(window, 1, ct))[0];
    // 暖纸背景本身会缓慢移动。只计较暗且有明显明暗变化的像素，以确认设置表单发生了位移。
    var moved = before.Zip(after, (a, b) => Math.Min(a, b) < 160 && Math.Abs(a - b) > 50).Count(x => x);
    Console.WriteLine($"[G4] settings changed_ink={moved}");
    if (moved < 200 || after.Count(x => x < 160) < 100)
        throw new InvalidDataException("滚动后设置页正文未移动或已消失。");
}

static async Task<byte[][]> SampleAsync(string window, int count, CancellationToken ct)
{
    var start = new ProcessStartInfo("ffmpeg")
    {
        UseShellExecute = false, RedirectStandardOutput = true,
        ArgumentList =
        {
            "-nostdin", "-loglevel", "error", "-f", "x11grab", "-framerate", "40", "-draw_mouse", "0",
            "-window_id", window, "-i", Environment.GetEnvironmentVariable("DISPLAY")!,
            "-frames:v", count.ToString(System.Globalization.CultureInfo.InvariantCulture),
            "-vf", "scale=512:340:flags=area,crop=448:240:32:84,format=gray",
            "-threads", "1", "-f", "rawvideo", "pipe:1"
        }
    };
    using var child = Process.Start(start)!;
    try
    {
        var frames = new byte[count][];
        for (var i = 0; i < count; i++)
        {
            frames[i] = new byte[448 * 240];
            await child.StandardOutput.BaseStream.ReadExactlyAsync(frames[i], ct);
        }
        await child.WaitForExitAsync(ct);
        if (child.ExitCode != 0) throw new IOException("ffmpeg x11grab");
        return frames;
    }
    finally { if (!child.HasExited) child.Kill(); }
}

static async Task<FrameTiming?> WaitForPageAsync(Process process, string tab, CancellationToken ct,
    List<FrameTiming>? scrolling = null)
{
    FrameTiming? last = null;
    while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
    {
        // 同一帧先由主机输出计时，随后由 MainPage 确认画面。后端名可能含空格，数值从末尾读取。
        if (line.StartsWith("[timing] ", StringComparison.Ordinal))
        {
            var fields = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var timing = new FrameTiming(long.Parse(fields[^8], CultureInfo.InvariantCulture),
                double.Parse(fields[^4], CultureInfo.InvariantCulture), double.Parse(fields[^2], CultureInfo.InvariantCulture),
                double.Parse(fields[^1], CultureInfo.InvariantCulture));
            if (fields[^7] == "1") scrolling?.Add(timing);
            last = timing;
        }
        if (!line.StartsWith("[frame] ", StringComparison.Ordinal)) continue;
        if (line != $"[frame] {tab} 1") throw new InvalidDataException(line);
        return last;
    }
    throw new IOException("桌面进程在呈现目标页面前退出。");
}

static async Task<string> XdotoolAsync(CancellationToken ct, params string[] args)
{
    var start = new ProcessStartInfo("xdotool") { UseShellExecute = false, RedirectStandardOutput = true };
    foreach (var item in args) start.ArgumentList.Add(item);
    using var child = Process.Start(start)!;
    try
    {
        var output = await child.StandardOutput.ReadToEndAsync(ct);
        await child.WaitForExitAsync(ct);
        if (child.ExitCode != 0) throw new IOException("xdotool " + args[0]);
        return output.Trim();
    }
    finally { if (!child.HasExited) child.Kill(); }
}

/// <summary>应用完成一帧的单调时间与该帧处理耗时。两次完成的间隔还包括调度和等待。</summary>
readonly record struct FrameTiming(long Tick, double LayoutMs, double RasterMs, double TotalMs);
