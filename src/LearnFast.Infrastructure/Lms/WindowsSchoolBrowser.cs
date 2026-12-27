using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Lms;

/// <summary>在新进程中创建独立 WebView2 用户目录。站点登录数据只由浏览器管理，宿主仅接收用户下载的单个课件。</summary>
public static partial class WindowsSchoolBrowser
{
    private const string WorkerFlag = "--lms-browser";
    private static string _origin = "";
    private static string _platform = "";

    public static bool Available => OperatingSystem.IsWindows() && File.Exists(Path.Combine(AppContext.BaseDirectory, "LearnFast.School.dll"));

    public static async Task<string> DownloadAsync(string platform, string url, string directory, CancellationToken ct)
    {
        if (!Available) throw new PlatformNotSupportedException("WebView2");
        var start = new ProcessStartInfo(Environment.ProcessPath ?? throw new InvalidOperationException())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false), WorkingDirectory = directory
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        start.ArgumentList.Add(WorkerFlag);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(LmsActionSafetyClassifier.DefaultAuthTimeout);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("WebView2");
        try
        {
            // 地址可能携带学校授予的临时下载参数，不放在命令行、配置或日志。
            await process.StandardInput.WriteLineAsync(platform);
            await process.StandardInput.WriteAsync(url.AsMemory(), timeout.Token);
            process.StandardInput.Close();
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0) throw new InvalidDataException("WebView2");
            var path = Directory.EnumerateFiles(directory, "material.*").Single();
            if (!LmsMaterialReader.Supported(path) || new FileInfo(path).Length is <= 0 or > LmsMaterialReader.MaxBytes)
                throw new InvalidDataException("LMS");
            return path;
        }
        finally
        {
            if (!process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); }
        }
    }

    /// <summary>该入口只在独立进程执行。每个站点在本机有单独目录，登录窗口关闭时停止同步。</summary>
    public static int Run(bool probe)
    {
        if (!Available) return 2;
        var destination = Environment.CurrentDirectory;
        var address = "";
        if (!probe)
        {
            Console.InputEncoding = new UTF8Encoding(false);
            _platform = Console.ReadLine() ?? "";
            if (!Path.GetFileName(destination).StartsWith("learnfast-lms-", StringComparison.Ordinal)
                || Path.GetDirectoryName(destination) != Path.TrimEndingDirectorySeparator(Path.GetTempPath())) return 2;
            var url = new Uri(Console.In.ReadToEnd().Trim(), UriKind.Absolute);
            address = url.AbsoluteUri;
            _origin = url.GetLeftPart(UriPartial.Authority);
            if (!LmsActionSafetyClassifier.AllowsBrowserRequest(_platform, "GET", address, _origin)) return 2;
            var addresses = Dns.GetHostAddresses(url.DnsSafeHost);
            if (addresses.Length == 0 || addresses.Any(PublicNetworkAddressPolicy.IsDisallowedAddress)) return 2;
        }
        var partition = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(_origin)));
        var profile = probe ? Directory.CreateTempSubdirectory("learnfast-webview-").FullName :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LearnFast", "browser", partition);
        var status = Open(address, profile, destination, $"LearnFast · {_origin}");
        if (probe)
        {
            for (var i = 0; i < 30 && Directory.Exists(profile); i++)
            {
                try { Directory.Delete(profile, true); }
                catch (IOException) { Thread.Sleep(100); }
            }
        }
        return status;
    }

    private static unsafe int Open(string address, string profile, string directory, string title) =>
        OpenSchool(address, profile, directory, title, &Allow,
            (int)LmsActionSafetyClassifier.DefaultAuthTimeout.TotalMilliseconds, LmsMaterialReader.MaxBytes);

    [LibraryImport("LearnFast.School.dll", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32)]
    private static unsafe partial int OpenSchool(string url, string profile, string directory, string title,
        delegate* unmanaged<nint, nint, nint, int> policy, int timeout, long bytes);

    [UnmanagedCallersOnly]
    private static int Allow(nint method, nint address, nint filename)
    {
        // 回调不可跨原生栈传播异常。下载时只允许运行时已支持的材料格式。
        try
        {
            if (filename != 0 && !LmsMaterialReader.Supported(Marshal.PtrToStringUni(filename) ?? "")) return 0;
            return LmsActionSafetyClassifier.AllowsBrowserRequest(_platform, Marshal.PtrToStringUni(method) ?? "",
                Marshal.PtrToStringUni(address) ?? "", _origin) ? 1 : 0;
        }
        catch { return 0; }
    }
}
