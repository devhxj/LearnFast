using System.Text;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Events;
using LearnFast.Core.Abstractions;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Harness;

/// <summary>
/// 基于 MAF <see cref="HarnessAgent"/> 的单角色执行器。
/// </summary>
/// <remarks>
/// 统一把超时、取消、达到轮次上限与正常完成映射到 <see cref="LearnFastDomainConstants.RunEndReasons"/>，
/// 与真正的异常失败（<c>failed</c>）严格分离；并汇总输入、输出与前缀缓存 Token 用量。
/// </remarks>
public sealed class MafCookRoleRunner : ICookRoleRunner
{
    private readonly Func<IChatClient> _chatClientFactory;
    private readonly IReadOnlyList<AITool> _tools;

    public MafCookRoleRunner(Func<IChatClient> chatClientFactory, IReadOnlyList<AITool>? tools = null)
    {
        ArgumentNullException.ThrowIfNull(chatClientFactory);
        _chatClientFactory = chatClientFactory;
        _tools = tools ?? [];
    }

    public async Task<AgentRunOutcome> RunAsync(
        CookRoleRequest request,
        Action<CookAgentEventPayload>? onEvent,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var guarded = new GuardedChatClient(_chatClientFactory(), request.Capabilities.ContextWindowTokens);
        var chatOptions = new ChatOptions
        {
            MaxOutputTokens = request.MaxOutputTokens,
            Tools = request.Capabilities.SupportsTools && _tools.Count > 0 ? _tools.ToList() : null
        };

        var agent = HarnessAgentFactory.CreateCookRoleAgent(
            guarded,
            request.RoleName,
            request.Instructions,
            chatOptions,
            request.MaxIterations);

        using var timeoutCts = new CancellationTokenSource(request.Timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        var sequence = 0L;
        var textBuilder = new StringBuilder();
        var toolCallsExecuted = 0;
        var iterationsEstimate = 0;

        try
        {
            await foreach (var update in agent.RunStreamingAsync(request.UserPrompt, cancellationToken: linkedCts.Token).ConfigureAwait(false))
            {
                foreach (var content in update.Contents)
                {
                    switch (content)
                    {
                        case TextContent text when !string.IsNullOrEmpty(text.Text):
                            textBuilder.Append(text.Text);
                            onEvent?.Invoke(new CookAgentEventPayload(
                                request.RunId, request.RunKey, Interlocked.Increment(ref sequence), "text", text.Text));
                            break;
                        case FunctionCallContent call:
                            iterationsEstimate++;
                            onEvent?.Invoke(new CookAgentEventPayload(
                                request.RunId, request.RunKey, Interlocked.Increment(ref sequence), "tool_call", call.Name, call.Name));
                            break;
                        case FunctionResultContent result:
                            toolCallsExecuted++;
                            onEvent?.Invoke(new CookAgentEventPayload(
                                request.RunId,
                                request.RunKey,
                                Interlocked.Increment(ref sequence),
                                "tool_result",
                                result.Result?.ToString() ?? string.Empty));
                            break;
                    }
                }
            }

            // 若迭代计数达到上限且截断或未收束，按 max_iterations 标记（非异常）。
            var endReason = iterationsEstimate >= request.MaxIterations
                ? LearnFastDomainConstants.RunEndReasons.MaxIterations
                : LearnFastDomainConstants.RunEndReasons.Completed;

            onEvent?.Invoke(new CookAgentEventPayload(
                request.RunId, request.RunKey, Interlocked.Increment(ref sequence), "end", endReason, EndReason: endReason));

            return new AgentRunOutcome
            {
                RunId = request.RunId,
                RunKey = request.RunKey,
                EndReason = endReason,
                FinalText = textBuilder.ToString(),
                IterationsUsed = Math.Max(1, iterationsEstimate),
                InputTokens = guarded.InputTokens,
                OutputTokens = guarded.OutputTokens,
                CachedInputTokens = guarded.CachedInputTokens,
                ToolCallsExecuted = toolCallsExecuted,
                TruncatedToolCallsRejected = guarded.TruncatedToolCallsRejected,
                ContextTrimCount = guarded.ContextTrimCount
            };
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            return BuildNonErrorOutcome(request, LearnFastDomainConstants.RunEndReasons.Timeout, textBuilder, guarded, iterationsEstimate, toolCallsExecuted, onEvent, ref sequence);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return BuildNonErrorOutcome(request, LearnFastDomainConstants.RunEndReasons.Cancelled, textBuilder, guarded, iterationsEstimate, toolCallsExecuted, onEvent, ref sequence);
        }
        catch (Exception ex)
        {
            return new AgentRunOutcome
            {
                RunId = request.RunId,
                RunKey = request.RunKey,
                EndReason = LearnFastDomainConstants.RunEndReasons.Failed,
                FinalText = textBuilder.ToString(),
                IterationsUsed = iterationsEstimate,
                InputTokens = guarded.InputTokens,
                OutputTokens = guarded.OutputTokens,
                CachedInputTokens = guarded.CachedInputTokens,
                ToolCallsExecuted = toolCallsExecuted,
                TruncatedToolCallsRejected = guarded.TruncatedToolCallsRejected,
                ContextTrimCount = guarded.ContextTrimCount,
                ErrorMessage = ex.Message
            };
        }
    }

    private static AgentRunOutcome BuildNonErrorOutcome(
        CookRoleRequest request,
        string endReason,
        StringBuilder textBuilder,
        GuardedChatClient guarded,
        int iterations,
        int toolCalls,
        Action<CookAgentEventPayload>? onEvent,
        ref long sequence)
    {
        onEvent?.Invoke(new CookAgentEventPayload(
            request.RunId, request.RunKey, Interlocked.Increment(ref sequence), "end", endReason, EndReason: endReason));

        return new AgentRunOutcome
        {
            RunId = request.RunId,
            RunKey = request.RunKey,
            EndReason = endReason,
            FinalText = textBuilder.ToString(),
            IterationsUsed = iterations,
            InputTokens = guarded.InputTokens,
            OutputTokens = guarded.OutputTokens,
            CachedInputTokens = guarded.CachedInputTokens,
            ToolCallsExecuted = toolCalls,
            TruncatedToolCallsRejected = guarded.TruncatedToolCallsRejected,
            ContextTrimCount = guarded.ContextTrimCount
        };
    }
}
