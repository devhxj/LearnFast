using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.Unicode;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>读到高于当前程序支持的 <c>schema_version</c> 时拒绝写入抛出此异常。</summary>
public sealed class SchemaVersionMismatchException(string path, int actualVersion, int maxSupportedVersion)
    : InvalidOperationException($"文件 {path} 的 schema_version={actualVersion} 高于当前程序支持版本 {maxSupportedVersion}，已拒绝保存以防丢失新字段。")
{
    public string FilePath { get; } = path;
    public int ActualVersion { get; } = actualVersion;
    public int MaxSupportedVersion { get; } = maxSupportedVersion;
}

/// <summary>写入前基线哈希不匹配（并发修改冲突）时抛出此异常。</summary>
public sealed class BaselineHashMismatchException(string path, string expectedHash, string actualHash)
    : InvalidOperationException($"文件 {path} 已被外部修改（期望基线 {expectedHash}，实际 {actualHash}），已拒绝覆盖。")
{
    public string FilePath { get; } = path;
    public string ExpectedHash { get; } = expectedHash;
    public string ActualHash { get; } = actualHash;
}

/// <summary>带来源标记的读取结果（指示是否从 <c>.bak</c> 副本回退恢复）。</summary>
public sealed record AtomicReadResult<T>(T? Value, bool RecoveredFromBackup, string? ContentHash, int? ObservedSchemaVersion);

/// <summary>
/// 确定性原子 JSON 持久化工具：临时文件刷盘 → 保留上一份 <c>.bak</c> → 原子替换。
/// </summary>
/// <remarks>
/// 遵循工程约定：
/// 1) 哈希基于去 BOM 并归一化换行（CRLF/CR → LF）后的 UTF-8 文本计算，对无 <c>\r</c> 的合法 UTF-8 走零分配快路径；
/// 2) 主文件损坏时回退读取 <c>.bak</c>，但不静默覆盖损坏原文件；
/// 3) 保存时强制校验磁盘现有文件（若存在）的 <c>schema_version</c> 与基线哈希；
/// 4) 使用固定条带信号量池按路径串行化同路径读/写/追加，消除无界锁字典泄漏与 Windows 共享冲突。
/// </remarks>
public static class AtomicJsonStore
{
    private const int LockStripeCount = 128;
    private static readonly SemaphoreSlim[] LockStripes = CreateLockStripes();

    private static SemaphoreSlim[] CreateLockStripes()
    {
        var arr = new SemaphoreSlim[LockStripeCount];
        for (var i = 0; i < arr.Length; i++)
        {
            arr[i] = new SemaphoreSlim(1, 1);
        }

        return arr;
    }

    internal static SemaphoreSlim GetPathGate(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var stripe = (comparer.GetHashCode(fullPath) & 0x7FFF_FFFF) % LockStripeCount;
        return LockStripes[stripe];
    }

    /// <summary>仅在目标不存在时原子发布新配置。跨进程的竞争由同卷、不覆盖的 File.Move 裁决。</summary>
    internal static async Task CreateAsync<T>(string path, T value, JsonTypeInfo<T> typeInfo, CancellationToken ct)
    {
        var gate = GetPathGate(path);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await WriteBytesAtomicLockedAsync(path, JsonSerializer.SerializeToUtf8Bytes(value, typeInfo), ct,
                createOnly: true).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public static string ComputeNormalizedSha256(ReadOnlySpan<byte> rawBytes)
    {
        // 快路径：绝大多数磁盘 JSON 为合法 UTF-8 且不含 CR ('\r')，剥离可选 UTF-8 BOM 后直接原地计算 SHA-256（零堆分配）。
        var span = rawBytes;
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            span = span[3..];
        }

        if (span.IndexOf((byte)'\r') < 0 && Utf8.IsValid(span))
        {
            Span<byte> fastHash = stackalloc byte[32];
            SHA256.HashData(span, fastHash);
            return $"sha256:{Convert.ToHexStringLower(fastHash)}";
        }

        var text = Encoding.UTF8.GetString(rawBytes);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        Span<byte> hash = stackalloc byte[32];
        SHA256.HashData(Encoding.UTF8.GetBytes(normalized), hash);
        return $"sha256:{Convert.ToHexStringLower(hash)}";
    }

    public static async Task<AtomicReadResult<T>> ReadAsync<T>(
        string filePath,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken = default)
    {
        var pathGate = GetPathGate(filePath);
        await pathGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(filePath))
            {
                var bakOnly = filePath + ".bak";
                if (File.Exists(bakOnly))
                {
                    return await TryReadSingleAsync(bakOnly, typeInfo, recoveredFromBackup: true, cancellationToken).ConfigureAwait(false);
                }

                return new AtomicReadResult<T>(default, false, null, null);
            }

            try
            {
                return await TryReadSingleAsync(filePath, typeInfo, recoveredFromBackup: false, cancellationToken).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                var bakPath = filePath + ".bak";
                if (File.Exists(bakPath))
                {
                    // 主文件已损坏：仅回退读 .bak，不删除或覆盖损坏的主文件以便诊断。
                    return await TryReadSingleAsync(bakPath, typeInfo, recoveredFromBackup: true, cancellationToken).ConfigureAwait(false);
                }

                throw;
            }
        }
        finally
        {
            pathGate.Release();
        }
    }

    public static async Task<string> WriteAsync<T>(
        string filePath,
        T value,
        JsonTypeInfo<T> typeInfo,
        int maxSupportedSchemaVersion,
        int payloadSchemaVersion,
        string? expectedBaselineHash = null,
        CancellationToken cancellationToken = default)
    {
        if (payloadSchemaVersion > maxSupportedSchemaVersion)
        {
            throw new SchemaVersionMismatchException(filePath, payloadSchemaVersion, maxSupportedSchemaVersion);
        }

        var pathGate = GetPathGate(filePath);
        await pathGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(filePath))
            {
                var existingBytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
                var existingSchema = TryPeekSchemaVersion(existingBytes);
                if (existingSchema is { } onDiskVersion && onDiskVersion > maxSupportedSchemaVersion)
                {
                    throw new SchemaVersionMismatchException(filePath, onDiskVersion, maxSupportedSchemaVersion);
                }

                if (expectedBaselineHash is not null)
                {
                    var actualHash = ComputeNormalizedSha256(existingBytes);
                    if (!string.Equals(actualHash, expectedBaselineHash, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new BaselineHashMismatchException(filePath, expectedBaselineHash, actualHash);
                    }
                }
            }
            else if (expectedBaselineHash is not null)
            {
                throw new BaselineHashMismatchException(filePath, expectedBaselineHash, "<missing>");
            }

            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
            await WriteBytesAtomicLockedAsync(filePath, jsonBytes, cancellationToken).ConfigureAwait(false);
            return ComputeNormalizedSha256(jsonBytes);
        }
        finally
        {
            pathGate.Release();
        }
    }

    /// <summary>带路径锁、刷盘与 <c>.bak</c> 原子替换的原始字节落盘（供改课撤销事务与加密配置共用）。</summary>
    internal static async Task WriteBytesAtomicAsync(
        string filePath,
        ReadOnlyMemory<byte> bytes,
        int? maxSupportedSchemaVersion = null,
        CancellationToken cancellationToken = default)
    {
        var pathGate = GetPathGate(filePath);
        await pathGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (maxSupportedSchemaVersion is { } maxVer && File.Exists(filePath))
            {
                var existingBytes = await File.ReadAllBytesAsync(filePath, cancellationToken).ConfigureAwait(false);
                var existingSchema = TryPeekSchemaVersion(existingBytes);
                if (existingSchema is { } onDiskVersion && onDiskVersion > maxVer)
                {
                    throw new SchemaVersionMismatchException(filePath, onDiskVersion, maxVer);
                }
            }

            await WriteBytesAtomicLockedAsync(filePath, bytes, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            pathGate.Release();
        }
    }

    private static async Task WriteBytesAtomicLockedAsync(
        string filePath,
        ReadOnlyMemory<byte> bytes,
        CancellationToken cancellationToken,
        bool createOnly = false)
    {
        var directory = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var tmpPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        var bakPath = filePath + ".bak";
        RejectLink(bakPath);

        try
        {
            await using (var fs = StoragePaths.CreatePrivateFile(tmpPath))
            {
                await fs.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
                fs.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!createOnly && File.Exists(filePath))
            {
                File.Replace(tmpPath, filePath, bakPath, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tmpPath, filePath);
            }
        }
        catch
        {
            if (File.Exists(tmpPath))
            {
                try
                {
                    File.Delete(tmpPath);
                }
                catch
                {
                    // 清理临时文件失败不掩盖原始异常。
                }
            }

            throw;
        }
    }

    public static async Task AppendLineAsync<T>(
        string filePath,
        T entry,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken = default)
    {
        var pathGate = GetPathGate(filePath);
        await pathGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var line = JsonSerializer.Serialize(entry, typeInfo) + "\n";
            var bytes = Encoding.UTF8.GetBytes(line);
            await using var fs = new FileStream(filePath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, useAsync: true);
            await fs.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            pathGate.Release();
        }
    }

    public static int? TryPeekSchemaVersion(ReadOnlySpan<byte> jsonBytes)
    {
        try
        {
            var reader = new Utf8JsonReader(jsonBytes, new JsonReaderOptions
            {
                CommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true
            });

            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    break;
                }

                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    var isSchema = reader.ValueTextEquals("schema_version"u8);
                    reader.Read();
                    if (isSchema && reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var version))
                    {
                        return version;
                    }

                    reader.Skip();
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // 调用方已校验主文件的目录链。由存储层派生的 .bak 也不得指向课程目录之外的文件。
    private static void RejectLink(string path)
    {
        if (new FileInfo(path).LinkTarget is not null)
            throw new InvalidDataException("不能通过链接读取或覆盖存储文件。");
    }

    private static async Task<AtomicReadResult<T>> TryReadSingleAsync<T>(
        string path,
        JsonTypeInfo<T> typeInfo,
        bool recoveredFromBackup,
        CancellationToken cancellationToken)
    {
        RejectLink(path);
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var hash = ComputeNormalizedSha256(bytes);
        var schemaVersion = TryPeekSchemaVersion(bytes);
        var value = JsonSerializer.Deserialize(bytes, typeInfo);
        return new AtomicReadResult<T>(value, recoveredFromBackup, hash, schemaVersion);
    }
}
