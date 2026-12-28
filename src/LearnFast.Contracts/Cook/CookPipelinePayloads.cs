using System.Text.Json;
using System.Text.Json.Serialization;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;

namespace LearnFast.Contracts.Cook;

/// <summary>导师独立配置加密保存。未配置或恢复共用时，随主模型变化，不复制其凭据。</summary>
public sealed record TutorModelSelection
{
    public LlmProviderConfigPayload? Override { get; init; }
}

/// <summary>文本模型配置快照（随 <c>llm/config.enc</c> 加密保存，不含明文密钥到日志/导出）。</summary>
public sealed record LlmProviderConfigPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentConfigSchemaVersion;
    public required string ProviderKey { get; init; }
    /// <summary>协议标识：<c>chat_completions</c> / <c>responses</c> / <c>anthropic_messages</c> / <c>google_interactions</c> / <c>google_generate_content</c>。</summary>
    public required string Protocol { get; init; }
    public required string Endpoint { get; init; }
    public string? ApiKey { get; init; }
    public required string Model { get; init; }
    public string? ReasoningEffort { get; init; }
    public bool SupportsTools { get; init; }
    public bool SupportsStructuredOutput { get; init; }
    public bool SupportsReasoningEffort { get; init; }
    public int ContextWindowTokens { get; init; } = 32_768;
    public int MaxOutputTokens { get; init; } = 4_096;
    public decimal? InputPricePerMillion { get; init; }
    public decimal? OutputPricePerMillion { get; init; }
    public decimal? CachedInputPricePerMillion { get; init; }
    public string PriceSource { get; init; } = LearnFastDomainConstants.PriceSources.Unknown;
    public long? MaxRunTokens { get; init; }
    public decimal? MaxRunCost { get; init; }
    public decimal? MaxDailyCost { get; init; }
    public string? PriceVerifiedDate { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>课程生成规划阶段提交的单个主题条目。</summary>
public sealed record CookOutlineTopicPayload
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public int Weight { get; init; } = 1;
    public int EstimatedMinutes { get; init; } = 25;
    public IReadOnlyList<string> PrereqTopicIds { get; init; } = [];
    public IReadOnlyList<string> SourceRefs { get; init; } = [];
}

/// <summary><c>submit_outline</c> 工具提交的大纲草稿。</summary>
public sealed record CookOutlinePayload
{
    public required string CourseTitle { get; init; }
    public string? Summary { get; init; }
    public IReadOnlyList<CookOutlineTopicPayload> Topics { get; init; } = [];
    public IReadOnlyList<GlossaryEntryPayload> Glossary { get; init; } = [];
    public IReadOnlyList<FormulaSheetEntryPayload> FormulaSheet { get; init; } = [];
    /// <summary>由规划模型从指定样卷提取，须经过来源复核和大纲审批。</summary>
    public ExamTemplatePayload? ExamTemplate { get; init; }
}

/// <summary><c>submit_lesson</c> 工具提交的单主题课程草稿。</summary>
public sealed record CookDraftLessonPayload
{
    public required string TopicId { get; init; }
    public IReadOnlyList<LessonPayload> Lessons { get; init; } = [];
    public Dictionary<string, CitationPayload> Citations { get; init; } = [];
}

/// <summary><c>submit_exercises</c> 工具提交的单主题练习草稿。</summary>
public sealed record CookDraftExercisesPayload
{
    public required string TopicId { get; init; }
    public IReadOnlyList<ExercisePayload> Exercises { get; init; } = [];
    public Dictionary<string, CitationPayload> Citations { get; init; } = [];
}

/// <summary><c>submit_cards</c> 工具提交的单主题闪卡草稿。</summary>
public sealed record CookDraftCardsPayload
{
    public required string TopicId { get; init; }
    public IReadOnlyList<CardPayload> Cards { get; init; } = [];
    public Dictionary<string, CitationPayload> Citations { get; init; } = [];
}

/// <summary><c>submit_answer</c> 独立审题角色提交的解答草稿。</summary>
public sealed record CookDraftAnswerPayload
{
    public required string ExerciseId { get; init; }
    public required string Answer { get; init; }
    public string? ReasoningSummary { get; init; }
}

/// <summary><c>submit_verdict</c> 裁判角色提交的裁决草稿。</summary>
public sealed record CookDraftVerdictPayload
{
    public required string ExerciseId { get; init; }
    /// <summary>裁决状态：<c>verified</c> / <c>corrected</c> / <c>disputed</c>。</summary>
    public required string Status { get; init; }
    public string? CorrectedAnswer { get; init; }
    public string? Reason { get; init; }
}

/// <summary>规划前的读取位置。标题供课程库展示，定位使用资料编号和原页号，校对内容仍由各自的 source.json 保存。</summary>
/// <remarks>每次保存（含只改正文）都递增 Revision，避免较早打开的窗口覆盖更新的校对。</remarks>
public sealed record SourceReviewBookmark(string Title, string SourceId, int PageNumber, DateTimeOffset SavedAtUtc, long Revision = 0);

/// <summary>检查期间可能解除引用的附件。保留初始原件、字幕和裁剪图摘要，以便多次保存后仍可安全放弃。</summary>
/// <remarks>仅用于确认本机草稿的文件归属，不提供给检索、模型或课包导出。</remarks>
public sealed record SourceReviewAttachments(SourceOriginalPayload? Original, SourceOriginalPayload? CompanionSubtitle,
    IReadOnlyDictionary<string, string> CropHashes);

/// <summary>仅供恢复编辑的大纲输入，允许标题尚未填完。版本绑定原规划，规模可以是尚未请求重新规划的选择。</summary>
/// <remarks>不含模型的术语、公式、样卷正文或封面。不能把编辑记录当成模型提交或用户批准。</remarks>
public sealed record OutlineEditsPayload(string Revision, string CourseTitle, IReadOnlyList<CookOutlineTopicPayload> Topics,
    bool UseExamTemplate, string ScaleTier);

/// <summary>课程生成任务持久化清单（<c>runs/&lt;runId&gt;/run.json</c>）。</summary>
public sealed record CookRunRecordPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string RunId { get; init; }
    public required string CourseId { get; init; }
    public string ScaleTier { get; init; } = LearnFastDomainConstants.CourseScales.Compact;
    /// <summary>用户指定的考试自然日。旧检查点可省略。仅宿主调度使用，不进入模型输入。</summary>
    public DateOnly? ExamDate { get; init; }
    public string PromptVersion { get; init; } = "p1";
    public string AlgorithmVersion { get; init; } = "a1";
    public string ModelVersionDigest { get; init; } = "unknown";
    public string EndReason { get; init; } = LearnFastDomainConstants.RunEndReasons.Running;
    public bool OutlineApproved { get; init; }
    public string? StartedAtUtc { get; init; }
    public string? CompletedAtUtc { get; init; }
    public string? PauseReason { get; init; }
    public Dictionary<string, string> UnitReuseKeys { get; init; } = [];
    public Dictionary<string, string> UnitStatuses { get; init; } = [];
    /// <summary>尚未通过的生成单元。只保存定位信息和稳定原因码，禁止保存供应商响应及题面。</summary>
    public IReadOnlyList<CookUnitIssue> UnitIssues { get; init; } = [];
    /// <summary>已在本次运行写入课程清单的主题。旧检查点可缺省。</summary>
    public IReadOnlyList<string>? ReadyTopicIds { get; init; }
    public string? Stage { get; init; }
    public IReadOnlyList<string> SourceIds { get; init; } = [];
    /// <summary>仅在等待首次读取检查时存在。开始规划后由编排器用实际进度替换，不能作为模型或大纲授权。</summary>
    public SourceReviewBookmark? SourceReview { get; init; }
    /// <summary>首次检查最后写入的各份清单摘要。清理本机草稿时要比对，不能把后来替换的资料一起删除。</summary>
    public IReadOnlyDictionary<string, string>? ReviewFileHashes { get; init; }
    /// <summary>规划后重新校对资料的书签。只恢复编辑位置，不具备首次检查草稿的可删除权限。重新规划后清除。</summary>
    public SourceReviewBookmark? SourceEdits { get; init; }
    /// <summary>按资料编号保存可解除引用的附件。未包含这项的检查点只能按现有资料清单清理。</summary>
    public IReadOnlyDictionary<string, SourceReviewAttachments>? ReviewAttachments { get; init; }
    public CookOutlinePayload? ApprovedOutline { get; init; }
    public OutlineEditsPayload? OutlineEdits { get; init; }
    /// <summary>已批准并保存的封面。恢复只读本地图片，不保留描述，也不重新请求生图。</summary>
    public string? CoverSha256 { get; init; }

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>一次写作、盲审或装配的失败定位。允许从对应大纲条目重试或移除整个主题。</summary>
public sealed record CookUnitIssue(string TopicId, string UnitId, string Kind, string Reason, string? ExerciseId = null);

/// <summary>写作检查点、事件订阅和进度恢复共用同一套稳定的单元编号。</summary>
public static class CookUnitId
{
    public static string ForTopic(string topicId, string kind) => $"topic:{topicId}:{kind}";

    public static string? TopicOf(string key)
    {
        const string prefix = "topic:";
        if (!key.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var end = key.LastIndexOf(':');
        return end > prefix.Length ? key[prefix.Length..end] : null;
    }
}

/// <summary>同一波次的草稿、证据与复用键一起替换，避免取消时把不同波次的内容拼到一起。</summary>
public sealed record CookDraftCheckpoint(
    Dictionary<string, TopicFilePayload> Topics,
    Dictionary<string, CitationPayload> Citations,
    Dictionary<string, string> ReuseKeys,
    Dictionary<string, string> Statuses)
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
}

/// <summary>按角色累计的 Token 与费用汇总（<c>runs/&lt;runId&gt;/usage.json</c>）。</summary>
public sealed record CookRoleUsagePayload(int Calls, long InputTokens, long OutputTokens, long CachedInputTokens);

/// <summary>单次课程生成任务的总 Token 与费用汇总（<c>runs/&lt;runId&gt;/usage.json</c>）。</summary>
public sealed record CookUsageSummaryPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string RunId { get; init; }
    public string PriceSource { get; init; } = LearnFastDomainConstants.PriceSources.Unknown;
    public long TotalInputTokens { get; init; }
    public long TotalOutputTokens { get; init; }
    public long TotalCachedInputTokens { get; init; }
    public decimal? KnownCostSpent { get; init; }
    public Dictionary<string, decimal> DailyCosts { get; init; } = new(StringComparer.Ordinal);
    public bool HasUnknownPriceUsage { get; init; }
    public Dictionary<string, CookRoleUsagePayload> ByRole { get; init; } = [];

    [JsonExtensionData]
    public Dictionary<string, JsonElement>? ExtraFields { get; init; }
}

/// <summary>课程生成事件日志条目（<c>runs/&lt;runId&gt;/events.jsonl</c>）。</summary>
public sealed record CookEventLogEntryPayload(
    long Sequence,
    string Channel,
    string RunId,
    string? RunKey,
    string Kind,
    string PayloadJson,
    string TimestampUtc);
