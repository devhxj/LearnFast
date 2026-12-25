using System.Text.Json;
using LearnFast.Agent.Serialization;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using LearnFast.Core.Tutor;
using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Tools;

/// <summary>
/// 导师单回合的宿主侧工具状态：维护允许引用集合、回合信任污点与待审批提案列表。
/// </summary>
public sealed class TutorToolSession
{
    private readonly Dictionary<string, TutorCitationPayload> _allowedCitations = new(StringComparer.Ordinal);
    private readonly List<TutorProposalDraft> _proposals = [];
    private readonly Lock _lock = new();

    public TutorToolSession(TurnTrustState trustState, bool allowMemoryWriteProposal)
    {
        TrustState = trustState;
        AllowMemoryWriteProposal = allowMemoryWriteProposal;
    }

    public TurnTrustState TrustState { get; }
    public bool AllowMemoryWriteProposal { get; }
    public bool UsedHybridRetrieval { get; private set; }
    public ExercisePayload? ProposedExercise { get; private set; }

    public IReadOnlyDictionary<string, TutorCitationPayload> AllowedCitationsSnapshot()
    {
        lock (_lock)
        {
            return new Dictionary<string, TutorCitationPayload>(_allowedCitations, StringComparer.Ordinal);
        }
    }

    public IReadOnlyList<TutorProposalDraft> ProposalsSnapshot()
    {
        lock (_lock)
        {
            return _proposals.ToList();
        }
    }

    public void RegisterCitations(IEnumerable<TutorCitationPayload> citations, bool usedHybrid = false, bool sawUntrusted = false)
    {
        if (usedHybrid)
        {
            UsedHybridRetrieval = true;
        }

        if (sawUntrusted)
        {
            TrustState.MarkUntrusted();
        }

        lock (_lock)
        {
            foreach (var c in citations)
            {
                _allowedCitations[c.CitationId] = c;
            }
        }
    }

    public void AddProposal(TutorProposalDraft proposal)
    {
        lock (_lock)
        {
            _proposals.Add(proposal);
            if (proposal.Exercise is not null)
            {
                ProposedExercise = proposal.Exercise;
            }
        }
    }
}

/// <summary>
/// 导师工具注册表：只读检索/课程阅读工具 + 仅生成待审批草案的提案工具（零直接写盘权限）。
/// </summary>
/// <remarks>
/// 旁问模式不注册任何工具；主对话中提案类工具只校验草案并写入 <see cref="TutorToolSession"/>，
/// 最终写入仍须经过用户的审批卡片（遇到敏感内容或不可信回合时强制二次确认）。
/// </remarks>
public static class TutorToolRegistry
{
    private static readonly JsonElement SearchSchema = JsonDocument.Parse(
        """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""").RootElement.Clone();

    private static readonly JsonElement ReadCourseSchema = JsonDocument.Parse(
        """{"type":"object","properties":{"topic_id":{"type":"string"}}}""").RootElement.Clone();

    private static readonly JsonElement PayloadSchema = JsonDocument.Parse(
        """{"type":"object","properties":{"payload_json":{"type":"string"}},"required":["payload_json"]}""").RootElement.Clone();

    public static IReadOnlyList<AITool> BuildTutorTools(
        TutorToolSession session,
        TutorReadOnlyToolCallbacks readCallbacks,
        IGradingEngine gradingEngine,
        bool isSideQuestion)
    {
        if (isSideQuestion)
        {
            return [];
        }

        var tools = new List<AITool>
        {
            new DelegateTool("search_sources", "检索本课已确认资料，返回包裹在防注入围栏内的片段及引用编号。", SearchSchema, async (args, ct) =>
            {
                var query = args.TryGetValue("query", out var q) ? q?.ToString() ?? string.Empty : string.Empty;
                var (fenced, citations, usedHybrid, sawUntrusted) = await readCallbacks.SearchSourcesAsync(query, ct).ConfigureAwait(false);
                session.RegisterCitations(citations, usedHybrid, sawUntrusted);
                return fenced;
            }),
            new DelegateTool("read_course", "读取当前课程已定稿的主题课内容（只读）。", ReadCourseSchema, async (args, ct) =>
            {
                var topicId = args.TryGetValue("topic_id", out var t) ? t?.ToString() : null;
                var (fenced, citations, sawUntrusted) = await readCallbacks.ReadCourseAsync(topicId, ct).ConfigureAwait(false);
                session.RegisterCitations(citations, usedHybrid: false, sawUntrusted);
                return fenced;
            }),
            new DelegateTool("propose_exercise", "提交一道供用户在对话中作答并可审批入库的练习题草案（须通过本地答案自检）。", PayloadSchema, (args, _) =>
            {
                var raw = args.TryGetValue("payload_json", out var p) ? ExtractStringPayload(p) : string.Empty;
                return Task.FromResult(AcceptExerciseProposal(raw, session, gradingEngine));
            }),
            new DelegateTool("propose_memory", "提交一条学习记忆候选（不会直接落盘，须经用户审批卡片确认）。", PayloadSchema, (args, _) =>
            {
                var raw = args.TryGetValue("payload_json", out var p) ? ExtractStringPayload(p) : string.Empty;
                return Task.FromResult(AcceptMemoryProposal(raw, session));
            }),
            new DelegateTool("propose_goal_update", "提交课程目标/考试日期修改候选（须经用户审批卡片确认）。", PayloadSchema, (args, _) =>
            {
                var raw = args.TryGetValue("payload_json", out var p) ? ExtractStringPayload(p) : string.Empty;
                return Task.FromResult(AcceptGoalProposal(raw, session));
            })
        };

        return tools;
    }

    public static string AcceptExerciseProposal(string payloadJson, TutorToolSession session, IGradingEngine gradingEngine)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return Reject("empty_payload", "出题草案为空。");
        }

        TutorExerciseProposalDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(payloadJson, AgentToolJsonContext.Default.TutorExerciseProposalDto);
        }
        catch (JsonException ex)
        {
            return Reject("invalid_json", $"出题草案 JSON 无法解析：{ex.Message}");
        }

        if (dto?.Exercise is null || string.IsNullOrWhiteSpace(dto.TopicId) || string.IsNullOrWhiteSpace(dto.Exercise.Prompt))
        {
            return Reject("invalid_exercise", "出题草案必须包含 topic_id、exercise.prompt 与合法答案。");
        }

        var selfCheck = gradingEngine.SelfCheckAnswerKey(dto.Exercise);
        if (selfCheck.Outcome != LearnFastDomainConstants.GradingOutcomes.Correct)
        {
            return Reject("answer_self_check_failed", $"答案自检未通过（{selfCheck.DiagnosticCode}）：{selfCheck.Feedback}");
        }

        var title = string.IsNullOrWhiteSpace(dto.Title) ? $"保存新练习到主题 {dto.TopicId}" : dto.Title;
        var summary = string.IsNullOrWhiteSpace(dto.Summary) ? dto.Exercise.Prompt : dto.Summary;
        session.AddProposal(new TutorProposalDraft(
            LearnFastDomainConstants.TutorApprovalKinds.SaveExercise,
            title,
            summary,
            TopicId: dto.TopicId,
            Exercise: dto.Exercise));

        return """{"queued_for_approval":true}""";
    }

    public static string AcceptMemoryProposal(string payloadJson, TutorToolSession session)
    {
        if (!session.AllowMemoryWriteProposal)
        {
            return Reject("memory_write_disabled", "当前回合未开启记忆写入建议。");
        }

        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return Reject("empty_payload", "记忆草案为空。");
        }

        TutorMemoryProposalDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(payloadJson, AgentToolJsonContext.Default.TutorMemoryProposalDto);
        }
        catch (JsonException ex)
        {
            return Reject("invalid_json", $"记忆草案 JSON 无法解析：{ex.Message}");
        }

        if (dto is null || string.IsNullOrWhiteSpace(dto.Content))
        {
            return Reject("invalid_memory", "记忆内容不能为空。");
        }

        var validLayer = dto.Layer is LearnFastDomainConstants.MemoryLayers.Preference
            or LearnFastDomainConstants.MemoryLayers.CourseNote
            or LearnFastDomainConstants.MemoryLayers.ShortTermFocus;
        if (!validLayer)
        {
            return Reject("invalid_layer", $"不支持的记忆层：{dto.Layer}");
        }

        var sensitive = dto.Sensitive || MemorySelectionPolicy.LooksSensitive(dto.Content);
        session.AddProposal(new TutorProposalDraft(
            LearnFastDomainConstants.TutorApprovalKinds.WriteMemory,
            sensitive ? "保存敏感记忆（需二次确认）" : "保存学习记忆",
            string.IsNullOrWhiteSpace(dto.Summary) ? dto.Content : dto.Summary,
            MemoryLayer: dto.Layer,
            MemoryContent: dto.Content.Trim(),
            MemorySensitive: sensitive,
            MemoryExpiresAtUtc: dto.ExpiresAtUtc));

        return """{"queued_for_approval":true}""";
    }

    public static string AcceptGoalProposal(string payloadJson, TutorToolSession session)
    {
        TutorGoalProposalDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize(payloadJson, AgentToolJsonContext.Default.TutorGoalProposalDto);
        }
        catch (JsonException ex)
        {
            return Reject("invalid_json", $"目标更新 JSON 无法解析：{ex.Message}");
        }

        if (dto is null || !DateOnly.TryParse(dto.ExamDate, out _))
        {
            return Reject("invalid_exam_date", "考试日期须为合法日期格式（例如 2027-05-20）。");
        }

        session.AddProposal(new TutorProposalDraft(
            LearnFastDomainConstants.TutorApprovalKinds.UpdateGoal,
            "更新课程考试日期",
            string.IsNullOrWhiteSpace(dto.Summary) ? $"将考试日期调整为 {dto.ExamDate}" : dto.Summary,
            GoalExamDate: dto.ExamDate));

        return """{"queued_for_approval":true}""";
    }

    private static string ExtractStringPayload(object? raw) => raw switch
    {
        string s => s,
        JsonElement el when el.ValueKind == JsonValueKind.String => el.GetString() ?? string.Empty,
        JsonElement el => el.GetRawText(),
        _ => raw?.ToString() ?? string.Empty
    };

    private static string Reject(string code, string message) =>
        JsonSerializer.Serialize(
            new Dictionary<string, string> { ["queued_for_approval"] = "false", ["code"] = code, ["message"] = message },
            AgentToolJsonContext.Default.DictionaryStringString);

    private sealed class DelegateTool(
        string name,
        string description,
        JsonElement schema,
        Func<AIFunctionArguments, CancellationToken, Task<string>> handler) : AIFunction
    {
        public override string Name => name;
        public override string Description => description;
        public override JsonElement JsonSchema => schema;

        protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        {
            try
            {
                return await handler(arguments, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                return Reject("tool_error", ex.Message);
            }
        }
    }
}
