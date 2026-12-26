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

        // 无工具调用模型回退路径：宿主预检检索证据包（包进防注入围栏）+ 最多 3 轮带完整证据与超时守卫的 JSON 修复循环。
        using var timeoutCts = new CancellationTokenSource(request.Timeout);
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        string evidenceBlock;
        if (!string.IsNullOrWhiteSpace(readCallbacks.PrepackedEvidenceText))
        {
            evidenceBlock = readCallbacks.PrepackedEvidenceText;
        }
        else
        {
            var searchQuery = request.UserPrompt.Length > 64 ? request.UserPrompt[..64] : request.UserPrompt;
            var (evidenceJson, citationIds) = await readCallbacks.SearchSourcesAsync(searchQuery, linkedCts.Token).ConfigureAwait(false);
            session.AllowCitations(citationIds);
            evidenceBlock = LearnFast.Core.Cook.ReuseKeyCalculator.WrapUntrustedSourceFence("prepacked_sources", evidenceJson);
        }

        using var guarded = new GuardedChatClient(_chatClientFactory(), request.Capabilities.ContextWindowTokens);
        var sequence = 0L;
        string? lastFeedback = null;
        string? lastRejectedDraft = null;
        var finalText = string.Empty;

        for (var round = 1; round <= DefaultMaxRepairRounds; round++)
        {
            linkedCts.Token.ThrowIfCancellationRequested();
            var prompt = lastFeedback is null
                ? $"{request.UserPrompt}\n\n预打包证据：\n{evidenceBlock}\n\n请直接输出包含完整 JSON 的 ```json 代码块，不调用工具。"
                : $"{request.UserPrompt}\n\n预打包证据：\n{evidenceBlock}\n\n上一轮提交未通过宿主校验：\n{lastFeedback}\n\n上一轮出错草稿片段：\n{lastRejectedDraft}\n\n请修正后重新输出完整 JSON 代码块。";

            var messages = new[]
            {
                new ChatMessage(ChatRole.System, request.Instructions),
                new ChatMessage(ChatRole.User, prompt)
            };

            try
            {
                var resp = await guarded.GetResponseAsync(messages, new ChatOptions { MaxOutputTokens = request.MaxOutputTokens }, linkedCts.Token).ConfigureAwait(false);
                if (resp.FinishReason == ChatFinishReason.Length)
                {
                    lastFeedback = "输出被长度上限截断，请缩短后重新输出完整 JSON。";
                    lastRejectedDraft = null;
                    session.RecordValidationRejection();
                    continue;
                }

                finalText = resp.Text ?? string.Empty;
                onEvent?.Invoke(new CookAgentEventPayload(request.RunId, request.RunKey, Interlocked.Increment(ref sequence), "text", finalText));

                var extracted = AgentToolHelpers.ExtractJsonBlock(finalText, fallbackToBraces: true);
                var (accepted, validationReply) = CookToolRegistry.ValidateAndAcceptSubmissionCore(submitToolName, extracted, session, _validator, _baseManifest);
                if (accepted)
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
                lastRejectedDraft = extracted.Length > 1200 ? extracted[..1200] + "…" : extracted;
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
            {
                return new AgentRunOutcome
                {
                    RunId = request.RunId,
                    RunKey = request.RunKey,
                    EndReason = LearnFastDomainConstants.RunEndReasons.Timeout,
                    IterationsUsed = round,
                    InputTokens = guarded.InputTokens,
                    OutputTokens = guarded.OutputTokens,
                    CachedInputTokens = guarded.CachedInputTokens
                };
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
}
