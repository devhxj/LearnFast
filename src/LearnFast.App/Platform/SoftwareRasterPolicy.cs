using AwAUI.Render;
using AwAUI.UI;

namespace LearnFast.App.Platform;

/// <summary>根据桌面窗口的物理帧缓冲大小调整大面积软件重绘的并行上限。</summary>
public static class SoftwareRasterPolicy
{
    // AwAUI 0.3.28 自动调度最多使用四个线程。额外的条带需要在线程池中重放绘制指令。
    // Ubuntu 滚动实测中，普通窗口增加条带几乎没有收益，4K 则可在八个线程下稳定得多。
    // 按每个线程约 4 MiB 的 RGBA 像素划分工作量，给读取资料、语音和桌面合成预留至少三分之一的逻辑核。
    private const int AutomaticLimit = 4;
    private const int MaximumThreads = 8;
    private const int PixelsPerThread = 1024 * 1024;

    /// <summary>由主窗口在首次布局前调用一次。保留显式线程配置，缩回小窗口时恢复框架自动调度。</summary>
    public static void Attach(UIHost host, SoftwareRenderBackend backend, int processorCount)
    {
        var limit = Math.Min(MaximumThreads, processorCount * 2 / 3);
        if (backend.RasterThreads != 0 || limit <= AutomaticLimit) return;

        // 订阅与宿主同生命周期。只看窗口表面，应用内字体或内容缩放不会改变实际像素数。
        long previousArea = 0;
        host.Root.LayoutCompleted += _ =>
        {
            var size = host.Window.Surface.Size;
            var area = (long)size.Width * size.Height;
            if (area == previousArea) return;
            previousArea = area;
            var threads = Math.Min(limit, (area + PixelsPerThread - 1) / PixelsPerThread);
            backend.RasterThreads = threads > AutomaticLimit ? (int)threads : 0;
        };
    }
}
