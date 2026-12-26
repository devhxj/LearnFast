using System.Runtime.InteropServices;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>PDFium 实现的 <see cref="IPdfDocumentReader"/> 适配器（用于桌面平台注入）。</summary>
public sealed class PdfiumDocumentReaderAdapter : IPdfDocumentReader
{
    public IReadOnlyList<PdfExtractedPageData> ReadAllPages(
        byte[] pdfBytes,
        double dpi = 150.0,
        bool renderImages = true,
        int maxPages = 500) =>
        PdfiumDocumentReader.ReadAllPages(pdfBytes, dpi, renderImages, maxPages)
            .Select(p => new PdfExtractedPageData(p.PageNumber, p.Lines, p.WidthPx, p.HeightPx, p.Bgr24Pixels, p.Stride))
            .ToList();
}

/// <summary>单页 PDF 渲染与文本坐标提取结果。</summary>
public sealed record ExtractedPdfPage(
    int PageNumber,
    IReadOnlyList<RawPdfLine> Lines,
    int WidthPx,
    int HeightPx,
    byte[] Bgr24Pixels,
    int Stride);

/// <summary>
/// 基于 <c>bblanchon.PDFium.Win32</c> 的 NativeAOT 安全 PDFium 直连读取器（<c>LibraryImport</c>，零托管封装依赖）。
/// </summary>
/// <remarks>
/// 线程边界：PDFium 库本身非多线程安全，所有原生调用通过进程内静态锁串行化；
/// 默认仅在 <c>--ingest-worker</c> 子进程内调用，确保损坏 PDF 崩溃不拖垮主进程（不变量与 V7 隔离方案）。
/// 坐标转换：PDFium 返回左下角原点用户坐标，此处归一化并翻转为左上角 <c>[0, 1]</c> 供 <see cref="PdfLayoutReorderer"/> 与前端叠框共用。
/// </remarks>
public static partial class PdfiumDocumentReader
{
    private const int RenderFlagsAnnotations = 0x01;
    private const int MaxRenderedSidePx = 2_200;
    private static readonly Lock PdfiumLock = new();
    private static bool _initialized;

    public static IReadOnlyList<ExtractedPdfPage> ReadAllPages(
        byte[] pdfBytes,
        double dpi = 150.0,
        bool renderImages = true,
        int maxPages = 500)
    {
        if (pdfBytes is null || pdfBytes.Length < 5)
        {
            throw new InvalidDataException("pdf_invalid_header: PDF 文件过短或为空。");
        }

        if (pdfBytes[0] != '%' || pdfBytes[1] != 'P' || pdfBytes[2] != 'D' || pdfBytes[3] != 'F' || pdfBytes[4] != '-')
        {
            throw new InvalidDataException("pdf_invalid_header: 文件缺少 %PDF- 文件头。");
        }

        lock (PdfiumLock)
        {
            EnsureInitialized();

            var pinned = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
            IntPtr doc = IntPtr.Zero;
            try
            {
                doc = FPDF_LoadMemDocument(pinned.AddrOfPinnedObject(), pdfBytes.Length, null);
                if (doc == IntPtr.Zero)
                {
                    var err = FPDF_GetLastError();
                    throw new InvalidDataException($"pdf_load_failed:{err}: 无法解析 PDF 文档（可能损坏或受密码保护）。");
                }

                var pageCount = FPDF_GetPageCount(doc);
                if (pageCount <= 0)
                {
                    throw new InvalidDataException("pdf_empty: PDF 不包含有效页面。");
                }

                if (pageCount > maxPages)
                {
                    throw new InvalidDataException($"pdf_too_many_pages:{pageCount}: 页数超过单份上限 {maxPages}。");
                }

                var results = new List<ExtractedPdfPage>(pageCount);
                for (var i = 0; i < pageCount; i++)
                {
                    var page = FPDF_LoadPage(doc, i);
                    if (page == IntPtr.Zero)
                    {
                        results.Add(new ExtractedPdfPage(i + 1, [], 0, 0, [], 0));
                        continue;
                    }

                    try
                    {
                        var pageW = Math.Max(1.0, FPDF_GetPageWidthF(page));
                        var pageH = Math.Max(1.0, FPDF_GetPageHeightF(page));
                        var lines = ExtractLines(page, pageW, pageH);

                        if (renderImages)
                        {
                            var (wPx, hPx, bgr, stride) = RenderPageToBgr24(page, pageW, pageH, dpi);
                            results.Add(new ExtractedPdfPage(i + 1, lines, wPx, hPx, bgr, stride));
                        }
                        else
                        {
                            results.Add(new ExtractedPdfPage(i + 1, lines, 0, 0, [], 0));
                        }
                    }
                    finally
                    {
                        FPDF_ClosePage(page);
                    }
                }

                return results;
            }
            finally
            {
                if (doc != IntPtr.Zero)
                {
                    FPDF_CloseDocument(doc);
                }

                if (pinned.IsAllocated)
                {
                    pinned.Free();
                }
            }
        }
    }

    /// <summary>将 BGR24 页面位图编码为 PNG 字节写入暂存目录（委托纯托管 <see cref="BgrImageEncoder"/>）。</summary>
    public static void SaveBgr24AsPng(byte[] bgr24, int width, int height, int stride, string outputPath) =>
        BgrImageEncoder.SaveBgr24AsPng(bgr24, width, height, stride, outputPath);

    private static IReadOnlyList<RawPdfLine> ExtractLines(IntPtr page, double pageW, double pageH)
    {
        var textPage = FPDFText_LoadPage(page);
        if (textPage == IntPtr.Zero)
        {
            return [];
        }

        try
        {
            var count = FPDFText_CountChars(textPage);
            if (count <= 0)
            {
                return [];
            }

            var chars = new List<RawPdfCharBox>(count);
            for (var c = 0; c < count; c++)
            {
                var codePoint = FPDFText_GetUnicode(textPage, c);
                if (codePoint == 0 || codePoint == '\r' || codePoint == '\n')
                {
                    continue;
                }

                if (!FPDFText_GetCharBox(textPage, c, out var left, out var right, out var bottom, out var top))
                {
                    continue;
                }

                // PDFium 坐标原点在左下角；转换为左上角归一化 [0,1]。
                var x0 = Math.Clamp(left / pageW, 0.0, 1.0);
                var x1 = Math.Clamp(right / pageW, 0.0, 1.0);
                var y0 = Math.Clamp(1.0 - top / pageH, 0.0, 1.0);
                var y1 = Math.Clamp(1.0 - bottom / pageH, 0.0, 1.0);
                if (x1 < x0) (x0, x1) = (x1, x0);
                if (y1 < y0) (y0, y1) = (y1, y0);

                // 处理非 BMP 数学符号（U+1D400+）：拆分为合法 UTF-16 代理对，避免强转 (char) 截断产生乱码。
                if (codePoint <= 0xFFFF)
                {
                    chars.Add(new RawPdfCharBox((char)codePoint, x0, y0, x1, y1));
                }
                else if (codePoint <= 0x10FFFF)
                {
                    var utf16 = char.ConvertFromUtf32((int)codePoint);
                    chars.Add(new RawPdfCharBox(utf16[0], x0, y0, x1, y1));
                    if (utf16.Length > 1)
                    {
                        chars.Add(new RawPdfCharBox(utf16[1], x0, y0, x1, y1));
                    }
                }
            }

            return PdfLayoutReorderer.GroupCharsIntoLines(chars);
        }
        finally
        {
            FPDFText_ClosePage(textPage);
        }
    }

    private static (int Width, int Height, byte[] Bgr24, int Stride) RenderPageToBgr24(IntPtr page, double pageW, double pageH, double dpi)
    {
        var scale = dpi / 72.0;
        var w = Math.Max(1, (int)Math.Round(pageW * scale));
        var h = Math.Max(1, (int)Math.Round(pageH * scale));
        var maxDim = Math.Max(w, h);
        if (maxDim > MaxRenderedSidePx)
        {
            var clampFactor = (double)MaxRenderedSidePx / maxDim;
            w = Math.Max(1, (int)Math.Round(w * clampFactor));
            h = Math.Max(1, (int)Math.Round(h * clampFactor));
        }

        // alpha=0 创建 32 位 BGRx 位图（每像素 4 字节：B, G, R, unused）。
        var bitmap = FPDFBitmap_Create(w, h, alpha: 0);
        if (bitmap == IntPtr.Zero)
        {
            throw new InvalidOperationException("FPDFBitmap_Create 分配失败。");
        }

        try
        {
            FPDFBitmap_FillRect(bitmap, 0, 0, w, h, 0xFFFFFFFFu);
            FPDF_RenderPageBitmap(bitmap, page, 0, 0, w, h, rotate: 0, RenderFlagsAnnotations);

            var srcPtr = FPDFBitmap_GetBuffer(bitmap);
            var srcStride = FPDFBitmap_GetStride(bitmap);
            var dstStride = w * 3;
            var bgr = new byte[dstStride * h];

            unsafe
            {
                var srcBase = (byte*)srcPtr;
                for (var y = 0; y < h; y++)
                {
                    var rowSrc = srcBase + y * srcStride;
                    var rowDstOff = y * dstStride;
                    for (var x = 0; x < w; x++)
                    {
                        var si = x * 4;
                        var di = rowDstOff + x * 3;
                        bgr[di] = rowSrc[si];
                        bgr[di + 1] = rowSrc[si + 1];
                        bgr[di + 2] = rowSrc[si + 2];
                    }
                }
            }

            return (w, h, bgr, dstStride);
        }
        finally
        {
            FPDFBitmap_Destroy(bitmap);
        }
    }

    private static void EnsureInitialized()
    {
        if (_initialized)
        {
            return;
        }

        FPDF_InitLibrary();
        _initialized = true;
    }

    [LibraryImport("pdfium")]
    private static partial void FPDF_InitLibrary();

    [LibraryImport("pdfium")]
    private static partial uint FPDF_GetLastError();

    [LibraryImport("pdfium", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr FPDF_LoadMemDocument(IntPtr dataBuf, int size, string? password);

    [LibraryImport("pdfium")]
    private static partial void FPDF_CloseDocument(IntPtr document);

    [LibraryImport("pdfium")]
    private static partial int FPDF_GetPageCount(IntPtr document);

    [LibraryImport("pdfium")]
    private static partial IntPtr FPDF_LoadPage(IntPtr document, int pageIndex);

    [LibraryImport("pdfium")]
    private static partial void FPDF_ClosePage(IntPtr page);

    [LibraryImport("pdfium")]
    private static partial float FPDF_GetPageWidthF(IntPtr page);

    [LibraryImport("pdfium")]
    private static partial float FPDF_GetPageHeightF(IntPtr page);

    [LibraryImport("pdfium")]
    private static partial IntPtr FPDFText_LoadPage(IntPtr page);

    [LibraryImport("pdfium")]
    private static partial void FPDFText_ClosePage(IntPtr textPage);

    [LibraryImport("pdfium")]
    private static partial int FPDFText_CountChars(IntPtr textPage);

    [LibraryImport("pdfium")]
    private static partial uint FPDFText_GetUnicode(IntPtr textPage, int index);

    [LibraryImport("pdfium")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FPDFText_GetCharBox(
        IntPtr textPage,
        int index,
        out double left,
        out double right,
        out double bottom,
        out double top);

    [LibraryImport("pdfium")]
    private static partial IntPtr FPDFBitmap_Create(int width, int height, int alpha);

    [LibraryImport("pdfium")]
    private static partial void FPDFBitmap_FillRect(IntPtr bitmap, int left, int top, int width, int height, uint color);

    [LibraryImport("pdfium")]
    private static partial void FPDF_RenderPageBitmap(
        IntPtr bitmap,
        IntPtr page,
        int startX,
        int startY,
        int sizeX,
        int sizeY,
        int rotate,
        int flags);

    [LibraryImport("pdfium")]
    private static partial IntPtr FPDFBitmap_GetBuffer(IntPtr bitmap);

    [LibraryImport("pdfium")]
    private static partial int FPDFBitmap_GetStride(IntPtr bitmap);

    [LibraryImport("pdfium")]
    private static partial void FPDFBitmap_Destroy(IntPtr bitmap);
}
