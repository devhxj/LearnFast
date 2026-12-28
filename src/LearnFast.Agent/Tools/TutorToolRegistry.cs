using System.Text.Json;
using LearnFast.Agent.Serialization;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Calendar;
using LearnFast.Core.Security;
using LearnFast.Core.Tutor;
using LearnFast.Core.Validation;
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
    private static readonly JsonElement SearchSchema = AgentToolHelpers.ParseClonedSchema(
        """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""");

    private static readonly JsonElement ReadCourseSchema = AgentToolHelpers.ParseClonedSchema(
        """{"type":"object","properties":{"topic_id":{"type":"string"}}}""");

    private static readonly JsonElement PayloadSchema = AgentToolHelpers.ParseClonedSchema(
        """{"type":"object","properties":{"payload_json":{"type":"string"}},"required":["payload_json"]}""");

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
            new AgentToolHelpers.DelegateTool("search_sources", "检索本课已确认资料，返回包裹在防注入围栏内的片段及引用编号。", SearchSchema, "queued_for_approval", async (args, ct) =>
            {
                var query = args.TryGetValue("query", out var q) ? q?.ToString() ?? string.Empty : string.Empty;
                var (fenced, citations, usedHybrid, sawUntrusted) = await readCallbacks.SearchSourcesAsync(query, ct).ConfigureAwait(false);
                session.RegisterCitations(citations, usedHybrid, sawUntrusted);
                return fenced;
            }),
            new AgentToolHelpers.DelegateTool("read_course", "读取当前课程已定稿的主题课内容（只读）。", ReadCourseSchema, "queued_for_approval", async (args, ct) =>
            {
                var topicId = args.TryGetValue("topic_id", out var t) ? t?.ToString() : null;
                var (fenced, citations, sawUntrusted) = await readCallbacks.ReadCourseAsync(topicId, ct).ConfigureAwait(false);
                session.RegisterCitations(citations, usedHybrid: false, sawUntrusted);
                return fenced;
            }),
            new AgentToolHelpers.DelegateTool("propose_exercise", "提交一道供用户在对话中作答并可审批入库的练习题草案（须通过本地答案自检）。", PayloadSchema, "queued_for_approval", (args, _) =>
            {
                var raw = args.TryGetValue("payload_json", out var p) ? AgentToolHelpers.ExtractStringPayload(p) : string.Empty;
                return Task.FromResult(AcceptExerciseProposal(raw, session, gradingEngine));
            }),
            new AgentToolHelpers.DelegateTool("propose_memory", "提交一条学习记忆候选（不会直接落盘，须经用户审批卡片确认）。", PayloadSchema, "queued_for_approval", (args, _) =>
            {
                var raw = args.TryGetValue("payload_json", out var p) ? AgentToolHelpers.ExtractStringPayload(p) : string.Empty;
                return Task.FromResult(AcceptMemoryProposal(raw, session));
            }),
            new AgentToolHelpers.DelegateTool("propose_goal_update", "提交课程目标/考试日期修改候选（须经用户审批卡片确认）。", PayloadSchema, "queued_for_approval", (args, _) =>
            {
                var raw = args.TryGetValue("payload_json", out var p) ? AgentToolHelpers.ExtractStringPayload(p) : string.Empty;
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

        return AcceptExerciseProposal(dto, session, gradingEngine);
    }

    public static string AcceptExerciseProposal(TutorExerciseProposalDto? dto, TutorToolSession session, IGradingEngine gradingEngine)
    {
        if (dto?.Exercise is null || string.IsNullOrWhiteSpace(dto.TopicId) || string.IsNullOrWhiteSpace(dto.Exercise.Prompt))
        {
            return Reject("invalid_exercise", "出题草案必须包含 topic_id、exercise.prompt 与合法答案。");
        }

        try
        {
            PathSandbox.ValidateSafeIdentifier(dto.TopicId, nameof(dto.TopicId));
        }
        catch (ArgumentException ex)
        {
            return Reject("invalid_topic_id", ex.Message);
        }

        // 写作工具和导师共用答案自检、结构、题型和引用规则。提示里的编号不能替代本轮实际读取的证据。
        var citations = session.AllowedCitationsSnapshot();
        var manifest = new CourseManifestPayload
        {
            Id = "turn", Title = string.Empty,
            Citations = citations.ToDictionary(kv => kv.Key, kv => new CitationPayload
            {
                SourceId = kv.Value.SourceId, Locator = kv.Value.Locator, Quote = kv.Value.Quote
            }, StringComparer.Ordinal)
        };
        var validation = new CourseValidator(gradingEngine).ValidateDraft(manifest,
            new() { TopicId = dto.TopicId, Exercises = [dto.Exercise] },
            citations.Keys.ToHashSet(StringComparer.Ordinal), DraftPart.Exercises, null);
        if (!validation.IsValid) return Reject(validation.Issues[0].Code, validation.Issues[0].Message);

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

        return AcceptMemoryProposal(dto, session);
    }

    public static string AcceptMemoryProposal(TutorMemoryProposalDto? dto, TutorToolSession session)
    {
        if (!session.AllowMemoryWriteProposal)
        {
            return Reject("memory_write_disabled", "当前回合未开启记忆写入建议。");
        }

        if (dto is null || string.IsNullOrWhiteSpace(dto.Content))
        {
            return Reject("invalid_memory", "记忆内容不能为空。");
        }

        if (!MemorySelectionPolicy.IsKnownLayer(dto.Layer))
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

        return AcceptGoalProposal(dto, session);
    }

    public static string AcceptGoalProposal(TutorGoalProposalDto? dto, TutorToolSession session)
    {
        if (dto is null
            || StudyDate.Parse(dto.ExamDate) is null)
        {
            return Reject("invalid_exam_date", "考试日期须为 ISO 日期格式（例如 2027-05-20）。");
        }

        session.AddProposal(new TutorProposalDraft(
            LearnFastDomainConstants.TutorApprovalKinds.UpdateGoal,
            "更新课程考试日期",
            string.IsNullOrWhiteSpace(dto.Summary) ? $"将考试日期调整为 {dto.ExamDate}" : dto.Summary,
            GoalExamDate: dto.ExamDate));

        return """{"queued_for_approval":true}""";
    }

    private static string Reject(string code, string message) =>
        AgentToolHelpers.BuildRejectionJson("queued_for_approval", code, message);
}
