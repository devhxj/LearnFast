using LearnFast.Agent.Harness;
using LearnFast.Agent.Tools;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Events;
using LearnFast.Core.Abstractions;
using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Runners;

/// <summary>
/// 统一做熟角色执行器：按 <c>CapabilityProfile.SupportsTools</c> 自动分派 MAF 工具模式或无工具单次提交回退模式。
/// </summary>
/// <remarks>
/// 两条路径共用同一套 <see cref="ICourseValidator"/> 校验与最多 3 轮的修复循环；
/// 无工具模式下预先打包证据放入随机防注入围栏，解析失败或被截断的 JSON 绝不落盘。
/// </remarks>
public sealed class CookPipelineRoleRunner : ICookDraftExecutor
{
    public const int DefaultMaxRepairRounds = 3;
    private readonly Func<IChatClient> _chatClientFactory;
    private readonly ICourseValidator _validator;
    private readonly CourseManifestPayload _baseManifest;

    public CookPipelineRoleRunner(
        Func<IChatClient> chatClientFactory,
        ICourseValidator validator,
        CourseManifestPayload? baseManifest = null)
    {
        ArgumentNullException.ThrowIfNull(chatClientFactory);
        ArgumentNullException.ThrowIfNull(validator);
        _chatClientFactory = chatClientFactory;
        _validator = validator;
        _baseManifest = baseManifest ?? new CourseManifestPayload { Id = "cook", Title = "cook" };
    }

    public async Task<AgentRunOutcome> ExecuteRoleAsync(
        CookRoleRequest request,
        string submitToolName,
        ICookDraftSession session,
        CookReadOnlyToolCallbacks readCallbacks,
        Action<CookAgentEventPayload>? onEvent,
        CancellationToken cancellationToken)
    {
        if (request.Capabilities.SupportsTools)
        {
            var tools = CookToolRegistry.BuildToolsForRole(submitToolName, session, readCallbacks, _validator, _baseManifest);
            var runner = new MafCookRoleRunner(_chatClientFactory, tools);
            return await runner.RunAsync(request, onEvent, cancellationToken).ConfigureAwait(false);
        }

        // 无工具调用模型回退路径：宿主预检检索证据包 + 最多 3 轮单次 JSON 修复循环。
        var (evidenceJson, citationIds) = await readCallbacks.SearchSourcesAsync("核心概念", cancellationToken).ConfigureAwait(false);
        session.AllowCitations(citationIds);

        var guarded = new GuardedChatClient(_chatClientFactory(), request.Capabilities.ContextWindowTokens);
        var sequence = 0L;
        string? lastFeedback = null;
        var finalText = string.Empty;

        for (var round = 1; round <= DefaultMaxRepairRounds; round++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var prompt = lastFeedback is null
                ? $"{request.UserPrompt}\n\n预打包证据：\n{readCallbacks.PrepackedEvidenceText ?? evidenceJson}\n\n请直接输出包含完整 JSON 的 ```json 代码块，不调用工具。"
                : $"{request.UserPrompt}\n\n上一轮提交未通过宿主校验，请修正后重新输出完整 JSON 代码块：\n{lastFeedback}";

            var messages = new[]
            {
                new ChatMessage(ChatRole.System, request.Instructions),
                new ChatMessage(ChatRole.User, prompt)
            };

            try
            {
                var resp = await guarded.GetResponseAsync(messages, new ChatOptions { MaxOutputTokens = request.MaxOutputTokens }, cancellationToken).ConfigureAwait(false);
                if (resp.FinishReason == ChatFinishReason.Length)
                {
                    lastFeedback = "输出被长度上限截断，请缩短后重新输出完整 JSON。";
                    session.RecordValidationRejection();
                    continue;
                }

                finalText = resp.Text ?? string.Empty;
                onEvent?.Invoke(new CookAgentEventPayload(request.RunId, request.RunKey, Interlocked.Increment(ref sequence), "text", finalText));

                var extracted = ExtractJsonBlock(finalText);
                var validationReply = CookToolRegistry.ValidateAndAcceptSubmission(submitToolName, extracted, session, _validator, _baseManifest);
                if (validationReply.Contains("\"accepted\":true", StringComparison.OrdinalIgnoreCase))
                {
                    onEvent?.Invoke(new CookAgentEventPayload(request.RunId, request.RunKey, Interlocked.Increment(ref sequence), "end", LearnFastDomainConstants.RunEndReasons.Completed, EndReason: LearnFastDomainConstants.RunEndReasons.Completed));
                    return new AgentRunOutcome
                    {
                        RunId = request.RunId,
                        RunKey = request.RunKey,
                        EndReason = LearnFastDomainConstants.RunEndReasons.Completed,
                        FinalText = finalText,
                        IterationsUsed = round,
                        InputTokens = guarded.InputTokens,
                        OutputTokens = guarded.OutputTokens,
                        CachedInputTokens = guarded.CachedInputTokens,
                        ContextTrimCount = guarded.ContextTrimCount
                    };
                }

                lastFeedback = validationReply;
            }
            catch (OperationCanceledException)
            {
                return new AgentRunOutcome
                {
                    RunId = request.RunId,
                    RunKey = request.RunKey,
                    EndReason = LearnFastDomainConstants.RunEndReasons.Cancelled,
                    IterationsUsed = round,
                    InputTokens = guarded.InputTokens,
                    OutputTokens = guarded.OutputTokens,
                    CachedInputTokens = guarded.CachedInputTokens
                };
            }
            catch (Exception ex)
            {
                return new AgentRunOutcome
                {
                    RunId = request.RunId,
                    RunKey = request.RunKey,
                    EndReason = LearnFastDomainConstants.RunEndReasons.Failed,
                    IterationsUsed = round,
                    InputTokens = guarded.InputTokens,
                    OutputTokens = guarded.OutputTokens,
                    CachedInputTokens = guarded.CachedInputTokens,
                    ErrorMessage = ex.Message
                };
            }
        }

        return new AgentRunOutcome
        {
            RunId = request.RunId,
            RunKey = request.RunKey,
            EndReason = LearnFastDomainConstants.RunEndReasons.MaxIterations,
            FinalText = finalText,
            IterationsUsed = DefaultMaxRepairRounds,
            InputTokens = guarded.InputTokens,
            OutputTokens = guarded.OutputTokens,
            CachedInputTokens = guarded.CachedInputTokens,
            ErrorMessage = lastFeedback
        };
    }

    private static string ExtractJsonBlock(string text)
    {
        var start = text.IndexOf("```json", StringComparison.OrdinalIgnoreCase);
        if (start >= 0)
        {
            start += 7;
            var end = text.IndexOf("```", start, StringComparison.Ordinal);
            if (end > start)
            {
                return text[start..end].Trim();
            }
        }

        var firstBrace = text.IndexOf('{');
        var lastBrace = text.LastIndexOf('}');
        return firstBrace >= 0 && lastBrace > firstBrace
            ? text[firstBrace..(lastBrace + 1)]
            : text.Trim();
    }
}
