using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace LearnFast.App.Platform;

/// <summary>在 AwAUI 创建 Linux 平台前配置软件帧的提交方式，并判断是否需要主动使用软件绘制。</summary>
[SupportedOSPlatform("linux")]
internal static partial class LinuxRendering
{
    private const string Xlib = "libX11.so.6";

    public static bool Configure(bool softwareRequested)
    {
        // AwAUI.X11 0.3.27–0.3.28 连续重绘时，MIT-SHM 单缓冲可能在服务端取帧时已被下一帧清空，
        // 导致只显示部分扫描行。让 XPutImage 复制已完成的帧，包括 GNOME 下的 XWayland 和 GPU 降级。
        // 仅影响本进程的 X11 软件呈现，不改 Wayland 或 EGL。上游修复后用连续取帧测试复核再移除。
        if (Environment.GetEnvironmentVariable("AWAUI_X11_SHM") is null)
            Environment.SetEnvironmentVariable("AWAUI_X11_SHM", "0");

        return softwareRequested || string.Equals(Environment.GetEnvironmentVariable("AWAUI_RENDERER"),
            "software", StringComparison.OrdinalIgnoreCase) || RequiresSoftware();
    }

    private static bool RequiresSoftware()
    {
        // Xvfb 等会话可能宣告 GLX，却要用 CPU 编译和运行着色器。原生 Wayland 不依赖 DRI3。
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY"))
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_SOCKET"))
            || string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) return false;

        try
        {
            // XInitThreads 必须先于首次 Xlib 调用。探测连接仅在此处使用，与之后的窗口连接独立。
            if (XInitThreads() == 0) return false;
            var display = XOpenDisplay(0);
            if (display == 0) return false;
            try { return XQueryExtension(display, "DRI3", out _, out _, out _) == 0; }
            finally { XCloseDisplay(display); }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            // 未装 Xlib 的平台交由 AwAUI 选择可用后端。
            return false;
        }
    }

    [LibraryImport(Xlib)]
    private static partial int XInitThreads();

    [LibraryImport(Xlib)]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport(Xlib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int XQueryExtension(nint display, string name, out int opcode, out int firstEvent, out int firstError);

    [LibraryImport(Xlib)]
    private static partial int XCloseDisplay(nint display);
}
