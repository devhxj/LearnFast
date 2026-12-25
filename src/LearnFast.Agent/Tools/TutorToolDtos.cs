using System.Text.Json;
using System.Text.Json.Serialization;
using LearnFast.Contracts.Course;

namespace LearnFast.Agent.Tools;

/// <summary>导师工具提交的出题候选载荷（经宿主校验与审批后才可写入课程）。</summary>
public sealed record TutorExerciseProposalDto
{
    public required string TopicId { get; init; }
    public string? Title { get; init; }
    public string? Summary { get; init; }
    public required ExercisePayload Exercise { get; init; }
}

/// <summary>导师工具提交的记忆候选载荷。</summary>
public sealed record TutorMemoryProposalDto
{
    public required string Layer { get; init; }
    public required string Content { get; init; }
    public bool Sensitive { get; init; }
    public DateTimeOffset? ExpiresAtUtc { get; init; }
    public string? Summary { get; init; }
}

/// <summary>导师工具提交的考试日期/学习目标更新候选载荷。</summary>
public sealed record TutorGoalProposalDto
{
    public required string ExamDate { get; init; }
    public string? Summary { get; init; }
}

/// <summary>无工具回退模式下导师单次 JSON 回复格式。</summary>
public sealed record TutorStructuredReplyDto
{
    public string? ReplyText { get; init; }
    public IReadOnlyList<string>? CitationIds { get; init; }
    public TutorExerciseProposalDto? ExerciseProposal { get; init; }
    public TutorMemoryProposalDto? MemoryProposal { get; init; }
    public TutorGoalProposalDto? GoalProposal { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}
