using System.Text.Json.Serialization;

namespace LearnFast.Contracts.Course;

/// <summary>
/// 课程包清单（<c>course.json</c>）的最小跨层契约。
/// </summary>
/// <remarks>
/// M0 Batch A 仅包含 V1/V2 冒烟所需的元数据字段；读取时须保留未知扩展键且拒绝保存高版本文件。
/// </remarks>
public sealed record CourseManifestPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Language { get; init; } = "zh-Hans";
    public string Origin { get; init; } = LearnFastDomainConstants.CourseOrigins.Local;
    public string? ExamDate { get; init; }
    public IReadOnlyList<TopicSummaryPayload> Topics { get; init; } = [];
}

/// <summary>课程清单中的主题索引摘要。</summary>
public sealed record TopicSummaryPayload
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public int Weight { get; init; } = 1;
    public IReadOnlyList<string> PrereqTopicIds { get; init; } = [];
    public int EstimatedMinutes { get; init; } = 30;
    public string Status { get; init; } = LearnFastDomainConstants.TopicStatuses.Empty;
    public required string File { get; init; }
}
