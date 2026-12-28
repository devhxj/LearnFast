using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Events;
using LearnFast.Core.Capabilities;

namespace LearnFast.Core.Abstractions;

/// <summary>供应商明确返回了额度、认证等不可重试错误时优先采用其语义，即使同样使用 HTTP 429。</summary>
public interface IModelRequestFailure
{
    bool IsRateLimit { get; }
    TimeSpan? RetryAfter => null;
}

/// <summary>
/// 单个代理角色（规划、写课、写练、审题、裁判）的执行契约，供 Infrastructure 编排层解耦调用 Agent 层。
/// </summary>
public interface ICookRoleRunner
{
    Task<AgentRunOutcome> RunAsync(
        CookRoleRequest request,
        Action<CookAgentEventPayload>? onEvent,
        CancellationToken cancellationToken);
}

/// <summary>代理角色单次执行入参。</summary>
public sealed record CookRoleRequest
{
    public required string RunId { get; init; }
    public required string RunKey { get; init; }
    public required string RoleName { get; init; }
    public required string Instructions { get; init; }
    public required string UserPrompt { get; init; }
    public required CapabilityProfile Capabilities { get; init; }
    public int MaxIterations { get; init; } = 8;
    public int MaxOutputTokens { get; init; } = 2_048;
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(2);
}

/// <summary>进程内事件总线接收端，由 App 层实现并在非界面线程发事件时自动切回 UI 线程。</summary>
public interface IBridgeEventSink
{
    void Publish<TPayload>(string channel, TPayload payload);
}
