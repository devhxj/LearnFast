using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: DisableRuntimeMarshalling]

/// <summary>在没有窗口管理器的 Xvfb 中向被测窗口发出标准关闭请求，让应用自行释放目录锁并退出。</summary>
internal static partial class X11Close
{
    private const string Xlib = "libX11.so.6";

    public static void Request(nuint window)
    {
        if (!OperatingSystem.IsLinux() || !Environment.Is64BitProcess) throw new PlatformNotSupportedException();
        var display = XOpenDisplay(0);
        if (display == 0) throw new IOException("XOpenDisplay");
        try
        {
            // XDestroyWindow 只移除服务端窗口，跳过应用处理 WM_DELETE_WINDOW 的正常路径。
            var message = new ClientMessage
            {
                Type = 33, // X.h ClientMessage
                Display = display,
                Window = new CULong(window),
                MessageType = XInternAtom(display, "WM_PROTOCOLS", 1),
                Format = 32,
                Protocol = XInternAtom(display, "WM_DELETE_WINDOW", 1)
            };
            if (message.MessageType.Value == 0 || message.Protocol.Value == 0 ||
                XSendEvent(display, message.Window, 0, default, ref message) == 0)
                throw new IOException("WM_DELETE_WINDOW");
        }
        finally { XCloseDisplay(display); } // 关闭连接时 Xlib 会将请求发到服务器。
    }

    // Xlib.h 的 XEvent 联合体占 24 个 C long。Linux x64 下即使消息的 format 是 32，
    // data.l 也按 64 位 long 排列。只设置首项协议原子，时间戳为 CurrentTime (0)。
    [StructLayout(LayoutKind.Sequential, Size = 24 * 8)]
    private struct ClientMessage
    {
        public int Type;
        public CULong Serial;
        public int SendEvent;
        public nint Display;
        public CULong Window;
        public CULong MessageType;
        public int Format;
        public CULong Protocol;
    }

    [LibraryImport(Xlib)]
    private static partial nint XOpenDisplay(nint name);

    [LibraryImport(Xlib, StringMarshalling = StringMarshalling.Utf8)]
    private static partial CULong XInternAtom(nint display, string name, int onlyIfExists);

    [LibraryImport(Xlib)]
    private static partial int XSendEvent(nint display, CULong window, int propagate, CLong mask, ref ClientMessage message);

    [LibraryImport(Xlib)]
    private static partial int XCloseDisplay(nint display);
}
