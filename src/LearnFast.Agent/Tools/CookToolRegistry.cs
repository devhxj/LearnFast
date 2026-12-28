using System.Text.Json;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Core.Cook;
using LearnFast.Core.Validation;
using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Tools;

/// <summary>
/// 课程生成工具注册表：按角色白名单构造只读检索/翻页工具与经宿主 <see cref="ICourseValidator"/> 守卫的 <c>submit_*</c> 草稿提交工具。
/// </summary>
/// <remarks>
/// 遵循不变量 2 与 3：代理无文件写入、无联网、无委派权限；所有草稿只有在命中本回合已检索证据集合且通过宿主校验后才会进入 <see cref="ICookDraftSession"/>；
/// 宿主提供的权威证据元数据（<c>source_id</c> 与 <c>locator</c>）不可被模型伪造覆盖。
/// 不合格草稿直接以 <c>{"accepted":false,"code":...,"message":...}</c> 返回给模型在同一轮内自纠。
/// </remarks>
public static class CookToolRegistry
{
    private static readonly JsonElement SearchSchema = AgentToolHelpers.ParseClonedSchema(
        """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""");

    private static readonly JsonElement ReadPageSchema = AgentToolHelpers.ParseClonedSchema(
        """{"type":"object","properties":{"source_id":{"type":"string","minLength":1},"page_number":{"type":"integer","minimum":1}},"required":["source_id","page_number"],"additionalProperties":false}""");

    private static readonly JsonElement RegionSchema = AgentToolHelpers.ParseClonedSchema(
        """{"type":"object","properties":{"source_id":{"type":"string","minLength":1},"page_number":{"type":"integer","minimum":1},"box":{"type":"array","items":{"type":"number","minimum":0,"maximum":1},"minItems":4,"maxItems":4}},"required":["source_id","page_number","box"],"additionalProperties":false}""");

    private static readonly JsonElement SubmitPayloadSchema = AgentToolHelpers.ParseClonedSchema(
        """{"type":"object","properties":{"payload_json":{"type":"string"}},"required":["payload_json"]}""");

    public static IReadOnlyList<AITool> BuildToolsForRole(
        string submitToolName,
        ICookDraftSession session,
        CookReadOnlyToolCallbacks readCallbacks,
        ICourseValidator validator,
        CourseManifestPayload baseManifest)
    {
        var submit = new AgentToolHelpers.DelegateTool(submitToolName, $"向宿主提交 {submitToolName} 草稿；仅在通过宿主结构、引用与答案自检校验后接受。", SubmitPayloadSchema, "accepted", (args, _) =>
        {
            var raw = args.TryGetValue("payload_json", out var p) ? AgentToolHelpers.ExtractStringPayload(p) : string.Empty;
            var (_, reply) = ValidateAndAcceptSubmissionCore(submitToolName, raw, session, validator, baseManifest);
            return Task.FromResult(reply);
        });

        // 独立审题只接收盲化题面，不能通过检索或页图读回出题资料中的答案。
        if (submitToolName == "submit_answer") return [submit];
        var tools = new List<AITool>
        {
            new AgentToolHelpers.DelegateTool("search_sources", "检索本课已确认资料，返回带引用编号与原文摘录的片段。", SearchSchema, "accepted", async (args, ct) =>
            {
                var query = args.TryGetValue("query", out var q) ? q?.ToString() ?? string.Empty : string.Empty;
                var (json, ids) = await readCallbacks.SearchSourcesAsync(query, ct).ConfigureAwait(false);
                session.AllowCitations(ids);
                return json;
            }),
            new AgentToolHelpers.DelegateTool("read_page", "读取指定已确认资料页全文（结果包在随机防注入围栏内）。", ReadPageSchema, "accepted", async (args, ct) =>
            {
                if (!TryPage(args, region: false, out var sourceId, out var pageNo, out _))
                    return Reject("invalid_page", "请提供资料编号和正整数页码。");
                var (text, ids) = await readCallbacks.ReadPageAsync(sourceId, pageNo, ct).ConfigureAwait(false);
                session.AllowCitations(ids);
                return ReuseKeyCalculator.WrapUntrustedSourceFence($"{sourceId}:p{pageNo}", text);
            })
        };

        if (CanVerifyImages(submitToolName, readCallbacks))
        {
            tools.Add(VerificationTool(false));
            tools.Add(VerificationTool(true));
        }
        tools.Add(submit);
        return tools;

        AIFunction VerificationTool(bool region) => new AgentToolHelpers.DelegateTool(
            region ? "ocr_region" : "ocr_page",
            "用本地 OCR 核对已读页图，仅返回可在已确认原文中复核的文字。" +
                (region ? "box 依次为左上角 x、y、宽、高，均按页图尺寸归一化。" : "核对整页。"),
            region ? RegionSchema : ReadPageSchema, "accepted", async (args, ct) =>
            {
                if (!TryPage(args, region, out var id, out var number, out var box))
                    return Reject("invalid_page", "请核对资料编号、页码和选区。");
                var verified = await readCallbacks.VerifyPageTextAsync!(id, number, box, ct).ConfigureAwait(false);
                return string.IsNullOrWhiteSpace(verified)
                    ? Reject("not_verified", "无法核对，请以已确认正文为准。如需补录请返回读取检查。")
                    : ReuseKeyCalculator.WrapUntrustedSourceFence("verified_ocr", verified);
            });
    }

    internal static bool CanVerifyImages(string submit, CookReadOnlyToolCallbacks callbacks) =>
        callbacks.VerifyPageTextAsync is not null && submit is "submit_lesson" or "submit_exercises" or "submit_cards";

    // 五种协议解码后都是 JsonElement。应用内直接调用也允许等价的强类型参数。
    // 缺失页号或无效框绝不能默认为第一页或整页，防止扩大读取范围。
    private static bool TryPage(AIFunctionArguments args, bool region, out string id, out int number, out PageBox? box)
    {
        box = null;
        id = args.TryGetValue("source_id", out var source) ? source switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } value => value.GetString()!,
            _ => string.Empty
        } : string.Empty;
        number = args.TryGetValue("page_number", out var page) ? page switch
        {
            int n => n,
            long n when n is > 0 and <= int.MaxValue => (int)n,
            JsonElement { ValueKind: JsonValueKind.Number } value when value.TryGetInt32(out var n) => n,
            _ => 0
        } : 0;
        if (string.IsNullOrWhiteSpace(id) || number <= 0 || args.Count != (region ? 3 : 2)) return false;
        if (!region) return true;
        if (!args.TryGetValue("box", out var raw)) return false;
        if (raw is double[] coords) box = PageBox.From(coords);
        else if (raw is JsonElement { ValueKind: JsonValueKind.Array } array && array.GetArrayLength() == 4)
        {
            var values = new double[4];
            for (var i = 0; i < values.Length; i++)
                if (array[i].ValueKind != JsonValueKind.Number || !array[i].TryGetDouble(out values[i])) return false;
            box = PageBox.From(values);
        }
        return box is not null;
    }

    public static string ValidateAndAcceptSubmission(
        string submitToolName,
        string payloadJson,
        ICookDraftSession session,
        ICourseValidator validator,
        CourseManifestPayload baseManifest) =>
        ValidateAndAcceptSubmissionCore(submitToolName, payloadJson, session, validator, baseManifest).ReplyJson;

    internal static (bool Accepted, string ReplyJson) ValidateAndAcceptSubmissionCore(
        string submitToolName,
        string payloadJson,
        ICookDraftSession session,
        ICourseValidator validator,
        CourseManifestPayload baseManifest)
    {
        bool MatchesTopic(string id) => session.ExpectedTopicId is null || session.ExpectedTopicId == id;
        bool MatchesExercise(string id) => session.ExpectedExerciseId is null || session.ExpectedExerciseId == id;

        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            session.RecordValidationRejection();
            return (false, Reject("empty_payload", "提交的 JSON 载荷为空。"));
        }

        try
        {
            switch (submitToolName)
            {
                case "submit_outline":
                    var outline = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookOutlinePayload);
                    if (outline is null)
                    {
                        session.RecordValidationRejection();
                        return (false, Reject("invalid_outline", "大纲不能为空。"));
                    }
                    var plan = validator.ValidateOutline(outline, session.AllowedEvidenceCitationIds, session.Scale,
                        examPaperIds: session.ExamPaperIds);
                    if (!plan.IsValid)
                    {
                        session.RecordValidationRejection();
                        return (false, RejectIssues(plan.Issues));
                    }

                    session.RecordOutline(outline);
                    return (true, """{"accepted":true}""");

                case "submit_lesson":
                    var lessonDraft = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftLessonPayload);
                    if (lessonDraft is null || lessonDraft.Lessons is not { Count: > 0 } || !MatchesTopic(lessonDraft.TopicId))
                    {
                        session.RecordValidationRejection();
                        return (false, Reject("invalid_lesson", "课草稿至少须包含一课内容。"));
                    }

                    var lessonManifest = MergeCitations(baseManifest, lessonDraft.Citations, session);
                    var lessonTopic = new TopicFilePayload { TopicId = lessonDraft.TopicId, Lessons = lessonDraft.Lessons };
                    var lessonCheck = validator.ValidateDraft(lessonManifest, lessonTopic, session.AllowedEvidenceCitationIds, DraftPart.Lesson, session.Scale);
                    if (!lessonCheck.IsValid)
                    {
                        session.RecordValidationRejection();
                        return (false, RejectIssues(lessonCheck.Issues));
                    }

                    session.RecordLessonDraft(SanitizeDraftCitations(lessonDraft, lessonManifest));
                    return (true, """{"accepted":true}""");

                case "submit_exercises":
                    var exDraft = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftExercisesPayload);
                    if (exDraft is null || exDraft.Exercises is not { Count: > 0 } || !MatchesTopic(exDraft.TopicId))
                    {
                        session.RecordValidationRejection();
                        return (false, Reject("invalid_exercises", "练习草稿至少须包含一道题。"));
                    }

                    var exManifest = MergeCitations(baseManifest, exDraft.Citations, session);
                    var exTopic = new TopicFilePayload { TopicId = exDraft.TopicId, Exercises = exDraft.Exercises };
                    var exCheck = validator.ValidateDraft(exManifest, exTopic, session.AllowedEvidenceCitationIds, DraftPart.Exercises, session.Scale);
                    if (!exCheck.IsValid)
                    {
                        session.RecordValidationRejection();
                        return (false, RejectIssues(exCheck.Issues));
                    }

                    session.RecordExercisesDraft(SanitizeDraftCitations(exDraft, exManifest));
                    return (true, """{"accepted":true}""");

                case "submit_cards":
                    var cardDraft = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftCardsPayload);
                    if (cardDraft is null || cardDraft.Cards is not { Count: > 0 } || !MatchesTopic(cardDraft.TopicId))
                    {
                        session.RecordValidationRejection();
                        return (false, Reject("invalid_cards", "闪卡草稿至少须包含一张卡片。"));
                    }

                    var cardManifest = MergeCitations(baseManifest, cardDraft.Citations, session);
                    var cardTopic = new TopicFilePayload { TopicId = cardDraft.TopicId, Cards = cardDraft.Cards };
                    var cardCheck = validator.ValidateDraft(cardManifest, cardTopic, session.AllowedEvidenceCitationIds, DraftPart.Cards, session.Scale);
                    if (!cardCheck.IsValid)
                    {
                        session.RecordValidationRejection();
                        return (false, RejectIssues(cardCheck.Issues));
                    }

                    session.RecordCardsDraft(SanitizeDraftCitations(cardDraft, cardManifest));
                    return (true, """{"accepted":true}""");

                case "submit_answer":
                    var ans = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftAnswerPayload);
                    if (ans is null || !MatchesExercise(ans.ExerciseId) || string.IsNullOrWhiteSpace(ans.ExerciseId) || string.IsNullOrWhiteSpace(ans.Answer))
                    {
                        session.RecordValidationRejection();
                        return (false, Reject("invalid_answer", "独立解答必须包含 exercise_id 与 answer。"));
                    }

                    session.RecordAnswerDraft(ans);
                    return (true, """{"accepted":true}""");

                case "submit_verdict":
                    var verdict = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftVerdictPayload);
                    if (verdict is null || !MatchesExercise(verdict.ExerciseId) || verdict.Status is not ("verified" or "corrected" or "disputed"))
                    {
                        session.RecordValidationRejection();
                        return (false, Reject("invalid_verdict", "裁决状态仅允许 verified / corrected / disputed。"));
                    }

                    session.RecordVerdictDraft(verdict);
                    return (true, """{"accepted":true}""");

                default:
                    session.RecordValidationRejection();
                    return (false, Reject("unknown_submit_tool", $"未授权的提交工具：{submitToolName}"));
            }
        }
        catch (JsonException ex)
        {
            session.RecordValidationRejection();
            return (false, Reject("invalid_json", $"JSON 格式无法解析（残缺或截断输出不会被执行）：{ex.Message}"));
        }
    }

    /// <summary>
    /// 合并引用字典：若宿主会话已记录权威检索证据（<see cref="ICookDraftSession.AllowedEvidenceCitations"/>），
    /// 一律锁死宿主提供的 <c>SourceId</c> 与 <c>Locator</c>，阻止模型伪造来源页码或覆盖已确认证据元数据（不变量 2）。
    /// </summary>
    private static CourseManifestPayload MergeCitations(
        CourseManifestPayload baseManifest,
        Dictionary<string, CitationPayload>? added,
        ICookDraftSession session)
    {
        var hostEvidence = session.AllowedEvidenceCitations;
        var merged = new Dictionary<string, CitationPayload>(baseManifest.Citations, StringComparer.Ordinal);

        if (hostEvidence is not null)
        {
            foreach (var (k, authoritative) in hostEvidence)
            {
                merged[k] = authoritative;
            }
        }

        if (added is not null)
        {
            foreach (var (k, submitted) in added)
            {
                if (submitted is null) continue;
                if (hostEvidence is not null && hostEvidence.TryGetValue(k, out var authoritative))
                {
                    // 仅当摘录逐字出现在宿主已读证据中才可缩短，否则保留宿主原文。
                    merged[k] = !string.IsNullOrWhiteSpace(submitted.Quote) && authoritative.Quote?.Contains(submitted.Quote, StringComparison.Ordinal) == true
                        ? authoritative with { Quote = submitted.Quote } : authoritative;
                }
                else if (hostEvidence is null && !merged.ContainsKey(k))
                {
                    merged[k] = submitted;
                }
            }
        }

        return baseManifest with { Citations = merged };
    }

    private static CookDraftLessonPayload SanitizeDraftCitations(CookDraftLessonPayload draft, CourseManifestPayload authoritativeManifest) =>
        draft with { Citations = FilterAuthoritativeCitations(CitationReferences.FromLessons(draft.Lessons), authoritativeManifest) };

    private static CookDraftExercisesPayload SanitizeDraftCitations(CookDraftExercisesPayload draft, CourseManifestPayload authoritativeManifest) =>
        draft with { Citations = FilterAuthoritativeCitations(CitationReferences.FromExercises(draft.Exercises), authoritativeManifest) };

    private static CookDraftCardsPayload SanitizeDraftCitations(CookDraftCardsPayload draft, CourseManifestPayload authoritativeManifest) =>
        draft with { Citations = FilterAuthoritativeCitations(CitationReferences.FromCards(draft.Cards), authoritativeManifest) };

    // 模型可省略 citations 字典。只保留已经通过校验、被内容实际引用的宿主证据。
    private static Dictionary<string, CitationPayload> FilterAuthoritativeCitations(
        IEnumerable<string> refs, CourseManifestPayload manifest) =>
        refs.Distinct(StringComparer.Ordinal).ToDictionary(id => id, id => manifest.Citations[id], StringComparer.Ordinal);

    private static string Reject(string code, string message) =>
        AgentToolHelpers.BuildRejectionJson("accepted", code, message);

    private static string RejectIssues(IReadOnlyList<CourseValidationIssue> issues)
    {
        var summary = string.Join("; ", issues.Select(i => $"{i.Path}[{i.Code}]:{i.Message}"));
        return Reject("validation_failed", summary);
    }
}
