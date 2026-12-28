using System.Text.Json;
using System.Text.Json.Serialization;

namespace LearnFast.Contracts.App;

/// <summary>配置目录 <c>config.json</c>：仅指向实际数据目录位置。</summary>
public sealed record DataDirPointerPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentConfigSchemaVersion;
    public required string DataDirectory { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>应用通用设置（<c>app_settings.json</c>）。</summary>
public sealed record AppSettingsPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentConfigSchemaVersion;
    public string? ActiveCookModelId { get; init; }
    public string? ActiveTutorModelId { get; init; }
    public string ApprovalMode { get; init; } = "manual";
    public int MaxTopicConcurrency { get; init; } = 3;
    public int DailyStudyBudgetMinutes { get; init; } = 45;
    public string OcrMode { get; init; } = LearnFastDomainConstants.OcrModes.Fast;
    public Ingest.OcrEngineProfile OcrEngine { get; init; } = new();
    public decimal? GlobalDailyCostLimit { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>外观主题设置（<c>ui-theme.json</c>）。</summary>
public sealed record UiThemePayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentConfigSchemaVersion;
    public string Mode { get; init; } = "warm_paper";
    public string MotionLevel { get; init; } = "system";
    public const double DefaultLineHeight = 1.65;
    public double LineHeight { get; init; } = DefaultLineHeight;
    public string Language { get; init; } = LearnFastDomainConstants.UiLocales.System;

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>课程库索引（<c>library.json</c>）。</summary>
public sealed record LibraryIndexPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public IReadOnlyList<CourseLibraryEntryPayload> Courses { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>课程库索引中的单条课程摘要。</summary>
public sealed record CourseLibraryEntryPayload(string CourseId, string Title, string Origin, string? ExamDate, DateTimeOffset UpdatedAtUtc);
