using System.Text.Json;
using System.Text.Json.Serialization;
using LearnFast.Contracts.Course;

namespace LearnFast.Contracts.Tutor;

/// <summary>
/// 轻量学习记忆单条记录（分偏好、课程笔记、短期重点三层）。
/// </summary>
/// <remarks>
/// 记忆挑选由 Core 的 <c>MemorySelectionPolicy</c> 统一决定，预览界面与实际导师回合共用同一逻辑；
/// 标记为 <see cref="Sensitive"/> 的记录默认不自动注入提示词，写入或批量清除须经用户确认。
/// </remarks>
public sealed record MemoryEntryPayload
{
    public required string Id { get; init; }
    public required string Layer { get; init; }
    public string? CourseId { get; init; }
    public IReadOnlyList<string> TopicIds { get; init; } = [];
    public required string Content { get; init; }
    public bool Sensitive { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset? ExpiresAtUtc { get; init; }
    public string? SourceTurnId { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>数据目录下 <c>memory.json</c> 持久化结构（带 <c>schema_version</c> 防降级覆盖）。</summary>
public sealed record MemoryStorePayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentMemorySchemaVersion;
    public IReadOnlyList<MemoryEntryPayload> Entries { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>单条记忆在预览中的入选判定与原因代码（不泄露内部提示词原文）。</summary>
public sealed record MemorySelectionItemPayload(
    string EntryId,
    string Layer,
    string Content,
    bool Included,
    bool Sensitive,
    IReadOnlyList<string> ReasonCodes);

/// <summary>记忆挑选结果（预览页与导师回合提示词装配共用）。</summary>
public sealed record MemorySelectionPreviewPayload(
    IReadOnlyList<MemoryEntryPayload> IncludedEntries,
    IReadOnlyList<MemorySelectionItemPayload> Items,
    int TotalEstimatedChars,
    int MaxChars);

/// <summary>导师回复中的单条可溯源引用。</summary>
public sealed record TutorCitationPayload(
    string CitationId,
    string SourceId,
    SourceLocatorPayload Locator,
    string? Quote = null,
    bool FromCourseContent = false,
    bool IsTopicSeed = false);

/// <summary>用户选中的公开文献元数据。不能提供课程引用编号、原文摘录或任何可执行的链接操作。</summary>
public sealed record TutorWebSourcePayload(string Title, string Publisher, string Doi);

/// <summary>
/// 导师审批卡片载荷（状态变更逐项征求用户确认，一次性消费且带过期时间）。
/// </summary>
public sealed record TutorApprovalRequestPayload
{
    public required string ApprovalId { get; init; }
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public required string Summary { get; init; }
    public string? TargetCourseId { get; init; }
    public string? TopicId { get; init; }
    public string? MemoryLayer { get; init; }
    public string? MemoryContent { get; init; }
    public bool MemorySensitive { get; init; }
    public DateTimeOffset? MemoryExpiresAtUtc { get; init; }
    public ExercisePayload? Exercise { get; init; }
    public string? GoalExamDate { get; init; }
    public string? ClearLayerFilter { get; init; }
    public bool RequiresDoubleConfirm { get; init; }
    public bool TurnWasUntrusted { get; init; }
    public string? BaselineHash { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset ExpiresAtUtc { get; init; }
    public string Status { get; init; } = LearnFastDomainConstants.ApprovalStatuses.Pending;
    public IReadOnlyList<string> ReasonCodes { get; init; } = [];
}

/// <summary>导师对话单条消息。</summary>
public sealed record TutorMessagePayload
{
    public required string MessageId { get; init; }
    public required string Role { get; init; }
    public required string Text { get; init; }
    public IReadOnlyList<TutorCitationPayload> Citations { get; init; } = [];
    public TutorWebSourcePayload? WebSource { get; init; }
    public ExercisePayload? ProposedExercise { get; init; }
    public IReadOnlyList<TutorApprovalRequestPayload> PendingApprovals { get; init; } = [];
    public bool HasUntrustedExternalInput { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
}

/// <summary>持久化的导师主对话（旁问默认仅在内存中，用户点「另存为对话」后才落盘）。</summary>
public sealed record TutorConversationPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string ConversationId { get; init; }
    public required string CourseId { get; init; }
    public string Mode { get; init; } = LearnFastDomainConstants.TutorSessionModes.Main;
    public required string Title { get; init; }
    public string? AnchorExcerpt { get; init; }
    public IReadOnlyList<TutorMessagePayload> Messages { get; init; } = [];
    public DateTimeOffset UpdatedAtUtc { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>发起单轮导师对话或临时旁问的请求。</summary>
public sealed record TutorTurnRequestPayload
{
    public required string ConversationId { get; init; }
    public required string CourseId { get; init; }
    public required string UserPrompt { get; init; }
    /// <summary>仅主对话的普通提问可以明确附带一条公开文献，搜索关键词与其他候选不会进入请求。</summary>
    public TutorWebSourcePayload? WebSource { get; init; }
    /// <summary>由“出一道题”操作设置。提议仅用于本轮对话，保存仍需要课程审批。</summary>
    public bool RequestExercise { get; init; }
    public string? ActiveTopicId { get; init; }
    public string? ActiveExerciseId { get; init; }
    public string? ActiveExercisePrompt { get; init; }
    public string? StudentAttempt { get; init; }
    public string? SideQuestionExcerpt { get; init; }
    /// <summary>用户仍打开的这次旁问的上下文。不会作为主会话历史自动持久化。</summary>
    public IReadOnlyList<TutorMessagePayload> SideHistory { get; init; } = [];
    public bool IsSideQuestion { get; init; }
    public bool AllowMemoryWriteProposal { get; init; } = true;
}

/// <summary>单轮导师回复结果（区分结束原因、引用校验结果、待确认审批与回合信任状态）。</summary>
public sealed record TutorTurnResultPayload
{
    public required string ConversationId { get; init; }
    public required string Mode { get; init; }
    public required string ReplyText { get; init; }
    public TutorWebSourcePayload? WebSource { get; init; }
    public IReadOnlyList<TutorCitationPayload> Citations { get; init; } = [];
    public ExercisePayload? ProposedExercise { get; init; }
    public IReadOnlyList<TutorApprovalRequestPayload> PendingApprovals { get; init; } = [];
    public required MemorySelectionPreviewPayload MemoryPreview { get; init; }
    public bool TurnHasUntrustedExternalInput { get; init; }
    public bool UsedHybridRetrieval { get; init; }
    public required string EndReason { get; init; }
    public string? ErrorMessage { get; init; }
    public int RejectedCitationCount { get; init; }
}
