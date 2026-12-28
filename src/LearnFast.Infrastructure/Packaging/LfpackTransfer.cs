using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Serialization;

namespace LearnFast.Infrastructure.Packaging;

/// <summary>导入和导出使用完全相同的净荷上限，包含封闭清单本身。以实际复制的字节为准。</summary>
internal sealed class LfpackTransfer(int maxEntries, long maxSingleBytes, long maxTotalBytes)
{
    private int _count;
    private long _bytes;
    private readonly HashSet<string> _names = new(StringComparer.OrdinalIgnoreCase);

    public long Check(string path, long size)
    {
        if (size < 0 || maxSingleBytes < size || maxTotalBytes - _bytes < size ||
            (path == LfpackArchiveService.ManifestEntryName && size > LfpackArchiveService.DefaultMaxManifestBytes) ||
            _count >= maxEntries)
            throw new InvalidOperationException("课程包条目数或大小超过上限。可在分享时关闭附带资料和学习进度。");
        return size;
    }

    /// <summary>调用方提供声明长度，不允许用扩张流多写一个字节。原件导出时同时核对内容寻址摘要。</summary>
    public async Task<LfpackEntryPayload> CopyAsync(string path, Stream input, Stream output, long size, string? expectedSha, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Check(path, size);
        if (!_names.Add(path)) throw new InvalidOperationException($"课程包路径重复：{path}");
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            long total = 0;
            int count;
            while ((count = await input.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false)) != 0)
            {
                if (count > size - total) throw new InvalidOperationException($"课程包实际长度超过声明：{path}");
                hash.AppendData(buffer.AsSpan(0, count));
                await output.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
                total += count;
            }
            if (total != size) throw new InvalidOperationException($"课程包文件不完整：{path}");
            var sha = $"sha256:{Convert.ToHexStringLower(hash.GetHashAndReset())}";
            if (expectedSha is not null && !sha.Equals(expectedSha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"课程包文件校验和不一致：{path}");
            _count++;
            _bytes += total;
            return new(path, total, sha);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    public async Task<LfpackManifestPayload> ReadManifestAsync(ZipArchiveEntry entry, CancellationToken ct)
    {
        var length = Check(entry.FullName, entry.Length);
        await using var stream = entry.Open();
        using var data = new MemoryStream((int)length);
        await CopyAsync(entry.FullName, stream, data, length, null, ct).ConfigureAwait(false);
        return JsonSerializer.Deserialize(data.GetBuffer().AsSpan(0, (int)length), ContractsJsonContext.Default.LfpackManifestPayload)
            ?? throw new InvalidOperationException("课程包清单损坏。");
    }
}

/// <summary>每个文件写完即可释放输入缓冲区。所有内容写入后才由计算出的实际长度与摘要生成清单。</summary>
internal sealed class LfpackWriter(ZipArchive zip, LfpackTransfer transfer)
{
    public List<LfpackEntryPayload> Entries { get; } = [];

    public async Task AddAsync(string path, Stream input, string? sha, CancellationToken ct)
    {
        transfer.Check(path, input.Length);
        await using var output = zip.CreateEntry(path, CompressionLevel.Optimal).Open();
        var meta = await transfer.CopyAsync(path, input, output, input.Length, sha, ct).ConfigureAwait(false);
        if (path != LfpackArchiveService.ManifestEntryName) Entries.Add(meta);
    }

    public async Task AddBytesAsync(string path, byte[] data, CancellationToken ct)
    {
        using var stream = new MemoryStream(data, writable: false);
        await AddAsync(path, stream, null, ct).ConfigureAwait(false);
    }
}
