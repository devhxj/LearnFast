using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>安装、备份与迁移只读取普通文件。Linux 的 File.Exists 也会接受 FIFO，直接打开可能永远等不到写端。</summary>
/// <remarks>statx 是 Linux 的固定 256 字节 ABI。路径检查用于枚举，实际读取还在已打开的句柄上复核类型。</remarks>
internal static partial class LocalFile
{
    private const int AtCurrentDirectory = -100;
    private const int AtSymlinkNoFollow = 0x100;
    private const int AtEmptyPath = 0x1000;
    private const uint StatType = 1;
    private const uint StatInode = 0x100;
    private const uint StatChangeTime = 0x80;
    private const ushort TypeMask = 0xf000;
    private const ushort Regular = 0x8000;
    private const int NonBlocking = 0x800;
    private const int NoFollow = 0x20000;
    private const int CloseOnExec = 0x80000;

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Statx
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(96)] public long Changed;
        [FieldOffset(104)] public uint Nanoseconds;
        [FieldOffset(136)] public uint Major;
        [FieldOffset(140)] public uint Minor;
    }

    [LibraryImport("libc", EntryPoint = "statx", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial int GetStatus(int fd, string path, int flags, uint fields, out Statx status);

    [LibraryImport("libc", EntryPoint = "open", StringMarshalling = StringMarshalling.Utf8, SetLastError = true)]
    private static partial SafeFileHandle Open(string path, int flags);

    /// <summary>设备、文件编号与元数据变动时间。失败清理前再对比，避免误删外部替换的同名文件。</summary>
    internal readonly record struct Identity(uint Major, uint Minor, ulong Inode, long Changed, uint Nanoseconds);

    internal static bool TryIdentify(string path, out Identity identity)
    {
        identity = default;
        if (!OperatingSystem.IsLinux())
        {
            var file = new FileInfo(path);
            if (!file.Exists || (file.Attributes & (FileAttributes.Device | FileAttributes.ReparsePoint)) != 0) return false;
            identity = new(0, 0, (ulong)file.CreationTimeUtc.Ticks, file.LastWriteTimeUtc.Ticks, 0);
            return true;
        }
        if (GetStatus(AtCurrentDirectory, path, AtSymlinkNoFollow, StatType | StatInode | StatChangeTime, out var s) != 0 ||
            !IsRegular(s)) return false;
        identity = new(s.Major, s.Minor, s.Inode, s.Changed, s.Nanoseconds);
        return true;
    }

    internal static bool IsRegular(string path) => TryIdentify(path, out _);
    private static bool IsRegular(Statx s) => (s.Mask & StatType) != 0 && (s.Mode & TypeMask) == Regular;

    internal static FileStream OpenRead(string path)
    {
        if (!IsRegular(path)) throw new InvalidDataException("需要可读取的普通文件。");
        if (!OperatingSystem.IsLinux()) return File.OpenRead(path);

        // 以 O_RDONLY 打开，禁止跟随末段链接。持有句柄期间用 AT_EMPTY_PATH 查询同一个文件。
        var handle = Open(path, NonBlocking | NoFollow | CloseOnExec);
        try
        {
            if (handle.IsInvalid || GetStatus(handle.DangerousGetHandle().ToInt32(), "", AtEmptyPath, StatType, out var s) != 0 ||
                !IsRegular(s)) throw new IOException("文件类型或权限已变更。");
            return new FileStream(handle, FileAccess.Read, 65536, isAsync: false);
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }
}
