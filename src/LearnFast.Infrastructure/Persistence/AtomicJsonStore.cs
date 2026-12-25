using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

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
/// 1) 哈希基于去 BOM 并归一化换行（CRLF/CR → LF）后的 UTF-8 文本计算；
/// 2) 主文件损坏时回退读取 <c>.bak</c>，但不静默覆盖损坏原文件；
/// 3) 保存时强制校验磁盘现有文件（若存在）的 <c>schema_version</c> 与基线哈希。
/// </remarks>
public static class AtomicJsonStore
{
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> PathLocks = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static string ComputeNormalizedSha256(ReadOnlySpan<byte> rawBytes)
    {
        var text = Encoding.UTF8.GetString(rawBytes);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }

        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return $"sha256:{Convert.ToHexStringLower(hash)}";
    }

    public static async Task<AtomicReadResult<T>> ReadAsync<T>(
        string filePath,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken = default)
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

        // 同进程并发写同一路径（如做熟并行泳道写同一 topics/<topicId>.json）时须串行化，
        // 避免 File.Exists 判定均返回 false 后第二次 File.Move 因目标已存在而抛出 IOException。
        var fullPath = Path.GetFullPath(filePath);
        var pathGate = PathLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));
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

            var directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(value, typeInfo);
            var tmpPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
            var bakPath = filePath + ".bak";

            try
            {
                await using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, useAsync: true))
                {
                    await fs.WriteAsync(jsonBytes, cancellationToken).ConfigureAwait(false);
                    await fs.FlushAsync(cancellationToken).ConfigureAwait(false);
                    fs.Flush(flushToDisk: true);
                }

                if (File.Exists(filePath))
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

            return ComputeNormalizedSha256(jsonBytes);
        }
        finally
        {
            pathGate.Release();
        }
    }

    public static async Task AppendLineAsync<T>(
        string filePath,
        T entry,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken = default)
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

    private static async Task<AtomicReadResult<T>> TryReadSingleAsync<T>(
        string path,
        JsonTypeInfo<T> typeInfo,
        bool recoveredFromBackup,
        CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var hash = ComputeNormalizedSha256(bytes);
        var schemaVersion = TryPeekSchemaVersion(bytes);
        var value = JsonSerializer.Deserialize(bytes, typeInfo);
        return new AtomicReadResult<T>(value, recoveredFromBackup, hash, schemaVersion);
    }
}
