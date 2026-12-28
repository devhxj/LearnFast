namespace LearnFast.Contracts.Events;

/// <summary>课程生成任务阶段变更事件载荷。</summary>
public sealed record CookStageEventPayload(
    string RunId,
    string Stage,
    string Status,
    int CompletedUnits,
    int TotalUnits);

/// <summary>课程生成任务单元或主题进度事件载荷。</summary>
public sealed record CookProgressEventPayload(
    string RunId,
    long Sequence,
    string Stage,
    string UnitKind,
    string UnitId,
    string TopicId,
    string UnitStatus,
    string? TopicStatus = null,
    string? Reason = null,
    string? ExerciseId = null);

/// <summary>代理运行器向外发射的单条流式事件。</summary>
public sealed record CookAgentEventPayload(
    string RunId,
    string RunKey,
    long Sequence,
    string Kind,
    string Content,
    string? ToolName = null,
    string? EndReason = null);
