using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>主密钥保护抽象：由操作系统凭据库（DPAPI / Keychain / Secret Service）保护 32 字节主密钥。</summary>
public interface IMasterKeyProvider
{
    byte[] GetOrCreateMasterKey();
}

/// <summary>
/// 敏感配置文件（<c>*.enc</c>）认证加密存储。
/// 文件格式：<c>"LFEC"(4) | schema_version(1) | nonce(12) | tag(16) | ciphertext(N)</c>（AES-256-GCM）。
/// </summary>
public sealed class EncryptedConfigStore
{
    private static readonly byte[] Magic = "LFEC"u8.ToArray();
    private const byte FormatVersion = 1;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int HeaderSize = 4 + 1 + NonceSize + TagSize;

    private readonly IMasterKeyProvider _keyProvider;

    public EncryptedConfigStore(IMasterKeyProvider keyProvider)
    {
        ArgumentNullException.ThrowIfNull(keyProvider);
        _keyProvider = keyProvider;
    }

    public async Task SaveEncryptedAsync(string filePath, ReadOnlyMemory<byte> plaintext, CancellationToken cancellationToken = default)
    {
        var key = _keyProvider.GetOrCreateMasterKey();
        if (key.Length != 32)
        {
            throw new InvalidOperationException("主密钥长度必须为 32 字节（AES-256）。");
        }

        var nonce = new byte[NonceSize];
        RandomNumberGenerator.Fill(nonce);
        var tag = new byte[TagSize];
        var ciphertext = new byte[plaintext.Length];

        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Encrypt(nonce, plaintext.Span, ciphertext, tag, associatedData: Magic);
        }

        var output = new byte[HeaderSize + ciphertext.Length];
        Magic.CopyTo(output, 0);
        output[4] = FormatVersion;
        nonce.CopyTo(output, 5);
        tag.CopyTo(output, 5 + NonceSize);
        ciphertext.CopyTo(output, HeaderSize);

        await AtomicJsonStore.WriteBytesAtomicAsync(filePath, output, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    public async Task<byte[]?> LoadDecryptedAsync(string filePath, CancellationToken cancellationToken = default)
    {
        var pathGate = AtomicJsonStore.GetPathGate(filePath);
        await pathGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(filePath))
            {
                var bakOnly = filePath + ".bak";
                if (File.Exists(bakOnly))
                {
                    return await LoadDecryptedSingleAsync(bakOnly, cancellationToken).ConfigureAwait(false);
                }

                return null;
            }

            try
            {
                return await LoadDecryptedSingleAsync(filePath, cancellationToken).ConfigureAwait(false);
            }
            catch (CryptographicException)
            {
                var bakPath = filePath + ".bak";
                if (File.Exists(bakPath))
                {
                    return await LoadDecryptedSingleAsync(bakPath, cancellationToken).ConfigureAwait(false);
                }

                throw;
            }
        }
        finally
        {
            pathGate.Release();
        }
    }

    private async Task<byte[]> LoadDecryptedSingleAsync(string path, CancellationToken cancellationToken)
    {
        var data = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        if (data.Length < HeaderSize || !data.AsSpan(0, 4).SequenceEqual(Magic))
        {
            throw new CryptographicException("加密配置文件魔数头或长度无效。");
        }

        var version = data[4];
        if (version > FormatVersion)
        {
            throw new SchemaVersionMismatchException(path, version, FormatVersion);
        }

        var key = _keyProvider.GetOrCreateMasterKey();
        if (key.Length != 32)
        {
            throw new InvalidOperationException("主密钥长度必须为 32 字节（AES-256）。");
        }

        var nonce = data.AsSpan(5, NonceSize);
        var tag = data.AsSpan(5 + NonceSize, TagSize);
        var ciphertext = data.AsSpan(HeaderSize);
        var plaintext = new byte[ciphertext.Length];

        using (var aes = new AesGcm(key, TagSize))
        {
            aes.Decrypt(nonce, ciphertext, tag, plaintext, associatedData: Magic);
        }

        return plaintext;
    }
}

/// <summary>纯内存主密钥提供器，仅用于单元测试与无钥匙串环境验证。</summary>
public sealed class InMemoryMasterKeyProvider : IMasterKeyProvider
{
    private readonly byte[] _key;

    public InMemoryMasterKeyProvider(byte[]? key = null)
    {
        if (key is not null)
        {
            if (key.Length != 32)
            {
                throw new ArgumentException("主密钥必须为 32 字节。", nameof(key));
            }

            _key = [.. key];
        }
        else
        {
            _key = new byte[32];
            RandomNumberGenerator.Fill(_key);
        }
    }

    public byte[] GetOrCreateMasterKey() => _key;
}

/// <summary>
/// Windows 当前用户 DPAPI 主密钥提供器（纯 P/Invoke <c>LibraryImport</c>，零新增 NuGet 包、NativeAOT 安全）。
/// </summary>
[SupportedOSPlatform("windows")]
public sealed partial class WindowsDpapiMasterKeyProvider : IMasterKeyProvider, IDisposable
{
    private readonly string _protectedKeyFilePath;
    private readonly Lock _sync = new();
    private byte[]? _cachedKey;

    public WindowsDpapiMasterKeyProvider(string protectedKeyFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(protectedKeyFilePath);
        _protectedKeyFilePath = protectedKeyFilePath;
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_cachedKey is not null)
            {
                CryptographicOperations.ZeroMemory(_cachedKey);
                _cachedKey = null;
            }
        }
    }

    public byte[] GetOrCreateMasterKey()
    {
        lock (_sync)
        {
            if (_cachedKey is not null)
            {
                return _cachedKey;
            }

            if (File.Exists(_protectedKeyFilePath))
            {
                var blob = File.ReadAllBytes(_protectedKeyFilePath);
                _cachedKey = Unprotect(blob);
                return _cachedKey;
            }

            var key = new byte[32];
            RandomNumberGenerator.Fill(key);
            var protectedBytes = Protect(key);

            var dir = Path.GetDirectoryName(_protectedKeyFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmpPath = $"{_protectedKeyFilePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var stream = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(protectedBytes);
                    stream.Flush(flushToDisk: true);
                }

                // 若并发进程抢先写入，使用 Move overwrite=false 保留已有主密钥，避免覆盖已加密文件依赖的密钥。
                File.Move(tmpPath, _protectedKeyFilePath, overwrite: false);
                _cachedKey = key;
            }
            catch (IOException) when (File.Exists(_protectedKeyFilePath))
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }

                CryptographicOperations.ZeroMemory(key);
                var existingBlob = File.ReadAllBytes(_protectedKeyFilePath);
                _cachedKey = Unprotect(existingBlob);
            }
            catch
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }

                CryptographicOperations.ZeroMemory(key);
                throw;
            }

            return _cachedKey;
        }
    }

    private static byte[] Protect(byte[] plaintext)
    {
        var inputPtr = Marshal.AllocHGlobal(plaintext.Length);
        try
        {
            Marshal.Copy(plaintext, 0, inputPtr, plaintext.Length);
            var inBlob = new DataBlob { Size = plaintext.Length, Data = inputPtr };
            if (!CryptProtectData(ref inBlob, "LearnFastMasterKey", IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x01, out var outBlob))
            {
                throw new CryptographicException($"DPAPI CryptProtectData 失败: {Marshal.GetLastPInvokeError()}");
            }

            try
            {
                var result = new byte[outBlob.Size];
                Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                return result;
            }
            finally
            {
                LocalFree(outBlob.Data);
            }
        }
        finally
        {
            unsafe
            {
                CryptographicOperations.ZeroMemory(new Span<byte>((void*)inputPtr, plaintext.Length));
            }
            Marshal.FreeHGlobal(inputPtr);
        }
    }

    private static byte[] Unprotect(byte[] protectedBytes)
    {
        var inputPtr = Marshal.AllocHGlobal(protectedBytes.Length);
        try
        {
            Marshal.Copy(protectedBytes, 0, inputPtr, protectedBytes.Length);
            var inBlob = new DataBlob { Size = protectedBytes.Length, Data = inputPtr };
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0x01, out var outBlob))
            {
                throw new CryptographicException($"DPAPI CryptUnprotectData 失败: {Marshal.GetLastPInvokeError()}");
            }

            try
            {
                var result = new byte[outBlob.Size];
                Marshal.Copy(outBlob.Data, result, 0, outBlob.Size);
                return result;
            }
            finally
            {
                unsafe
                {
                    CryptographicOperations.ZeroMemory(new Span<byte>((void*)outBlob.Data, outBlob.Size));
                }
                LocalFree(outBlob.Data);
            }
        }
        finally
        {
            Marshal.FreeHGlobal(inputPtr);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int Size;
        public IntPtr Data;
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(
        ref DataBlob dataIn,
        string dataDescription,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(
        ref DataBlob dataIn,
        IntPtr dataDescription,
        IntPtr optionalEntropy,
        IntPtr reserved,
        IntPtr promptStruct,
        int flags,
        out DataBlob dataOut);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr handle);
}
