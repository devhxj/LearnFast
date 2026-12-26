using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Contracts.Ingest;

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
    public IReadOnlyList<SourcePagePayload> Pages { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>标准化中间产物：单页资料。</summary>
public sealed record SourcePagePayload
{
    public int PageNumber { get; init; }
    public string Status { get; init; } = LearnFastDomainConstants.SourcePageStatuses.PendingCheck;
    public string Text { get; init; } = string.Empty;
    public string? ImagePath { get; init; }
    public double? StartSeconds { get; init; }
    public double? EndSeconds { get; init; }
    public IReadOnlyList<OcrLinePayload> Lines { get; init; } = [];
    public IReadOnlyList<FormulaRegionPayload> FormulaRegions { get; init; } = [];
    public IReadOnlyList<FigureRegionPayload> FigureRegions { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>识别文字行与归一化坐标框。</summary>
public sealed record OcrLinePayload(string Text, double[] Box, double Confidence, bool EditedByUser = false, bool CorrectedByModel = false);

/// <summary>公式区域标注与补填 LaTeX。</summary>
public sealed record FormulaRegionPayload(string RegionId, double[] Box, string? Latex = null);

/// <summary>图示区域标注与图注。</summary>
public sealed record FigureRegionPayload(string RegionId, double[] Box, string? CropPath = null, string? Caption = null);
