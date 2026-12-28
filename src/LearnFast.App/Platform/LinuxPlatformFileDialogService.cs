using System.Diagnostics;
using LearnFast.Core.Abstractions;

namespace LearnFast.App.Platform;

/// <summary>Linux 使用系统 Zenity 选择文件。路径通过标准输出返回，显示文本和文件名均不经 shell。</summary>
public sealed class LinuxPlatformFileDialogService : IPlatformFileDialogService
{
    public bool SupportsDirectorySelection => true;

    public Task<string?> PickDirectoryAsync(string title, CancellationToken cancellationToken = default) =>
        SelectAsync(title, [], null, cancellationToken, directory: true);

    public Task<string?> PickOpenFileAsync(string title, IReadOnlyList<string> allowedExtensions, CancellationToken cancellationToken = default) =>
        SelectAsync(title, allowedExtensions, null, cancellationToken);

    public Task<string?> PickSaveFileAsync(string title, string defaultFileName, string extension, CancellationToken cancellationToken = default) =>
        SelectAsync(title, [extension], Path.GetFileName(defaultFileName), cancellationToken);

    private static async Task<string?> SelectAsync(string title, IReadOnlyList<string> extensions, string? saveName, CancellationToken ct,
        bool directory = false)
    {
        ct.ThrowIfCancellationRequested();
        var info = new ProcessStartInfo("/usr/bin/zenity")
        {
            UseShellExecute = false, RedirectStandardOutput = true,
            ArgumentList = { "--file-selection", $"--title={title}" }
        };
        if (directory) info.ArgumentList.Add("--directory");
        var patterns = extensions.Select(e => e.TrimStart('*', '.')).Where(e => e.Length > 0)
            .SelectMany(e => new[] { "*." + e.ToLowerInvariant(), "*." + e.ToUpperInvariant() }).Distinct();
        var filter = string.Join(' ', patterns);
        if (filter.Length > 0) info.ArgumentList.Add($"--file-filter={filter}");
        if (saveName is not null)
        {
            info.ArgumentList.Add("--save");
            info.ArgumentList.Add($"--filename={Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), saveName)}");
        }
        using var dialog = Process.Start(info) ?? throw new IOException("Zenity");
        try
        {
            var result = await dialog.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await dialog.WaitForExitAsync(ct).ConfigureAwait(false);
            if (dialog.ExitCode == 1) return null;
            if (dialog.ExitCode != 0) throw new IOException($"Zenity ({dialog.ExitCode})");
            // 仅移除协议的最后一个换行符，Linux 文件名允许包含空白。
            var path = result.EndsWith('\n') ? result[..^1] : result;
            if (!Path.IsPathFullyQualified(path)) throw new InvalidDataException("Zenity");
            return path;
        }
        finally { if (!dialog.HasExited) dialog.Kill(); }
    }
}
