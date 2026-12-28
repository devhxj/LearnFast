using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Contracts.Ingest;

/// <summary>一次 OCR 请求不可变的本地模型配置。允许加速时由引擎探测，禁止时所有阶段都只在 CPU 上运行。</summary>
public sealed record OcrEngineProfile(string Model = OcrEngineProfile.Small, bool AllowGpu = true)
{
    public const string Tiny = "tiny";
    public const string Small = "small";
    public const string Medium = "medium";
    public static IReadOnlyList<string> Models { get; } = [Tiny, Small, Medium];

    /// <summary>缺失和未知的模型标识沿用 Small。此处不选择设备，设备探测发生在识别进程中。</summary>
    public static OcrEngineProfile Resolve(OcrEngineProfile? value) =>
        value is null ? new() : Models.Contains(value.Model) ? value : value with { Model = Small };
}

/// <summary>单份原始资料清单（<c>sources/&lt;sourceId&gt;/source.json</c>）。</summary>
public sealed record SourceManifestPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string SourceId { get; init; }
    public required string Title { get; init; }
    public required string SourceKind { get; init; }
    public string TrustLevel { get; init; } = LearnFastDomainConstants.TrustLevels.Other;
    public required string RawSha256 { get; init; }
    public string? ConfirmedRawSha256 { get; init; }
    public string? RawFileName { get; init; }
    /// <summary>网页正文的最终公开地址，不含查询参数和片段。定位段号与内容快照一起保存，打开课程不重新联网。</summary>
    public string? SourceUrl { get; init; }
    /// <summary>用户在读取检查中指定的样卷。只从这份资料已确认的页面提取模拟考结构。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IsExamPaper { get; init; }
    /// <summary>仅记录受支持的扩展名和内容哈希，原始文件名只用于展示。旧包与纯文字资料可以缺省。</summary>
    public SourceOriginalPayload? Original { get; init; }
    public SourceOriginalPayload? CompanionSubtitle { get; init; }
    /// <summary>读取时由仓储测得。外部 JSON 不得声明本机原件已通过校验。</summary>
    [JsonIgnore]
    public bool OriginalUnavailable { get; init; }
    public IReadOnlyList<SourcePagePayload> Pages { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>课程内原件的内容寻址引用。扩展名小写且不带点，摘要采用 sha256: 加 64 位小写十六进制。</summary>
public sealed record SourceOriginalPayload(string Extension, string Sha256);

/// <summary>标准化中间产物：单页资料。</summary>
public sealed record SourcePagePayload
{
    public int PageNumber { get; init; }
    public string Status { get; init; } = LearnFastDomainConstants.SourcePageStatuses.PendingCheck;
    /// <summary>只有排除页保留其先前的检查状态，恢复不得把失败诊断转为正文。</summary>
    public string? StatusBeforeExclusion { get; init; }
    public string Text { get; init; } = string.Empty;
    public string? ImagePath { get; init; }
    /// <summary>首次本地识别时的文档方向和处理记录。页图与全部区域坐标已经处于处理后的同一坐标系。</summary>
    public PageRecognitionPayload? Recognition { get; init; }
    public double? StartSeconds { get; init; }
    public double? EndSeconds { get; init; }
    public IReadOnlyList<OcrLinePayload> Lines { get; init; } = [];
    public IReadOnlyList<FormulaRegionPayload> FormulaRegions { get; init; } = [];
    public IReadOnlyList<FigureRegionPayload> FigureRegions { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>识别文字行与归一化坐标框。</summary>
public sealed record OcrLinePayload(string Text, double[] Box, double Confidence, bool EditedByUser = false,
    bool CorrectedByModel = false, string? OriginalText = null, bool IsTable = false);

/// <summary>方向为 EXIF 生效后检测到的顺时针转角。低置信度时只提示，页图保持原方向。</summary>
public sealed record PageRecognitionPayload(
    int OrientationDegrees = 0, double OrientationConfidence = 0, bool RotationApplied = false,
    bool Unwarped = false, int LayoutRegions = 0, int Tables = 0, bool UsedFallback = false,
    OcrEngineProfile? Engine = null);

/// <summary>公式区域标注与补填 LaTeX。</summary>
public sealed record FormulaRegionPayload(string RegionId, double[] Box, string? Latex = null);

/// <summary>图示区域标注与图注。</summary>
public sealed record FigureRegionPayload(string RegionId, double[] Box, string? CropPath = null, string? Caption = null);
