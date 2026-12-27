using System.Diagnostics;
using System.Net;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Lms;

/// <summary>按平台取得一次性课件。Linux 由用户在系统浏览器完成登录并显式选择下载的文件。</summary>
/// <remarks>只交给外部浏览器公开站点首页，避免带查询参数的临时地址出现在进程命令行。
/// 浏览器自行管理会话，应用不读取浏览器数据或监视下载目录。</remarks>
public static class DesktopSchoolBrowser
{
    private const string Open = "/usr/bin/xdg-open";
    public static bool Available => OperatingSystem.IsLinux() ? File.Exists(Open) : WindowsSchoolBrowser.Available;

    public static async Task<string?> DownloadAsync(string platform, string url, string directory,
        IPlatformFileDialogService dialogs, string pickTitle, CancellationToken ct)
    {
        if (!OperatingSystem.IsLinux())
            return await WindowsSchoolBrowser.DownloadAsync(platform, url, directory, ct).ConfigureAwait(false);

        var origin = GetSchoolOrigin(platform, url);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(LmsActionSafetyClassifier.DefaultAuthTimeout);
        var token = deadline.Token;
        var addresses = await Dns.GetHostAddressesAsync(origin.DnsSafeHost, token).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(PublicNetworkAddressPolicy.IsDisallowedAddress))
            throw new InvalidDataException("LMS");
        using var process = Process.Start(new ProcessStartInfo(Open)
        {
            UseShellExecute = false, ArgumentList = { origin.AbsoluteUri }
        }) ?? throw new IOException("xdg-open");
        var selected = await dialogs.PickOpenFileAsync(pickTitle, LmsMaterialReader.Extensions, token).ConfigureAwait(false);
        if (selected is null) return null;
        if (!LmsMaterialReader.Supported(selected)) throw new InvalidDataException("LMS");
        // 读取与验证同一打开文件，并固定本次导入的快照。不会删除用户在浏览器中下载的原件。
        await using var input = File.OpenRead(selected);
        if (input.Length is <= 0 or > LmsMaterialReader.MaxBytes) throw new InvalidDataException("LMS");
        return await LmsMaterialReader.SaveAsync(input, Path.GetExtension(selected).ToLowerInvariant(), directory, token).ConfigureAwait(false);
    }

    /// <summary>只允许 Moodle 和 Canvas 的只读 HTTPS 入口，剥离路径、参数与片段。</summary>
    public static Uri GetSchoolOrigin(string platform, string url)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var address)
            || !LmsActionSafetyClassifier.AllowsBrowserRequest(platform, "GET", address.AbsoluteUri, address.GetLeftPart(UriPartial.Authority)))
            throw new InvalidDataException("LMS");
        return new Uri(address.GetLeftPart(UriPartial.Authority));
    }
}
