using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using LearnFast.Core.Abstractions;

namespace LearnFast.App.Platform;

/// <summary>
/// Windows 原生文件打开/保存对话框实现（纯 <c>comdlg32.dll</c> P/Invoke，零新增包、无 <c>unsafe</c>、NativeAOT 零告警）。
/// </summary>
/// <remarks>
/// 使用原始 <c>OPENFILENAMEW</c> 内存布局（x64 152 字节 / x86 88 字节）配合单 <see cref="nint"/> 参数的
/// <c>ExactSpelling</c> <see cref="DllImportAttribute"/>（不触及结构体/字符串运行时封送，免开 <c>/unsafe</c>），
/// 避免 NativeAOT 裁剪或动态代码告警；非 Windows 平台安全返回 <see langword="null"/>。
/// </remarks>
public sealed class WindowsPlatformFileDialogService : IPlatformFileDialogService
{
    private const int MaxPathChars = 4096;
    private const int OfnOverwritePrompt = 0x00000002;
    private const int OfnPathMustExist = 0x00000800;
    private const int OfnFileMustExist = 0x00001000;
    private const int OfnNoChangeDir = 0x00000008;
    private const int OfnExplorer = 0x00080000;

    public Task<string?> PickOpenFileAsync(
        string title,
        IReadOnlyList<string> allowedExtensions,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() || cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult<string?>(null);
        }

        var filter = BuildOpenFilter(allowedExtensions);
        var defaultExt = NormalizeExtension(allowedExtensions.FirstOrDefault());
        var selected = ShowDialogWindows(isSave: false, title, defaultFileName: string.Empty, filter, defaultExt,
            OfnExplorer | OfnFileMustExist | OfnPathMustExist | OfnNoChangeDir);
        return Task.FromResult(selected);
    }

    public Task<string?> PickSaveFileAsync(
        string title,
        string defaultFileName,
        string extension,
        CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsWindows() || cancellationToken.IsCancellationRequested)
        {
            return Task.FromResult<string?>(null);
        }

        var defaultExt = NormalizeExtension(extension);
        var filter = BuildOpenFilter(string.IsNullOrEmpty(defaultExt) ? [] : [defaultExt]);
        var selected = ShowDialogWindows(isSave: true, title, defaultFileName ?? string.Empty, filter, defaultExt,
            OfnExplorer | OfnOverwritePrompt | OfnPathMustExist | OfnNoChangeDir);
        return Task.FromResult(selected);
    }

    /// <summary>生成 Win32 <c>OPENFILENAMEW.lpstrFilter</c> 双 NUL 结尾过滤器字符串。</summary>
    public static string BuildOpenFilter(IReadOnlyList<string> allowedExtensions)
    {
        var normalized = allowedExtensions
            .Select(NormalizeExtension)
            .Where(e => e.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        if (normalized.Count > 0)
        {
            var pattern = string.Join(';', normalized.Select(e => $"*.{e}"));
            sb.Append($"Supported Files ({pattern})\0{pattern}\0");
        }

        sb.Append("All Files (*.*)\0*.*\0\0");
        return sb.ToString();
    }

    private static string NormalizeExtension(string? ext) =>
        string.IsNullOrWhiteSpace(ext) ? string.Empty : ext.Trim().TrimStart('.', '*').ToLowerInvariant();

    [SupportedOSPlatform("windows")]
    private static string? ShowDialogWindows(
        bool isSave,
        string title,
        string defaultFileName,
        string filter,
        string defaultExt,
        int flags)
    {
        var structSize = nint.Size == 8 ? 152 : 88;
        var ofn = Marshal.AllocHGlobal(structSize);
        var fileBuf = Marshal.AllocHGlobal(MaxPathChars * 2);
        var filterPtr = nint.Zero;
        var titlePtr = nint.Zero;
        var defExtPtr = nint.Zero;

        try
        {
            for (var i = 0; i < structSize; i++) Marshal.WriteByte(ofn, i, 0);
            for (var i = 0; i < MaxPathChars * 2; i++) Marshal.WriteByte(fileBuf, i, 0);

            if (!string.IsNullOrEmpty(defaultFileName))
            {
                var chars = defaultFileName.ToCharArray();
                var copyLen = Math.Min(chars.Length, MaxPathChars - 1);
                Marshal.Copy(chars, 0, fileBuf, copyLen);
            }

            filterPtr = AllocateUtf16WithEmbeddedNulls(filter);
            titlePtr = Marshal.StringToHGlobalUni(title ?? string.Empty);
            defExtPtr = string.IsNullOrEmpty(defaultExt) ? nint.Zero : Marshal.StringToHGlobalUni(defaultExt);

            if (nint.Size == 8)
            {
                Marshal.WriteInt32(ofn, 0, structSize);
                Marshal.WriteIntPtr(ofn, 24, filterPtr);
                Marshal.WriteInt32(ofn, 44, 1); // nFilterIndex
                Marshal.WriteIntPtr(ofn, 48, fileBuf);
                Marshal.WriteInt32(ofn, 56, MaxPathChars);
                Marshal.WriteIntPtr(ofn, 88, titlePtr);
                Marshal.WriteInt32(ofn, 96, flags);
                Marshal.WriteIntPtr(ofn, 104, defExtPtr);
            }
            else
            {
                Marshal.WriteInt32(ofn, 0, structSize);
                Marshal.WriteIntPtr(ofn, 12, filterPtr);
                Marshal.WriteInt32(ofn, 24, 1);
                Marshal.WriteIntPtr(ofn, 28, fileBuf);
                Marshal.WriteInt32(ofn, 32, MaxPathChars);
                Marshal.WriteIntPtr(ofn, 48, titlePtr);
                Marshal.WriteInt32(ofn, 52, flags);
                Marshal.WriteIntPtr(ofn, 60, defExtPtr);
            }

            var ok = isSave ? GetSaveFileNameW(ofn) : GetOpenFileNameW(ofn);
            return ok != 0 ? Marshal.PtrToStringUni(fileBuf) : null;
        }
        finally
        {
            if (defExtPtr != nint.Zero) Marshal.FreeHGlobal(defExtPtr);
            if (titlePtr != nint.Zero) Marshal.FreeHGlobal(titlePtr);
            if (filterPtr != nint.Zero) Marshal.FreeHGlobal(filterPtr);
            Marshal.FreeHGlobal(fileBuf);
            Marshal.FreeHGlobal(ofn);
        }
    }

    private static nint AllocateUtf16WithEmbeddedNulls(string value)
    {
        var bytes = Encoding.Unicode.GetBytes(value);
        var ptr = Marshal.AllocHGlobal(bytes.Length + 2);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        Marshal.WriteInt16(ptr, bytes.Length, 0);
        return ptr;
    }

    [SupportedOSPlatform("windows")]
    [DllImport("comdlg32.dll", EntryPoint = "GetOpenFileNameW", SetLastError = true, ExactSpelling = true)]
    private static extern int GetOpenFileNameW(nint lpofn);

    [SupportedOSPlatform("windows")]
    [DllImport("comdlg32.dll", EntryPoint = "GetSaveFileNameW", SetLastError = true, ExactSpelling = true)]
    private static extern int GetSaveFileNameW(nint lpofn);
}
