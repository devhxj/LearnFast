using System.Text.Json;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Cook;
using LearnFast.Core.Validation;
using Microsoft.Extensions.AI;

namespace LearnFast.Agent.Tools;

/// <summary>
/// 做熟工具注册表：按角色白名单构造只读检索/翻页工具与经宿主 <see cref="ICourseValidator"/> 守卫的 <c>submit_*</c> 草稿提交工具。
/// </summary>
/// <remarks>
/// 遵循不变量 2 与 3：代理无文件写入、无联网、无委派权限；所有草稿只有在命中本回合已检索证据集合且通过宿主校验后才会进入 <see cref="ICookDraftSession"/>。
/// 不合格草稿直接以 <c>{"accepted":false,"issues":[...]}</c> 返回给模型在同一轮内自纠。
/// </remarks>
public static class CookToolRegistry
{
    private static readonly JsonElement SearchSchema = JsonDocument.Parse(
        """{"type":"object","properties":{"query":{"type":"string"}},"required":["query"]}""").RootElement.Clone();

    private static readonly JsonElement ReadPageSchema = JsonDocument.Parse(
        """{"type":"object","properties":{"source_id":{"type":"string"},"page_number":{"type":"integer"}},"required":["source_id","page_number"]}""").RootElement.Clone();

    private static readonly JsonElement SubmitPayloadSchema = JsonDocument.Parse(
        """{"type":"object","properties":{"payload_json":{"type":"string"}},"required":["payload_json"]}""").RootElement.Clone();

    public static IReadOnlyList<AITool> BuildToolsForRole(
        string submitToolName,
        ICookDraftSession session,
        CookReadOnlyToolCallbacks readCallbacks,
        ICourseValidator validator,
        CourseManifestPayload baseManifest)
    {
        var tools = new List<AITool>
        {
            new DelegateTool("search_sources", "检索本课已确认资料，返回带引用编号与原文摘录的片段。", SearchSchema, async (args, ct) =>
            {
                var query = args.TryGetValue("query", out var q) ? q?.ToString() ?? string.Empty : string.Empty;
                var (json, ids) = await readCallbacks.SearchSourcesAsync(query, ct).ConfigureAwait(false);
                session.AllowCitations(ids);
                return json;
            }),
            new DelegateTool("read_page", "读取指定已确认资料页全文（结果包在随机防注入围栏内）。", ReadPageSchema, async (args, ct) =>
            {
                var sourceId = args.TryGetValue("source_id", out var s) ? s?.ToString() ?? string.Empty : string.Empty;
                var pageNo = args.TryGetValue("page_number", out var p) && int.TryParse(p?.ToString(), out var n) ? n : 1;
                var (text, ids) = await readCallbacks.ReadPageAsync(sourceId, pageNo, ct).ConfigureAwait(false);
                session.AllowCitations(ids);
                return ReuseKeyCalculator.WrapUntrustedSourceFence($"{sourceId}:p{pageNo}", text);
            }),
            new DelegateTool(submitToolName, $"向宿主提交 {submitToolName} 草稿；仅在通过宿主结构、引用与答案自检校验后接受。", SubmitPayloadSchema, (args, _) =>
            {
                var raw = args.TryGetValue("payload_json", out var p) ? ExtractStringPayload(p) : string.Empty;
                var reply = ValidateAndAcceptSubmission(submitToolName, raw, session, validator, baseManifest);
                return Task.FromResult(reply);
            })
        };

        return tools;
    }

    public static string ValidateAndAcceptSubmission(
        string submitToolName,
        string payloadJson,
        ICookDraftSession session,
        ICourseValidator validator,
        CourseManifestPayload baseManifest)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            session.RecordValidationRejection();
            return Reject("empty_payload", "提交的 JSON 载荷为空。");
        }

        try
        {
            switch (submitToolName)
            {
                case "submit_outline":
                    var outline = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookOutlinePayload);
                    if (outline is null || string.IsNullOrWhiteSpace(outline.CourseTitle) || outline.Topics.Count == 0)
                    {
                        session.RecordValidationRejection();
                        return Reject("invalid_outline", "大纲必须包含课程标题和至少一个主题。");
                    }

                    session.RecordOutline(outline);
                    return """{"accepted":true}""";

                case "submit_lesson":
                    var lessonDraft = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftLessonPayload);
                    if (lessonDraft is null || lessonDraft.Lessons.Count == 0)
                    {
                        session.RecordValidationRejection();
                        return Reject("invalid_lesson", "课草稿至少须包含一课内容。");
                    }

                    var lessonManifest = MergeCitations(baseManifest, lessonDraft.Citations);
                    var lessonTopic = new TopicFilePayload { TopicId = lessonDraft.TopicId, Lessons = lessonDraft.Lessons };
                    var lessonCheck = validator.ValidateTopic(lessonManifest, lessonTopic, session.AllowedEvidenceCitationIds);
                    // 仅课草稿阶段忽略 exercise/card 数量下限报错，其余内容规则/引用/SVG/动画全部严格拦截。
                    var lessonIssues = lessonCheck.Issues
                        .Where(i => i.Code is not ("exercise_count_out_of_range" or "card_count_out_of_range"))
                        .ToList();
                    if (lessonIssues.Count > 0)
                    {
                        session.RecordValidationRejection();
                        return RejectIssues(lessonIssues);
                    }

                    session.RecordLessonDraft(lessonDraft);
                    return """{"accepted":true}""";

                case "submit_exercises":
                    var exDraft = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftExercisesPayload);
                    if (exDraft is null || exDraft.Exercises.Count == 0)
                    {
                        session.RecordValidationRejection();
                        return Reject("invalid_exercises", "练习草稿至少须包含一道题。");
                    }

                    var exManifest = MergeCitations(baseManifest, exDraft.Citations);
                    var exTopic = new TopicFilePayload { TopicId = exDraft.TopicId, Exercises = exDraft.Exercises };
                    var exCheck = validator.ValidateTopic(exManifest, exTopic, session.AllowedEvidenceCitationIds);
                    var exIssues = exCheck.Issues
                        .Where(i => i.Code != "card_count_out_of_range")
                        .ToList();
                    if (exIssues.Count > 0)
                    {
                        session.RecordValidationRejection();
                        return RejectIssues(exIssues);
                    }

                    session.RecordExercisesDraft(exDraft);
                    return """{"accepted":true}""";

                case "submit_cards":
                    var cardDraft = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftCardsPayload);
                    if (cardDraft is null || cardDraft.Cards.Count == 0)
                    {
                        session.RecordValidationRejection();
                        return Reject("invalid_cards", "闪卡草稿至少须包含一张卡片。");
                    }

                    var cardManifest = MergeCitations(baseManifest, cardDraft.Citations);
                    var cardTopic = new TopicFilePayload { TopicId = cardDraft.TopicId, Cards = cardDraft.Cards };
                    var cardCheck = validator.ValidateTopic(cardManifest, cardTopic, session.AllowedEvidenceCitationIds);
                    var cardIssues = cardCheck.Issues
                        .Where(i => i.Code != "exercise_count_out_of_range")
                        .ToList();
                    if (cardIssues.Count > 0)
                    {
                        session.RecordValidationRejection();
                        return RejectIssues(cardIssues);
                    }

                    session.RecordCardsDraft(cardDraft);
                    return """{"accepted":true}""";

                case "submit_answer":
                    var ans = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftAnswerPayload);
                    if (ans is null || string.IsNullOrWhiteSpace(ans.ExerciseId) || string.IsNullOrWhiteSpace(ans.Answer))
                    {
                        session.RecordValidationRejection();
                        return Reject("invalid_answer", "独立解答必须包含 exercise_id 与 answer。");
                    }

                    session.RecordAnswerDraft(ans);
                    return """{"accepted":true}""";

                case "submit_verdict":
                    var verdict = JsonSerializer.Deserialize(payloadJson, ContractsJsonContext.Default.CookDraftVerdictPayload);
                    if (verdict is null || verdict.Status is not ("verified" or "corrected" or "disputed"))
                    {
                        session.RecordValidationRejection();
                        return Reject("invalid_verdict", "裁决状态仅允许 verified / corrected / disputed。");
                    }

                    session.RecordVerdictDraft(verdict);
                    return """{"accepted":true}""";

                default:
                    session.RecordValidationRejection();
                    return Reject("unknown_submit_tool", $"未授权的提交工具：{submitToolName}");
            }
        }
        catch (JsonException ex)
        {
            session.RecordValidationRejection();
            return Reject("invalid_json", $"JSON 格式无法解析（残缺或截断输出不会被执行）：{ex.Message}");
        }
    }

    private static CourseManifestPayload MergeCitations(CourseManifestPayload baseManifest, Dictionary<string, CitationPayload>? added)
    {
        if (added is null || added.Count == 0)
        {
            return baseManifest;
        }

        var merged = new Dictionary<string, CitationPayload>(baseManifest.Citations, StringComparer.Ordinal);
        foreach (var (k, v) in added)
        {
            merged[k] = v;
        }

        return baseManifest with { Citations = merged };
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
            new Dictionary<string, string> { ["accepted"] = "false", ["code"] = code, ["message"] = message },
            LearnFast.Agent.Serialization.AgentToolJsonContext.Default.DictionaryStringString);

    private static string RejectIssues(IReadOnlyList<CourseValidationIssue> issues)
    {
        var summary = string.Join("; ", issues.Select(i => $"{i.Path}[{i.Code}]:{i.Message}"));
        return Reject("validation_failed", summary);
    }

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
