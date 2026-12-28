using System.Runtime.CompilerServices;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Core.Validation;
using LearnFast.Contracts.Serialization;
using LearnFast.Infrastructure.Llm;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Cook;

/// <summary>
/// 面向完整课程生成流程（G7 / <c>LEARNFAST_FAKE_AI=1</c>）的角色感知脚本化 <see cref="IChatClient"/> 工厂。
/// </summary>
/// <remarks>
/// 根据系统角色与可用工具列表自动发射真实工具调用序列（<c>search_sources</c> → <c>submit_*</c>），
/// 或在无工具模式下返回围栏 JSON；支持注入「首次提交故意非法以触发修复循环」、限流 429 与流式延迟。
/// </remarks>
public sealed partial class ScriptedCookFakeChatClient : IChatClient
{
    private readonly TimeSpan _chunkDelay;
    private readonly bool _injectInvalidFirstDraft;
    private readonly int _injectRateLimitAtCall;
    private int _callCounter;
    private int _invalidInjected;

    public ScriptedCookFakeChatClient(
        TimeSpan? chunkDelay = null,
        bool injectInvalidFirstDraft = false,
        int injectRateLimitAtCall = -1)
    {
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
            var json = BuildSubmitCall(systemPrompt, userPrompt, userPrompt).PayloadJson;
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

        var evidence = string.Join('\n', toolResults.Select(r => r.Result?.ToString()));
        var (toolName, payloadJson) = BuildSubmitCall(systemPrompt, userPrompt, evidence);
        if (!toolNames.Contains(toolName)) throw new InvalidOperationException("当前角色未获得对应提交工具。");
        yield return new ChatResponseUpdate(
            ChatRole.Assistant,
            [new FunctionCallContent($"submit-{callIndex}", toolName, new Dictionary<string, object?> { ["payload_json"] = payloadJson })]);
        yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]) { FinishReason = ChatFinishReason.ToolCalls };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose() { }

    // 工具模式读实际搜索返回，无工具模式读预打包证据。首个编号来自宿主，不能自行猜测第 1 页。
    private static string ReadCitation(string evidence)
    {
        foreach (var line in evidence.AsSpan().EnumerateLines())
        {
            if (line.StartsWith("[cit_", StringComparison.Ordinal) && line.IndexOf("] ", StringComparison.Ordinal) is var end && end > 1)
                return line[1..end].ToString();
        }
        throw new InvalidOperationException("未收到可引用的已确认资料。");
    }

    private (string ToolName, string PayloadJson) BuildSubmitCall(string instructions, string prompt, string evidence)
    {
        var role = ExtractTag(instructions, "role");
        var json = ContractsJsonContext.Default;
        if (role is "reviewer" or "referee")
        {
            var exerciseId = ExtractTag(prompt, "exercise_id") ?? throw new InvalidDataException("exercise_id");
            if (role == "reviewer")
                return ("submit_answer", JsonSerializer.Serialize(Solve(exerciseId, prompt), json.CookDraftAnswerPayload));
            var verdict = new CookDraftVerdictPayload { ExerciseId = exerciseId, Status = "disputed", Reason = "独立答案不一致，请核对。" };
            return ("submit_verdict", JsonSerializer.Serialize(verdict, json.CookDraftVerdictPayload));
        }

        var scale = CourseScaleProfile.Resolve(ExtractTag(instructions, "scale") ?? LearnFastDomainConstants.CourseScales.Compact);
        var citationId = ReadCitation(evidence);
        if (role == "planner")
            return ("submit_outline", JsonSerializer.Serialize(Plan(scale, citationId,
                instructions.Contains("[sample_paper]", StringComparison.Ordinal)), json.CookOutlinePayload));
        var topicId = ExtractTag(prompt, "topic_id") ?? throw new InvalidDataException("topic_id");
        if (role == "lesson_writer")
        {
            var rejectFirst = _injectInvalidFirstDraft && Interlocked.CompareExchange(ref _invalidInjected, 1, 0) == 0;
            return ("submit_lesson", JsonSerializer.Serialize(WriteLessons(topicId, scale, rejectFirst ? "unauthorized_ref" : citationId),
                json.CookDraftLessonPayload));
        }
        if (role == "exercise_writer")
            return ("submit_exercises", JsonSerializer.Serialize(WriteExercises(topicId, scale, citationId), json.CookDraftExercisesPayload));
        if (role == "card_writer")
            return ("submit_cards", JsonSerializer.Serialize(WriteCards(topicId, scale, citationId), json.CookDraftCardsPayload));
        throw new InvalidOperationException("未知的课程生成角色。");
    }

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
