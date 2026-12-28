using System.Diagnostics;
using System.Formats.Tar;
using System.Security.Cryptography;
using System.Text;
using LearnFast.Contracts.App;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.LocalModels;

/// <summary>从已验证的 Kokoro 归档或用户指定的离线目录提取语音进程实际读取的数据，不复制附带的脚本与工具。</summary>
/// <remarks>压缩包和落盘的运行文件各有固定摘要。后者是按相对路径排序的标准 sha256sum 清单的 SHA-256。</remarks>
internal static class KokoroBundle
{
    private const string RuntimeDigest = "0645d5595a56426cc49be65e80def09accfc774ff38a91debd3df545935dd697";
    private const string ArchivePrefix = "kokoro-int8-multi-lang-v1_1/";
    private const long MaxSize = 256L * 1024 * 1024;
    private const int MaxFiles = 512;

    private static bool IsRuntimeFile(string name) =>
        name is "model.int8.onnx" or "voices.bin" or "tokens.txt" or "LICENSE" ||
        NarrationProtocol.Lexicons.Contains(name) ||
        // 保留上游包附带的数据，确保旧版安装清单仍能校验。推理只读取上面列出的词典。
        name.StartsWith("espeak-ng-data/", StringComparison.Ordinal);

    private static IEnumerable<string> ListFiles(string root, string prefix = "")
    {
        var dir = prefix.Length == 0 ? root : PathSandbox.ResolveSafePath(root, prefix);
        foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos())
        {
            var name = prefix.Length == 0 ? entry.Name : prefix + "/" + entry.Name;
            if (name != "espeak-ng-data" && !IsRuntimeFile(name)) continue;
            if (entry.LinkTarget is not null || entry.Name.Contains('\\') || entry.Name.Any(char.IsControl))
                throw new InvalidDataException("Kokoro path");
            if (entry is FileInfo) yield return name;
            else
            {
                if (name.Count(c => c == '/') > 12) throw new InvalidDataException("Kokoro depth");
                foreach (var file in ListFiles(root, name)) yield return file;
            }
        }
    }

    internal static async Task<bool> VerifyAsync(string root, CancellationToken ct)
    {
        var files = ListFiles(root).Take(MaxFiles + 1).Order(StringComparer.Ordinal).ToArray();
        if (files.Length is 0 or > MaxFiles) return false;
        long total = 0;
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var file in files)
        {
            ct.ThrowIfCancellationRequested();
            await using var stream = LocalFile.OpenRead(PathSandbox.ResolveSafePath(root, file));
            if ((total += stream.Length) > MaxSize) return false;
            var hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false));
            digest.AppendData(Encoding.UTF8.GetBytes($"{hash}  {file}\n"));
        }
        return Convert.ToHexStringLower(digest.GetHashAndReset()) == RuntimeDigest;
    }

    internal static async Task ImportAsync(string root, string stage, CancellationToken ct)
    {
        if (!await VerifyAsync(root, ct).ConfigureAwait(false)) throw new InvalidDataException("Kokoro SHA-256");
        foreach (var file in ListFiles(root))
        {
            var path = PathSandbox.ResolveSafePath(stage, file);
            StoragePaths.CreatePrivateDirectory(Path.GetDirectoryName(path)!);
            await LocalModelInstaller.CopyAsync(PathSandbox.ResolveSafePath(root, file), path, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Ubuntu 的 bzip2 仅解压字节流，所有路径、类型、文件大小与目录写入均由托管宿主控制。</summary>
    internal static async Task ExtractAsync(string archive, string stage, CancellationToken ct)
    {
        const string decoder = "/usr/bin/bzip2";
        if (!OperatingSystem.IsLinux() || !File.Exists(decoder)) throw new PlatformNotSupportedException(decoder);
        var info = new ProcessStartInfo(decoder)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-dc", "--", archive }
        };
        info.Environment.Remove("BZIP2");
        info.Environment.Remove("BZIP");
        using var child = Process.Start(info) ?? throw new IOException(decoder);
        using var registration = ct.Register(() => Stop(child));
        try
        {
            var output = child.StandardOutput.BaseStream;
            using var tar = new TarReader(output, leaveOpen: true);
            var files = 0;
            long total = 0;
            while (await tar.GetNextEntryAsync(false, ct).ConfigureAwait(false) is { } item)
            {
                if (item.EntryType == TarEntryType.Directory) continue;
                if (item.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) ||
                    !item.Name.StartsWith(ArchivePrefix, StringComparison.Ordinal) ||
                    item.Name.Contains('\\') || item.Name.Any(char.IsControl) || ++files > MaxFiles ||
                    item.Length > MaxSize - total) throw new InvalidDataException("Kokoro archive");
                total += item.Length;
                var name = item.Name[ArchivePrefix.Length..];
                if (!IsRuntimeFile(name)) continue;
                var path = PathSandbox.ResolveSafePath(stage, name);
                StoragePaths.CreatePrivateDirectory(Path.GetDirectoryName(path)!);
                await using var file = StoragePaths.CreatePrivateFile(path);
                if (item.DataStream is { } content) await content.CopyToAsync(file, ct).ConfigureAwait(false);
                file.Flush(flushToDisk: true);
            }
            // tar 的结束标志后可能还有填充块。读到 EOF 才能等待解压进程退出，否则写管道可能阻塞。
            await output.CopyToAsync(Stream.Null, ct).ConfigureAwait(false);
            await child.WaitForExitAsync(ct).ConfigureAwait(false);
            if (child.ExitCode != 0) throw new InvalidDataException(decoder);
        }
        finally { Stop(child); }
    }

    private static void Stop(Process child)
    {
        try { if (!child.HasExited) child.Kill(); }
        catch (InvalidOperationException) { /* 进程自然退出与取消同时发生。 */ }
    }
}
