using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;

namespace LearnFast.Core.Abstractions;

/// <summary>跨平台单页 PDF 文本坐标与光栅图像读取结果（供桌面 PDFium 与 Android PdfRenderer/PDFium 共用）。</summary>
public sealed record PdfExtractedPageData(
    int PageNumber,
    IReadOnlyList<RawPdfLine> Lines,
    int WidthPx,
    int HeightPx,
    byte[] Bgr24Pixels,
    int Stride);

/// <summary>跨平台 PDF 读取器契约：桌面端默认接入 PDFium，Android 端可接入 <c>Android.Graphics.Pdf.PdfRenderer</c> 或 <c>bblanchon.PDFium.Android</c>。</summary>
public interface IPdfDocumentReader
{
    IReadOnlyList<PdfExtractedPageData> ReadAllPages(
        byte[] pdfBytes,
        double dpi = 150.0,
        bool renderImages = true,
        int maxPages = 500);
}

/// <summary>
/// 资料读取与 OCR 服务契约：桌面端通过 <c>--ingest-worker</c> 子进程隔离执行，移动端可通过进程内/隔离 Service 协调执行，主进程独占落盘。
/// </summary>
public interface IIngestService
{
    /// <summary>读取指定原始文件（PDF / PPTX / DOCX / 图片 / 字幕）并写入课程包 <c>sources/&lt;sourceId&gt;/</c>。</summary>
    Task<SourceManifestPayload> IngestSourceAsync(
        string courseId,
        string sourceId,
        string sourceFilePath,
        string? title = null,
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default);

    /// <summary>对单页或归一化框区域重新执行 OCR（不自动覆盖人工已确认内容）。</summary>
    Task<IReadOnlyList<OcrLinePayload>> ReOcrRegionAsync(
        string courseId,
        string sourceId,
        int pageNumber,
        double[]? normalizedBox = null,
        CancellationToken cancellationToken = default);

    /// <summary>零资料启动时生成 <c>topic_seed</c> 合成种子资料，供后续规划与检索统一使用。</summary>
    Task<SourceManifestPayload> CreateTopicSeedAsync(
        string courseId,
        string sourceId,
        string title,
        string goalDescription,
        string? syllabusText = null,
        CancellationToken cancellationToken = default);
}

/// <summary>嵌入输入类型（查询时可附加模型指令前缀）。</summary>
public enum EmbeddingInputKind
{
    Document,
    Query
}

/// <summary>嵌入请求选项（由配置快照映射而来）。</summary>
public sealed record EmbeddingRequestOptions
{
    public string ProviderType { get; init; } = "disabled";
    public string? ProviderKey { get; init; }
    public string? Endpoint { get; init; }
    public string? ApiKey { get; init; }
    public string Model { get; init; } = "bge-small-zh-v1.5-int8";
    public int Dimensions { get; init; } = 512;
    public string? LocalModelDir { get; init; }
    public int MaxSequenceLength { get; init; } = 512;
    public bool Normalize { get; init; } = true;
    public string QueryPrefix { get; init; } = "为这个句子生成表示以用于检索相关文章：";
    public EmbeddingInputKind InputKind { get; init; } = EmbeddingInputKind.Document;
    public bool OnlineConsent { get; init; }
}

/// <summary>批量嵌入计算结果。</summary>
public sealed record EmbeddingBatchResult(string Model, int Dimensions, IReadOnlyList<float[]> Vectors);

/// <summary>向量嵌入客户端契约（支持本地 ONNX 与在线 OpenAI 兼容接口分派）。</summary>
public interface IEmbeddingClient
{
    bool IsAvailable(EmbeddingRequestOptions options);

    Task<EmbeddingBatchResult?> EmbedAsync(
        IReadOnlyList<string> inputs,
        EmbeddingRequestOptions options,
        CancellationToken cancellationToken = default);
}

/// <summary>单条重排评分结果（仅用于当前查询排序，绝不写入索引）。</summary>
public sealed record RerankScoreItem(int Index, double Score);

/// <summary>重排服务契约。</summary>
public interface IRerankService
{
    bool IsAvailable { get; }

    Task<IReadOnlyList<RerankScoreItem>?> ScoreAsync(
        string query,
        IReadOnlyList<string> documents,
        CancellationToken cancellationToken = default);
}

/// <summary>跨层检索命中片段（含结构化定位与来源编号）。</summary>
public sealed record RetrievalHit(
    string ChunkId,
    string SourceId,
    string PageOrSegment,
    SourceLocatorPayload Locator,
    string HeadingPath,
    string Text,
    double Score,
    bool UsedVector,
    bool UsedRerank);

/// <summary>课程级混合检索服务契约（词法 + 可选向量 + RRF + 可选重排）。</summary>
public interface IRetrievalService
{
    /// <summary>从指定资料集合中仅选取已确认页原子重建 <c>index.sqlite</c>。</summary>
    Task<int> RebuildCourseIndexAsync(
        string courseId,
        IReadOnlyList<SourceManifestPayload> sources,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default);

    /// <summary>检索已建索引的片段；嵌入不可用时自动退回纯词法，重排失败时退回 RRF 原序。</summary>
    Task<IReadOnlyList<RetrievalHit>> SearchAsync(
        string courseId,
        string query,
        int topK = 8,
        int candidates = 30,
        CancellationToken cancellationToken = default);
}
