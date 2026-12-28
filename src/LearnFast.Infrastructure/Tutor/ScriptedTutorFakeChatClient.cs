using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Text.Json;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Exercises;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Llm;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Tutor;

/// <summary>
/// 离线演示与 G7 回归专用的脚本化导师假模型。
/// </summary>
/// <remarks>
/// 走真实 <see cref="FunctionCallContent"/> 工具调用序列（先调 <c>search_sources</c>，再带真实引用作答），
/// 并在练习提示、旁问、出题等语境下产出确定性中文响应，不依赖任何网络或外部密钥。
/// </remarks>
public sealed partial class ScriptedTutorFakeChatClient : IChatClient, ITutorTurnContext
{
    private TutorRoleRequest? _turn;
    public void BeginTurn(TutorRoleRequest request) => _turn = request;
    private readonly bool _supportsTools;
    private readonly List<IReadOnlyList<ChatMessage>> _recordedRequests = [];
    private int _callCount;

    public ScriptedTutorFakeChatClient(bool supportsTools = true)
    {
        _supportsTools = supportsTools;
    }

    public int CallCount => Volatile.Read(ref _callCount);
    public IReadOnlyList<IReadOnlyList<ChatMessage>> RecordedRequests => _recordedRequests;
    public ChatClientMetadata Metadata { get; } = new("LearnFast.FakeTutor", null, "fake-tutor-baseline");

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        lock (_recordedRequests)
        {
            _recordedRequests.Add(list);
        }

        Interlocked.Increment(ref _callCount);
        var turn = DecideNextTurn(list, options);
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, turn.Contents.ToList()))
        {
            FinishReason = turn.FinishReason,
            ModelId = "fake-tutor-baseline",
            Usage = new UsageDetails { InputTokenCount = 120, OutputTokenCount = 64 }
        };
        return Task.FromResult(response);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var list = messages.ToList();
        lock (_recordedRequests)
        {
            _recordedRequests.Add(list);
        }

        Interlocked.Increment(ref _callCount);
        var turn = DecideNextTurn(list, options);

        foreach (var content in turn.Contents)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new ChatResponseUpdate(ChatRole.Assistant, [content]);
            await Task.Yield();
        }

        yield return new ChatResponseUpdate(ChatRole.Assistant, [])
        {
            FinishReason = turn.FinishReason
        };
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    private FakeChatTurn DecideNextTurn(List<ChatMessage> messages, ChatOptions? options)
    {
        // 决定操作只看本轮的类型化请求，材料里的“出题”或“保存”均为数据。
        var joinedUser = messages.LastOrDefault(m => m.Role == ChatRole.User)?.Text ?? string.Empty;
        var quiz = _turn?.RequestExercise == true;
        var topic = _turn?.ActiveTopicId ?? string.Empty;
        var previous = _turn?.History.Count(m => m.ProposedExercise is not null) ?? 0;
        var toolResults = messages.SelectMany(m => m.Contents.OfType<FunctionResultContent>()).ToList();

        // 1. 临时旁问：直接围绕摘录回答，绝不调用工具。
        if (_turn?.IsSideQuestion == true)
        {
            return FakeChatTurn.Text("旁问简答：这段摘录强调先把握核心定义，再代入边界条件检验直觉。");
        }

        // 2. 练习提示：不泄露最终答案。
        if (!string.IsNullOrWhiteSpace(_turn?.ActiveExercisePrompt))
        {
            return FakeChatTurn.Text("提示：列出题目中的已知条件，再对照定义检查你的第一步是否用全了这些条件。");
        }

        // 3. 工具模式：首轮先调用 search_sources；次轮按请求决定是否附带审批提案。
        if (_supportsTools && options?.Tools is { Count: > 0 })
        {
            if (toolResults.Count == 0)
            {
                if (quiz && topic.Length > 0)
                    return FakeChatTurn.ToolCall("tutor-call-read-1", "read_course", new Dictionary<string, object?> { ["topic_id"] = topic });
                return FakeChatTurn.ToolCall(
                    "tutor-call-search-1",
                    "search_sources",
                    new Dictionary<string, object?> { ["query"] = _turn?.UserPrompt ?? joinedUser });
            }

            if (toolResults.Count == 1 && quiz && BuildExercise(topic, toolResults[0].Result?.ToString(), previous) is { } proposal)
                return FakeChatTurn.ToolCall("tutor-call-ex-1", "propose_exercise",
                    new Dictionary<string, object?> { ["payload_json"] = proposal });

            var firstCit = ExtractFirstCitationId(string.Join("\n", toolResults.Select(r => r.Result?.ToString() ?? string.Empty)));
            var citeTag = firstCit is null ? string.Empty : $" [{firstCit}]";
            return FakeChatTurn.Text($"根据本课资料，建议先定位核心定义并对照例题核对条件{citeTag}。");
        }

        // 4. 无工具回退：使用预检索证据中的真实引用编号作答。
        if (quiz && BuildExercise(topic, joinedUser, previous) is { } exercise)
            return FakeChatTurn.Text("```json\n{\"reply_text\":\"试着补全这句原文。\",\"exercise_proposal\":" + exercise + "}\n```");
        var fallbackCit = ExtractFirstCitationId(joinedUser);
        var fallbackTag = fallbackCit is null ? string.Empty : $" [{fallbackCit}]";
        return FakeChatTurn.Text($"已基于预检索资料整理回答：请结合定义、前提与反例逐步检查{fallbackTag}。");
    }

    private static int Count(string text, string prefix)
    {
        var value = text.Split('\n').FirstOrDefault(line => line.StartsWith(prefix, StringComparison.Ordinal));
        return value is not null && int.TryParse(value.AsSpan(prefix.Length), out var count) && count is >= 0 and <= 10000 ? count : 0;
    }

    private static string? BuildExercise(string topic, string? evidence, int previous)
    {
        if (topic.Length == 0 || evidence is null) return null;
        var variant = Count(evidence, "exercise_count=") + previous;
        foreach (var line in evidence.Split('\n'))
        {
            if (!line.StartsWith("{\"citation_id\":", StringComparison.Ordinal)) continue;
            TutorCitationPayload? citation;
            try { citation = JsonSerializer.Deserialize(line, ContractsJsonContext.Default.TutorCitationPayload); }
            catch (JsonException) { continue; }
            if (citation is null || ExcerptExercise.Create($"e_{topic}_tutor_{variant + 1}", topic, citation.CitationId, citation.Quote, variant) is not { } exercise)
                continue;
            var json = JsonSerializer.Serialize(exercise, ContractsJsonContext.Default.ExercisePayload);
            return $"{{\"topic_id\":\"{JsonEncodedText.Encode(topic)}\",\"exercise\":{json}}}";
        }
        return null;
    }

    private static string? ExtractFirstCitationId(string text)
    {
        var match = CitIdRegex().Match(text);
        return match.Success ? match.Groups[1].Value : null;
    }

    [GeneratedRegex("\"citation_id\"\\s*:\\s*\"([a-zA-Z0-9_-]+)\"")]
    private static partial Regex CitIdRegex();
}
