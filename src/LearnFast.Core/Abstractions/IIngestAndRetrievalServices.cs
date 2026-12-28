using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;

namespace LearnFast.Core.Abstractions;

/// <summary>单页 BGR24 像素。每行实际步幅可能包含对齐填充。</summary>
public sealed record PdfPageBitmap(int WidthPx, int HeightPx, byte[] Bgr24Pixels, int Stride);

/// <summary>在读取进程内打开已归档的 PDF 临时副本。调用方负责在本次任务结束或取消时释放文档。</summary>
public interface IPdfDocumentReader
{
    IPdfDocument Open(string path, int maxPages = 500);
}

/// <summary>只保留跨页排序需要的几何文字。完成排版后按原始页号按需渲染，不缓存所有像素。</summary>
public interface IPdfDocument : IDisposable
{
    int PageCount { get; }
    RawPdfPageText ReadText(int pageNumber);
    PdfPageBitmap? Render(int pageNumber, double dpi);
}

/// <summary>页图在课程包内的身份。页序调整与文字修订不改变图片，切换资料或课程必须重新加载。</summary>
public sealed record SourcePageImage(string CourseId, string SourceId, string ImagePath, bool IsCrop = false);

/// <summary>供界面在主线程创建位图的非预乘 RGBA32 像素，解码与尺寸检查由读取服务在后台执行。</summary>
public sealed record PagePreviewPixels(int Width, int Height, byte[] Rgba);

/// <summary>读取检查与引用侧栏共用的本地资料读取边界。不会读取导入时的绝对路径或发起网络请求。</summary>
public interface ISourcePageReader
{
    Task<PagePreviewPixels> LoadPreviewAsync(SourcePageImage image, CancellationToken cancellationToken = default);

    Task<SourceEvidence?> ResolveCitationAsync(string courseId, CitationPayload citation, CancellationToken cancellationToken = default);
}

/// <summary>播放时再次校验的课程、原件和时间片快照。界面不能用它指定文件路径。</summary>
public sealed record SourceAudioClip(string CourseId, string SourceId, string RawSha256, int PageNumber,
    double StartSeconds, double EndSeconds)
{
    public const int MaxDurationSeconds = 60;

    public static SourceAudioClip? FromPage(string courseId, SourceManifestPayload source, SourcePagePayload page) =>
        source is { SourceKind: Contracts.LearnFastDomainConstants.SourceKinds.Audio, Original: not null, OriginalUnavailable: false }
        && page.StartSeconds is { } start && page.EndSeconds is { } end && start >= 0 && end > start && double.IsFinite(end)
        ? new(courseId, source.SourceId, source.RawSha256, page.PageNumber, start, end) : null;
}

/// <summary>只读取本地课程原件中指定的时间片。没有解码器时，字幕、摘录和手工校对仍然可用。</summary>
public interface ISourceAudioReader
{
    bool SupportsAudioClips { get; }
    Task<byte[]> ReadAudioClipAsync(SourceAudioClip clip, CancellationToken cancellationToken = default);
}

/// <summary>本地页图重识别。调用方只能指定课内页号和选区，结果未经确认，不产生任何写入。</summary>
public interface ISourcePageOcr
{
    /// <summary>选区为空时识别整页。无效的归一化选区须拒绝，不能回退到整页识别。</summary>
    Task<IReadOnlyList<OcrLinePayload>> ReOcrRegionAsync(
        string courseId,
        string sourceId,
        int pageNumber,
        double[]? normalizedBox = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 资料读取与 OCR 服务契约：桌面端通过 <c>--ingest-worker</c> 子进程隔离执行，移动端可通过进程内/隔离 Service 协调执行，主进程独占落盘。
/// </summary>
public interface IIngestService : ISourcePageReader, ISourceAudioReader, ISourcePageOcr
{
    /// <summary>读取指定原始文件（PDF / PPTX / DOCX / 图片 / 字幕）并写入课程包 <c>sources/&lt;sourceId&gt;/</c>。</summary>
    Task<SourceManifestPayload> IngestSourceAsync(
        string courseId,
        string sourceId,
        string sourceFilePath,
        string? title = null,
        Action<int, int, string>? onProgress = null,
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
public sealed record EmbeddingBatchResult(string Model, int Dimensions, IReadOnlyList<float[]> Vectors)
{
    /// <summary>对齐输入顺序和条数后整批接收。残缺或非有限的向量不能与完整索引混用。</summary>
    public bool IsComplete(int count) => Dimensions > 0 && Vectors.Count == count && !string.IsNullOrWhiteSpace(Model)
        && Vectors.All(v => v?.Length == Dimensions && v.All(float.IsFinite));
}

/// <summary>设置的重排窗口既约束发送的候选条数，也约束返回条数。各工具可在此基础上缩小上下文。</summary>
public readonly record struct RetrievalWindow(int Candidates, int TopK, int TimeoutSeconds)
{
    public static RetrievalWindow From(RerankConfigPayload config)
    {
        var candidates = Math.Clamp(config.CandidateCount, 2, 40);
        return new(candidates, Math.Clamp(config.TopK, 1, Math.Min(20, candidates)), Math.Clamp(config.TimeoutSeconds, 1, 60));
    }

    public static RetrievalWindow Default { get; } = From(new());

    public RetrievalWindow Limit(int candidates, int topK)
    {
        var count = Math.Clamp(candidates, 2, Candidates);
        return this with { Candidates = count, TopK = Math.Clamp(topK, 1, Math.Min(TopK, count)) };
    }
}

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
    RetrievalWindow Window => RetrievalWindow.Default;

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
    bool UsedRerank)
{
    /// <summary>检索所属课程。跨课程合并后仍需用它打开本课原页，不能从标题或资料号推断课程。</summary>
    public string? CourseId { get; init; }
}

/// <summary>课程库导航结果。空主题编号表示整课，步骤号从 0 开始，仅用于浏览跳转。</summary>
public sealed record CourseContentMatch(string CourseId, string CourseTitle, string? TopicId = null, string? TopicTitle = null,
    string? LessonId = null, string? LessonTitle = null, int? StepIndex = null, string? Excerpt = null);

/// <summary>课程库搜索将课程内容和原件分开。课程正文不进入代理的引用授权集合。</summary>
public sealed record LibrarySearchResult(IReadOnlyList<CourseContentMatch> Content, IReadOnlyList<RetrievalHit> Sources,
    int SkippedFiles);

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
        int topK = int.MaxValue,
        int candidates = int.MaxValue,
        CancellationToken cancellationToken = default);
}
