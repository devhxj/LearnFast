using LearnFast.Contracts.Course;
using LearnFast.Contracts.Tutor;

namespace LearnFast.Core.Abstractions;

/// <summary>仅接收用户在独立输入框提交的检索词。实现不持有课程、历史、记忆或模型凭据。</summary>
public interface ITutorWebSearch
{
    Task<IReadOnlyList<TutorWebSourcePayload>> SearchAsync(string query, CancellationToken ct = default);
}

/// <summary>轻量学习记忆持久化仓储契约（支持 <c>schema_version</c> 防降级与基线哈希校验）。</summary>
public interface IMemoryStoreRepository
{
    Task<(MemoryStorePayload Store, string? BaselineHash)> LoadAsync(CancellationToken cancellationToken = default);
    Task<string> SaveAsync(MemoryStorePayload store, string? expectedBaselineHash = null, CancellationToken cancellationToken = default);
}

/// <summary>导师主对话持久化仓储契约（旁问默认不调用此仓储）。</summary>
public interface ITutorConversationRepository
{
    Task<TutorConversationPayload?> LoadAsync(string courseId, string conversationId, CancellationToken cancellationToken = default);
    Task SaveAsync(TutorConversationPayload conversation, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<TutorConversationPayload>> ListAsync(string courseId, CancellationToken cancellationToken = default);
}

/// <summary>导师对话审批结果。</summary>
public sealed record TutorApprovalResolution(
    bool Succeeded,
    string Status,
    string Message,
    string? CommittedSha = null);

/// <summary>供导师代理调用的课程只读检索与读取回调。</summary>
public sealed record TutorReadOnlyToolCallbacks(
    Func<string, CancellationToken, Task<(string FencedEvidenceJson, IReadOnlyList<TutorCitationPayload> Citations, bool UsedHybrid, bool SawUntrusted)>> SearchSourcesAsync,
    Func<string?, CancellationToken, Task<(string FencedCourseJson, IReadOnlyList<TutorCitationPayload> Citations, bool SawUntrusted)>> ReadCourseAsync,
    string? PrepackedEvidenceText = null,
    IReadOnlyList<TutorCitationPayload>? PrepackedCitations = null,
    bool PrepackedSawUntrusted = false);

/// <summary>导师回合执行请求（由 Infrastructure 组装并传入 Agent 层执行）。</summary>
public sealed record TutorRoleRequest
{
    /// <summary>工具模式的临时显示文本。引用、审批和持久化仅使用宿主校验后的最终结果。</summary>
    public Action<string>? OnTextDelta { get; init; }
    public required string ConversationId { get; init; }
    public required string CourseId { get; init; }
    public required string CourseOrigin { get; init; }
    public required string UserPrompt { get; init; }
    public TutorWebSourcePayload? WebSource { get; init; }
    public bool RequestExercise { get; init; }
    public required Capabilities.CapabilityProfile Capabilities { get; init; }
    public required IReadOnlyList<TutorMessagePayload> History { get; init; }
    public required IReadOnlyList<MemoryEntryPayload> SelectedMemories { get; init; }
    public string? ActiveTopicId { get; init; }
    public string? ActiveExerciseId { get; init; }
    public string? ActiveExercisePrompt { get; init; }
    public string? StudentAttempt { get; init; }
    public string? SideQuestionExcerpt { get; init; }
    public bool IsSideQuestion { get; init; }
    public bool AllowMemoryWriteProposal { get; init; } = true;
    public int MaxIterations { get; init; } = 6;
    public int MaxOutputTokens { get; init; } = 1600;
    public DateTimeOffset UtcNow { get; init; }
}

/// <summary>本地脚本化导师可直接消费本次操作和用户输入，不从界面文案、历史或原始资料猜测意图。</summary>
public interface ITutorTurnContext
{
    void BeginTurn(TutorRoleRequest request);
}

/// <summary>导师审批候选草案（由代理工具产生，永不直接落盘）。</summary>
public sealed record TutorProposalDraft(
    string Kind,
    string Title,
    string Summary,
    string? TopicId = null,
    string? MemoryLayer = null,
    string? MemoryContent = null,
    bool MemorySensitive = false,
    DateTimeOffset? MemoryExpiresAtUtc = null,
    ExercisePayload? Exercise = null,
    string? GoalExamDate = null);

/// <summary>导师角色执行输出（已通过引用校验与回合信任聚合）。</summary>
public sealed record TutorRoleExecutionResult(
    string ReplyText,
    IReadOnlyList<TutorCitationPayload> VerifiedCitations,
    int RejectedCitationCount,
    ExercisePayload? ProposedExercise,
    IReadOnlyList<TutorProposalDraft> Proposals,
    bool TurnHasUntrustedExternalInput,
    bool UsedHybridRetrieval,
    string EndReason,
    string? ErrorMessage = null);

/// <summary>Agent 层导师单回合执行器契约。</summary>
public interface ITutorRoleRunner
{
    Task<TutorRoleExecutionResult> RunTurnAsync(
        TutorRoleRequest request,
        TutorReadOnlyToolCallbacks readCallbacks,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 面向 UI 与集成测试的导师服务门面：整合检索、轻量记忆、回合信任、旁问与一次性审批。
/// </summary>
public interface ITutorService
{
    Task<MemorySelectionPreviewPayload> PreviewMemorySelectionAsync(
        string courseId,
        string? activeTopicId,
        DateTimeOffset utcNow,
        bool includeSensitiveWithConsent = false,
        int maxChars = 1800,
        CancellationToken cancellationToken = default);

    Task<TutorTurnResultPayload> SendTurnAsync(
        TutorTurnRequestPayload request,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default,
        Action<string>? onTextDelta = null);

    Task<TutorTurnResultPayload> AskSideQuestionAsync(
        TutorTurnRequestPayload request,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<TutorConversationPayload> PromoteSideQuestionAsync(
        string courseId,
        string title,
        string anchorExcerpt,
        IReadOnlyList<TutorMessagePayload> messages,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<TutorApprovalResolution> ResolveApprovalAsync(
        string approvalId,
        bool approved,
        bool doubleConfirmed = false,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<TutorApprovalRequestPayload> RequestBulkClearMemoryAsync(
        string? layerFilter = null,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default);

    /// <summary>由用户直接输入的日期或学习记忆只在本地生成审批卡，不把待确认内容交给外部模型。</summary>
    Task<TutorApprovalRequestPayload?> RequestChangeAsync(string courseId, TutorChangeRequest request,
        bool untrusted, DateTimeOffset? utcNow = null, CancellationToken cancellationToken = default);
}

/// <summary>本地明确操作。考试日期与三层学习记忆共用提案、审批、超时处理。</summary>
public abstract record TutorChangeRequest
{
    public sealed record Exam(DateOnly Date) : TutorChangeRequest;
    public sealed record Memory(string Layer, string Content, string? TopicId = null, DateTimeOffset? ExpiresAtUtc = null) : TutorChangeRequest;
}
