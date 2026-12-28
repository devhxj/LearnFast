using System.Security.Cryptography;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Persistence;
using Artifact = LearnFast.Infrastructure.LocalModels.LocalModelPackage.Artifact;

namespace LearnFast.Infrastructure.LocalModels;

/// <summary>只反映本应用数据目录，不对其他位置的自备模型做版本推断。</summary>
public enum LocalModelInstallState { Missing, Partial, Present, Inaccessible }

/// <summary>安装器的字节进度仅反映下载或导入，不代表模型已经完成校验与安装。</summary>
public readonly record struct ModelTransferProgress(long Received, long Total, bool Verifying);

/// <summary>下载或离线导入固定版本模型。旧目录不覆盖，完整校验、写入来源与许可说明后，整目录原子发布。</summary>
public sealed class LocalModelInstaller(string dataDirectory, HttpClient http)
{
    private readonly string _data = StoragePaths.PhysicalDirectory(dataDirectory);
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string Resolve(string relativePath) => PathSandbox.ResolveSafePath(_data, relativePath);
    private string Target(LocalModelPackage package) => Resolve("models/" + package.DirectoryName);
    private string Part(Artifact file) => Resolve("models/.partial/" + file.Sha256 + ".part");

    /// <summary>避免在界面每次重绘时读几百 MB 权重。实际内容校验在显式安装或校验时执行。</summary>
    public LocalModelInstallState Inspect(LocalModelPackage package)
    {
        try
        {
            var target = Target(package);
            if (Directory.Exists(target)) return LocalModelInstallState.Present;
            if (File.Exists(target)) return LocalModelInstallState.Inaccessible;
            var pending = package.Files.Select(Part).Where(File.Exists).ToArray();
            if (pending.Any(path => !LocalFile.IsRegular(path))) return LocalModelInstallState.Inaccessible;
            return pending.Length > 0 ? LocalModelInstallState.Partial : LocalModelInstallState.Missing;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return LocalModelInstallState.Inaccessible;
        }
    }

    /// <summary>只校验已安装的固定版本，不请求网络、不修改文件。自备模型可以使用独立配置目录。</summary>
    public Task<bool> VerifyAsync(LocalModelPackage package, CancellationToken ct = default) =>
        VerifyAsync(package, Target(package), ct);

    private static async Task<bool> VerifyAsync(LocalModelPackage package, string root, CancellationToken ct)
    {
        if (!Directory.Exists(root)) return false;
        if (package == LocalModelPackage.Narration) return await KokoroBundle.VerifyAsync(root, ct).ConfigureAwait(false);
        foreach (var item in package.Files)
            if (!await MatchesAsync(PathSandbox.ResolveSafePath(root, item.Name), item, ct).ConfigureAwait(false)) return false;
        return true;
    }

    internal static async Task<bool> MatchesAsync(string file, Artifact item, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!LocalFile.IsRegular(file) || new FileInfo(file).Length != item.Size) return false;
        await using var stream = LocalFile.OpenRead(file);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false)) == item.Sha256;
    }

    /// <summary>仅用户点击下载后调用。路径、大小和摘要来自只读目录，任何失败都不会自动启用在线替代服务。</summary>
    public Task InstallAsync(LocalModelPackage package, Action<ModelTransferProgress>? progress = null, CancellationToken ct = default) =>
        InstallCoreAsync(package, null, progress, ct);

    /// <summary>离线选择已有权重的目录，输入缺失、损坏或版本不符时绝不回退网络。</summary>
    public Task ImportAsync(LocalModelPackage package, string sourceDirectory,
        Action<ModelTransferProgress>? progress = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectory);
        var source = StoragePaths.PhysicalDirectory(sourceDirectory);
        if (!Directory.Exists(source)) throw new DirectoryNotFoundException();
        return InstallCoreAsync(package, source, progress, ct);
    }

    private async Task InstallCoreAsync(LocalModelPackage package, string? source, Action<ModelTransferProgress>? progress,
        CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var target = Target(package);
            if (Directory.Exists(target) || File.Exists(target)) throw new IOException("Model directory occupied");
            var stage = Resolve("models/.install-" + Guid.NewGuid().ToString("N"));
            StoragePaths.CreatePrivateDirectory(stage);
            try
            {
                long completed = 0;
                var total = package.DownloadBytes;
                long lastReport = -1;
                void Report(long count)
                {
                    var current = completed + count;
                    if (current == lastReport || current != total && lastReport >= 0 && current - lastReport < 1024 * 1024) return;
                    lastReport = current;
                    progress?.Invoke(new(current, total, false));
                }

                if (source is not null && package == LocalModelPackage.Narration &&
                    Directory.Exists(PathSandbox.ResolveSafePath(source, "espeak-ng-data")))
                {
                    await KokoroBundle.ImportAsync(source, stage, ct).ConfigureAwait(false);
                }
                else
                {
                    foreach (var item in package.Files)
                    {
                        ct.ThrowIfCancellationRequested();
                        string path;
                        if (source is null)
                        {
                            path = Part(item);
                            StoragePaths.CreatePrivateDirectory(Path.GetDirectoryName(path)!);
                            await LocalModelDownload.FetchAsync(http, item, path, Report, ct).ConfigureAwait(false);
                        }
                        else
                        {
                            path = PathSandbox.ResolveSafePath(source, item.Name);
                            if (!File.Exists(path))
                                path = PathSandbox.ResolveSafePath(source, Path.GetFileName(item.Url.LocalPath));
                        }
                        if (!await MatchesAsync(path, item, ct).ConfigureAwait(false))
                        {
                            if (source is null) File.Delete(path);
                            throw new InvalidDataException("SHA-256");
                        }
                        if (package == LocalModelPackage.Narration)
                            await KokoroBundle.ExtractAsync(path, stage, ct).ConfigureAwait(false);
                        else
                            await CopyAsync(path, PathSandbox.ResolveSafePath(stage, item.Name), ct).ConfigureAwait(false);
                        Report(item.Size);
                        completed += item.Size;
                    }
                }

                progress?.Invoke(new(total, total, true));
                if (!await VerifyAsync(package, stage, ct).ConfigureAwait(false)) throw new InvalidDataException("SHA-256");
                var attribution = $"{package.Name}\n{package.License}\n{package.LicenseSource}\n" +
                    string.Join('\n', package.Files.Select(file => $"{file.Sha256}  {file.Url.AbsoluteUri}")) + "\n";
                await File.WriteAllTextAsync(Path.Combine(stage, "MODEL-NOTICE.txt"), attribution, ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();
                Directory.Move(stage, Target(package));
                // 提交后断点清理失败不能让界面误报安装失败，旧文件不会参与引擎发现。
                if (source is null)
                    foreach (var file in package.Files)
                        try { File.Delete(Part(file)); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            }
            finally
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
            }
        }
        finally { _gate.Release(); }
    }

    internal static async Task CopyAsync(string source, string target, CancellationToken ct)
    {
        await using var input = LocalFile.OpenRead(source);
        await using var output = StoragePaths.CreatePrivateFile(target);
        await input.CopyToAsync(output, ct).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }
}
