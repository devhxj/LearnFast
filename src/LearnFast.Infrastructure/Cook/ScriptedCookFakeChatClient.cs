using System.Runtime.CompilerServices;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Infrastructure.Llm;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Cook;

/// <summary>
/// 面向完整做熟流水线（G7 / <c>LEARNFAST_FAKE_AI=1</c>）的角色感知脚本化 <see cref="IChatClient"/> 工厂。
/// </summary>
/// <remarks>
/// 根据系统角色与可用工具列表自动发射真实工具调用序列（<c>search_sources</c> → <c>submit_*</c>），
/// 或在无工具模式下返回围栏 JSON；支持注入「首次提交故意非法以触发修复循环」、限流 429 与流式延迟。
/// </remarks>
public sealed class ScriptedCookFakeChatClient : IChatClient
{
    private readonly string _citationId;
    private readonly string _sourceId;
    private readonly string _quote;
    private readonly TimeSpan _chunkDelay;
    private readonly bool _injectInvalidFirstDraft;
    private readonly int _injectRateLimitAtCall;
    private int _callCounter;
    private int _invalidInjected;

    public ScriptedCookFakeChatClient(
        string citationId,
        string sourceId,
        string quote,
        TimeSpan? chunkDelay = null,
        bool injectInvalidFirstDraft = false,
        int injectRateLimitAtCall = -1)
    {
        _citationId = citationId;
        _sourceId = sourceId;
        _quote = quote;
        _chunkDelay = chunkDelay ?? TimeSpan.Zero;
        _injectInvalidFirstDraft = injectInvalidFirstDraft;
        _injectRateLimitAtCall = injectRateLimitAtCall;
    }

    public int TotalCalls => Volatile.Read(ref _callCounter);
    public ChatClientMetadata Metadata { get; } = new("LearnFast.ScriptedFakeAI", null, "fake-cook-baseline");

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var list = new List<ChatResponseUpdate>();
        await foreach (var u in GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
        {
            list.Add(u);
        }

        var contents = list.SelectMany(u => u.Contents).Where(c => c is not UsageContent).ToList();
        var usage = list.SelectMany(u => u.Contents).OfType<UsageContent>().LastOrDefault()?.Details;
        var finish = list.LastOrDefault(u => u.FinishReason is not null)?.FinishReason ?? ChatFinishReason.Stop;
        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
        {
            FinishReason = finish,
            Usage = usage,
            ModelId = "fake-cook-baseline"
        };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var callIndex = Interlocked.Increment(ref _callCounter);
        cancellationToken.ThrowIfCancellationRequested();

        if (_injectRateLimitAtCall > 0 && callIndex == _injectRateLimitAtCall)
        {
            throw new LlmRateLimitException("模拟供应商限流 (429)。");
        }

        if (_chunkDelay > TimeSpan.Zero)
        {
            await Task.Delay(_chunkDelay, cancellationToken).ConfigureAwait(false);
        }

        var msgList = messages.ToList();
        // MAF HarnessAgent 将 HarnessInstructions 放在 ChatOptions.Instructions，非工具路径则放在 System 消息中；两处一并合并读取。
        var systemPrompt = string.Join('\n',
            new[] { options?.Instructions }
                .Concat(msgList.Where(m => m.Role == ChatRole.System).Select(m => m.Text))
                .Where(s => !string.IsNullOrWhiteSpace(s)));
        var userPrompt = string.Join('\n', msgList.Where(m => m.Role == ChatRole.User).Select(m => m.Text));
        var hasToolResults = msgList.Any(m => m.Role == ChatRole.Tool);
        var toolNames = options?.Tools?.OfType<AIFunction>().Select(f => f.Name).ToHashSet(StringComparer.Ordinal)
            ?? new HashSet<string>(StringComparer.Ordinal);

        var usage = new UsageDetails { InputTokenCount = 120, OutputTokenCount = 60, CachedInputTokenCount = 48 };

        // 无工具模式：直接返回 JSON 代码块。
        if (toolNames.Count == 0)
        {
            var json = BuildSingleShotJson(systemPrompt, userPrompt);
            yield return new ChatResponseUpdate(ChatRole.Assistant, $"```json\n{json}\n```");
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]) { FinishReason = ChatFinishReason.Stop };
            yield break;
        }

        var toolResults = msgList
            .Where(m => m.Role == ChatRole.Tool)
            .SelectMany(m => m.Contents.OfType<FunctionResultContent>())
            .ToList();
        var lastResult = toolResults.LastOrDefault()?.Result?.ToString() ?? string.Empty;

        // 工具模式下若上一次 submit_* 已通过宿主校验，则收束回合。
        if (lastResult.Contains("\"accepted\":true", StringComparison.OrdinalIgnoreCase))
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, "已提交并通过宿主校验。");
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]) { FinishReason = ChatFinishReason.Stop };
            yield break;
        }

        // 先执行一次只读 search_sources，将真实证据纳入当前回合允许集（模拟不变量 2）。
        if (!hasToolResults && toolNames.Contains("search_sources"))
        {
            yield return new ChatResponseUpdate(
                ChatRole.Assistant,
                [new FunctionCallContent($"search-{callIndex}", "search_sources", new Dictionary<string, object?> { ["query"] = "核心概念" })]);
            yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]) { FinishReason = ChatFinishReason.ToolCalls };
            yield break;
        }

        var (toolName, payloadJson) = BuildSubmitCall(systemPrompt, userPrompt, toolNames);
        yield return new ChatResponseUpdate(
            ChatRole.Assistant,
            [new FunctionCallContent($"submit-{callIndex}", toolName, new Dictionary<string, object?> { ["payload_json"] = payloadJson })]);
        yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]) { FinishReason = ChatFinishReason.ToolCalls };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }

    private string BuildSingleShotJson(string systemPrompt, string userPrompt) =>
        BuildSubmitCall(systemPrompt, userPrompt, new HashSet<string>(StringComparer.Ordinal)
        {
            "submit_outline", "submit_lesson", "submit_exercises", "submit_cards", "submit_answer", "submit_verdict"
        }).PayloadJson;

    private (string ToolName, string PayloadJson) BuildSubmitCall(string systemPrompt, string userPrompt, HashSet<string> toolNames)
    {
        var topicId = ExtractTag(userPrompt, "topic_id") ?? "t01";
        var exerciseId = ExtractTag(userPrompt, "exercise_id") ?? $"{topicId}-e1";

        if (systemPrompt.Contains("[role:planner]", StringComparison.OrdinalIgnoreCase) && toolNames.Contains("submit_outline"))
        {
            var outline = new CookOutlinePayload
            {
                CourseTitle = "三角函数导学",
                Summary = "基于已确认资料生成两主题课程大纲。",
                Topics =
                [
                    new CookOutlineTopicPayload { Id = "t01", Title = "参考角基础", Weight = 3, EstimatedMinutes = 20, SourceRefs = [_citationId] },
                    new CookOutlineTopicPayload { Id = "t02", Title = "单位圆应用", Weight = 4, EstimatedMinutes = 25, PrereqTopicIds = ["t01"], SourceRefs = [_citationId] }
                ],
                Glossary = [new GlossaryEntryPayload("参考角", "终边与 x 轴所夹的锐角。")],
                FormulaSheet = [new FormulaSheetEntryPayload("f01", "参考角公式", @"\theta_r = 180^\circ - \theta", null, [_citationId])]
            };
            return ("submit_outline", JsonSerializer.Serialize(outline, ContractsJsonContext.Default.CookOutlinePayload));
        }

        if (systemPrompt.Contains("[role:lesson_writer]", StringComparison.OrdinalIgnoreCase) && toolNames.Contains("submit_lesson"))
        {
            var useBadCitation = _injectInvalidFirstDraft && Interlocked.CompareExchange(ref _invalidInjected, 1, 0) == 0;
            var refId = useBadCitation ? "unauthorized_ref_999" : _citationId;
            var draft = new CookDraftLessonPayload
            {
                TopicId = topicId,
                Lessons =
                [
                    new LessonPayload
                    {
                        Id = $"{topicId}-l01",
                        Title = $"{topicId} 核心讲解",
                        Steps =
                        [
                            [
                                new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Heading, Text = "核心概念" },
                                new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Text, Markdown = "本节依据资料讲解核心概念。", Refs = [refId] }
                            ]
                        ]
                    }
                ],
                Citations = new() { [_citationId] = NewCitation() }
            };
            return ("submit_lesson", JsonSerializer.Serialize(draft, ContractsJsonContext.Default.CookDraftLessonPayload));
        }

        if (systemPrompt.Contains("[role:exercise_writer]", StringComparison.OrdinalIgnoreCase) && toolNames.Contains("submit_exercises"))
        {
            var draft = new CookDraftExercisesPayload
            {
                TopicId = topicId,
                Exercises =
                [
                    new ExercisePayload
                    {
                        Id = $"{topicId}-e1",
                        Type = LearnFastDomainConstants.ExerciseTypes.Numeric,
                        TopicId = topicId,
                        Difficulty = 2,
                        Prompt = $"[{topicId}] 150° 的参考角是多少度？",
                        Answer = ParseClonedJson("30"),
                        Tolerance = 0.01,
                        IsApproximateData = true,
                        Hints = ["先判断所在象限。"],
                        Solution = "第二象限参考角为 180° - 150° = 30°。",
                        Refs = [_citationId]
                    }
                ],
                Citations = new() { [_citationId] = NewCitation() }
            };
            return ("submit_exercises", JsonSerializer.Serialize(draft, ContractsJsonContext.Default.CookDraftExercisesPayload));
        }

        if (systemPrompt.Contains("[role:card_writer]", StringComparison.OrdinalIgnoreCase) && toolNames.Contains("submit_cards"))
        {
            var draft = new CookDraftCardsPayload
            {
                TopicId = topicId,
                Cards = [new CardPayload { Id = $"{topicId}-k1", TopicId = topicId, Front = $"{topicId} 参考角定义", Back = "终边与 x 轴所夹锐角。", Refs = [_citationId] }],
                Citations = new() { [_citationId] = NewCitation() }
            };
            return ("submit_cards", JsonSerializer.Serialize(draft, ContractsJsonContext.Default.CookDraftCardsPayload));
        }

        if (systemPrompt.Contains("[role:reviewer]", StringComparison.OrdinalIgnoreCase) && toolNames.Contains("submit_answer"))
        {
            var answer = new CookDraftAnswerPayload { ExerciseId = exerciseId, Answer = "30", ReasoningSummary = "180 - 150 = 30。" };
            return ("submit_answer", JsonSerializer.Serialize(answer, ContractsJsonContext.Default.CookDraftAnswerPayload));
        }

        if (systemPrompt.Contains("[role:referee]", StringComparison.OrdinalIgnoreCase) && toolNames.Contains("submit_verdict"))
        {
            var verdict = new CookDraftVerdictPayload { ExerciseId = exerciseId, Status = "verified", Reason = "依据资料核对无误。" };
            return ("submit_verdict", JsonSerializer.Serialize(verdict, ContractsJsonContext.Default.CookDraftVerdictPayload));
        }

        return ("submit_answer", JsonSerializer.Serialize(new CookDraftAnswerPayload { ExerciseId = exerciseId, Answer = "30" }, ContractsJsonContext.Default.CookDraftAnswerPayload));
    }

    private CitationPayload NewCitation() => new()
    {
        SourceId = _sourceId,
        Locator = new SourceLocatorPayload { Kind = "page", Page = 1 },
        Quote = _quote
    };

    private static string? ExtractTag(string text, string key)
    {
        var marker = $"[{key}:";
        var start = text.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (start < 0) return null;
        start += marker.Length;
        var end = text.IndexOf(']', start);
        return end > start ? text[start..end].Trim() : null;
    }

    private static JsonElement ParseClonedJson(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.Clone();
    }
}
