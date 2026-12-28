namespace LearnFast.Contracts.Cook;

/// <summary>
/// 代理角色单次执行结果与结束原因。
/// </summary>
/// <remarks>
/// 结束原因取自 <see cref="LearnFastDomainConstants.RunEndReasons"/>，
/// 其中正常完成、轮次上限、超时与取消不属于异常路径。
/// </remarks>
public sealed record AgentRunOutcome
{
    public required string RunId { get; init; }
    public required string RunKey { get; init; }
    public required string EndReason { get; init; }
    public string FinalText { get; init; } = string.Empty;
    public int IterationsUsed { get; init; }
    public int InputTokens { get; init; }
    public int OutputTokens { get; init; }
    public int CachedInputTokens { get; init; }
    public int ToolCallsExecuted { get; init; }
    public int TruncatedToolCallsRejected { get; init; }
    public int ContextTrimCount { get; init; }
    public string? ErrorMessage { get; init; }
    /// <summary>供应商通过 Retry-After 给出的最短等待时间，仅限流结果使用。</summary>
    public TimeSpan? RetryAfter { get; init; }
}

/// <summary>MAF 工作流阶段检查点中持久化的最小状态。</summary>
public sealed record CookWorkflowCheckpointPayload
{
    public int SchemaVersion { get; init; } = LearnFastDomainConstants.CurrentCourseSchemaVersion;
    public required string RunId { get; init; }
    public required string CourseId { get; init; }
    public required string CurrentStage { get; init; }
    public bool OutlineApproved { get; init; }
    public IReadOnlyList<string> CompletedStages { get; init; } = [];
    public string? OutlineSummary { get; init; }
    public string? UpdatedAtUtc { get; init; }
}
