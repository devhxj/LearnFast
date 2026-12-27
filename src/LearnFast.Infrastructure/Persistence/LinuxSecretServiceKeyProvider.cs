using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>Linux 桌面通过 libsecret 读取独立配置目录的 AES 密钥。没有解锁钥匙串时拒绝写入敏感设置。</summary>
/// <remarks>首次写入时才创建密钥。跨进程锁避免两个新窗口同时创建不同密钥并覆盖对方的配置。</remarks>
[SupportedOSPlatform("linux")]
public sealed partial class LinuxSecretServiceKeyProvider(string configDirectory) : IMasterKeyProvider, IDisposable
{
    private const string Secret = "libsecret-1.so.0";
    private const string Glib = "libglib-2.0.so.0";
    private readonly string _profile = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(configDirectory))));
    private readonly Lock _sync = new();
    private byte[]? _key;

    public byte[] GetOrCreateMasterKey()
    {
        lock (_sync)
        {
            if (_key is not null) return _key;
            using var gate = new Mutex(false, "LearnFast-" + _profile);
            try
            {
                try { if (!gate.WaitOne(TimeSpan.FromSeconds(30))) throw new TimeoutException("Secret Service"); }
                catch (AbandonedMutexException) { /* 已取得锁，重新查询钥匙串确认上次写入是否完成。 */ }
                try { return _key = LoadOrCreate(); }
                finally { gate.ReleaseMutex(); }
            }
            catch (DllNotFoundException e) { throw new InvalidOperationException("libsecret-1-0", e); }
        }
    }

    private byte[] LoadOrCreate()
    {
        // 使用非可变参数的 v 版接口。哈希表借用 UTF-8 字符串，直到最后一次同步调用完成。
        var glib = NativeLibrary.Load(Glib);
        var attributes = g_hash_table_new(NativeLibrary.GetExport(glib, "g_str_hash"), NativeLibrary.GetExport(glib, "g_str_equal"));
        var name = Marshal.StringToCoTaskMemUTF8("profile");
        var profile = Marshal.StringToCoTaskMemUTF8(_profile);
        nint schema = 0;
        try
        {
            g_hash_table_insert(attributes, name, 0); // SECRET_SCHEMA_ATTRIBUTE_STRING
            schema = secret_schema_newv("io.github.devhxj.LearnFast", 0, attributes);
            if (schema == 0) throw new InvalidOperationException("Secret Service schema");
            g_hash_table_insert(attributes, name, profile);
            var value = secret_password_lookupv_sync(schema, attributes, 0, out var error);
            Check(error);
            if (value != 0)
            {
                try
                {
                    var key = Convert.FromBase64String(Marshal.PtrToStringUTF8(value)!);
                    if (key.Length != 32) throw new CryptographicException("Secret Service");
                    return key;
                }
                finally { secret_password_free(value); }
            }

            var created = RandomNumberGenerator.GetBytes(32);
            var saved = secret_password_storev_sync(schema, attributes, "default", "LearnFast",
                Convert.ToBase64String(created), 0, out error);
            Check(error);
            if (saved == 0) throw new InvalidOperationException("Secret Service");
            return created;
        }
        finally
        {
            if (schema != 0) secret_schema_unref(schema);
            g_hash_table_unref(attributes);
            Marshal.FreeCoTaskMem(profile);
            Marshal.FreeCoTaskMem(name);
            NativeLibrary.Free(glib);
        }
    }

    private static void Check(nint error)
    {
        if (error == 0) return;
        g_error_free(error);
        throw new InvalidOperationException("Secret Service");
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_key is not null) CryptographicOperations.ZeroMemory(_key);
            _key = null;
        }
    }

    [LibraryImport(Glib)] private static partial nint g_hash_table_new(nint hash, nint equal);
    [LibraryImport(Glib)] private static partial int g_hash_table_insert(nint table, nint name, nint value);
    [LibraryImport(Glib)] private static partial void g_hash_table_unref(nint table);
    [LibraryImport(Glib)] private static partial void g_error_free(nint error);
    [LibraryImport(Secret, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint secret_schema_newv(string name, int flags, nint attributes);
    [LibraryImport(Secret)] private static partial void secret_schema_unref(nint schema);
    [LibraryImport(Secret)] private static partial void secret_password_free(nint password);
    [LibraryImport(Secret)] private static partial nint secret_password_lookupv_sync(nint schema, nint attributes, nint cancel, out nint error);
    [LibraryImport(Secret, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int secret_password_storev_sync(nint schema, nint attributes, string collection,
        string label, string password, nint cancel, out nint error);
}
