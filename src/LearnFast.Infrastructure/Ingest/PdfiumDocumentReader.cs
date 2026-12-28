using System.Runtime.InteropServices;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>按 UTF-8 路径打开本次任务的不可变原件副本。PDFium 按需读取文件，宿主无须将整份 PDF 固定在托管堆上。</summary>
public sealed class PdfiumDocumentReaderAdapter : IPdfDocumentReader
{
    public IPdfDocument Open(string path, int maxPages = 500) => PdfiumDocumentReader.Open(path, maxPages);
}

/// <summary>桌面子进程的 PDFium 原生边界。所有原生调用（包括释放）按进程串行，OCR 与 PNG 编码在锁外进行。</summary>
public static partial class PdfiumDocumentReader
{
    private const int RenderFlagsAnnotations = 0x01;
    private const int BitmapBgr = 2; // fpdfview.h 的 FPDFBitmap_BGR，每像素三个字节。
    private const int MaxRenderedSidePx = 2_200;
    private static readonly Lock PdfiumLock = new();
    private static bool _initialized;

    /// <summary>只打开读取任务分配的本地快照。页号从 1 开始，超出总页数上限时立即关闭文档。</summary>
    public static IPdfDocument Open(string path, int maxPages = 500)
    {
        using (var stream = File.OpenRead(path))
        {
            Span<byte> header = stackalloc byte[5];
            if (stream.Length < header.Length) throw new InvalidDataException("pdf_invalid_header: PDF 文件过短或为空。");
            stream.ReadExactly(header);
            if (!header.SequenceEqual("%PDF-"u8)) throw new InvalidDataException("pdf_invalid_header: 文件缺少 %PDF- 文件头。");
        }
        lock (PdfiumLock)
        {
            EnsureInitialized();
            var document = new Document();
            try
            {
                document.Initialize(path, maxPages);
                return document;
            }
            catch
            {
                document.Dispose();
                throw;
            }
        }
    }

    /// <summary>文档拥有原生文件句柄。页和文本句柄只在文档存活的同步调用中借用，并按相反顺序释放。</summary>
    private sealed class Document : SafeHandle, IPdfDocument
    {
        public Document() : base(IntPtr.Zero, ownsHandle: true) { }

        public override bool IsInvalid => handle == IntPtr.Zero;
        public int PageCount { get; private set; }

        public void Initialize(string path, int maxPages)
        {
            SetHandle(FPDF_LoadDocument(path, null));
            if (IsInvalid)
                throw new InvalidDataException($"pdf_load_failed:{FPDF_GetLastError().Value}: 无法解析 PDF 文档（可能损坏或受密码保护）。");
            PageCount = FPDF_GetPageCount(handle);
            if (PageCount <= 0) throw new InvalidDataException("pdf_empty: PDF 不包含有效页面。");
            if (PageCount > maxPages)
                throw new InvalidDataException($"pdf_too_many_pages:{PageCount}: 页数超过单份上限 {maxPages}。");
        }

        protected override bool ReleaseHandle()
        {
            lock (PdfiumLock) FPDF_CloseDocument(handle);
            return true;
        }

        public RawPdfPageText ReadText(int pageNumber) =>
            new(pageNumber, WithPage(pageNumber, ExtractLines) ?? []);

        public PdfPageBitmap? Render(int pageNumber, double dpi)
        {
            if (!double.IsFinite(dpi) || dpi <= 0) throw new ArgumentOutOfRangeException(nameof(dpi));
            return WithPage(pageNumber, (page, width, height) => RenderPageToBgr24(page, width, height, dpi));
        }

        private T? WithPage<T>(int number, Func<IntPtr, double, double, T> read) where T : class
        {
            if (number < 1 || number > PageCount) throw new ArgumentOutOfRangeException(nameof(number));
            lock (PdfiumLock)
            {
                ObjectDisposedException.ThrowIf(IsClosed, this);
                var page = FPDF_LoadPage(handle, number - 1);
                if (page == IntPtr.Zero) return null;
                try
                {
                    var width = Math.Max(1.0, FPDF_GetPageWidthF(page));
                    var height = Math.Max(1.0, FPDF_GetPageHeightF(page));
                    if (!double.IsFinite(width) || !double.IsFinite(height)) throw new InvalidDataException("pdf_invalid_page_size");
                    return read(page, width, height);
                }
                finally
                {
                    FPDF_ClosePage(page);
                    // 临时页的生存期也依赖文档。ReleaseHandle 同样要持锁，显式并发关闭和终结器均不能抢先释放。
                    GC.KeepAlive(this);
                }
            }
        }
    }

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

                // 墨迹框不含字形两侧留白。优先用字形占位宽度判断横向空隙，避免把连续的窄数字断成两个数。
                // 纵向仍取实际墨迹，避免行高吞并上下行。旧字体或退化字形拿不到有效占位时沿用墨迹框。
                if (FPDFText_GetLooseCharBox(textPage, c, out var box) != 0 &&
                    float.IsFinite(box.Left) && float.IsFinite(box.Right) && box.Right > box.Left)
                {
                    left = Math.Min(left, box.Left);
                    right = Math.Max(right, box.Right);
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

    private static unsafe PdfPageBitmap RenderPageToBgr24(IntPtr page, double pageW, double pageH, double dpi)
    {
        var scale = Math.Min(dpi / 72.0, MaxRenderedSidePx / Math.Max(pageW, pageH));
        var width = Math.Max(1, (int)Math.Round(pageW * scale));
        var height = Math.Max(1, (int)Math.Round(pageH * scale));
        var stride = (width * 3 + 3) & ~3;
        var pixels = new byte[checked(stride * height)];
        pixels.AsSpan().Fill(255);
        // PDFium 借用调用方提供的四字节对齐缓冲区。必须在离开 fixed 前销毁位图，不能跨越 OCR 的异步边界。
        fixed (byte* buffer = pixels)
        {
            var bitmap = FPDFBitmap_CreateEx(width, height, BitmapBgr, (IntPtr)buffer, stride);
            if (bitmap == IntPtr.Zero) throw new InvalidOperationException("FPDFBitmap_CreateEx 分配失败。");
            try { FPDF_RenderPageBitmap(bitmap, page, 0, 0, width, height, rotate: 0, RenderFlagsAnnotations); }
            finally { FPDFBitmap_Destroy(bitmap); }
        }
        return new(width, height, pixels, stride);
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
    private static partial CULong FPDF_GetLastError();

    [LibraryImport("pdfium", StringMarshalling = StringMarshalling.Utf8)]
    private static partial IntPtr FPDF_LoadDocument(string path, string? password);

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
    private static partial int FPDFText_GetLooseCharBox(IntPtr textPage, int index, out PdfRectangle box);

    [StructLayout(LayoutKind.Sequential)]
    private struct PdfRectangle
    {
        public float Left, Top, Right, Bottom;
    }

    [LibraryImport("pdfium")]
    private static partial IntPtr FPDFBitmap_CreateEx(int width, int height, int format, IntPtr firstScan, int stride);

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
    private static partial void FPDFBitmap_Destroy(IntPtr bitmap);
}
