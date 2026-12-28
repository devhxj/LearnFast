using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;

namespace LearnFast.Core.Validation;

public sealed partial class CourseValidator
{
    /// <inheritdoc />
    public CourseValidationResult ValidateOutline(CookOutlinePayload outline, IReadOnlySet<string> allowedEvidenceCitationIds,
        CourseScaleProfile? scale = null, bool editedByUser = false, IReadOnlySet<string>? examPaperIds = null)
    {
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(allowedEvidenceCitationIds);
        var issues = new List<CourseValidationIssue>();
        if (!ValidTitle(outline.CourseTitle))
            issues.Add(new("$.course_title", "invalid_course_title", "请填写有效的课程标题。"));

        // 人工删减不强行补回模型生成下限。单元上限和各主题内容配额仍生效。
        var range = new CountRange(editedByUser ? 1 : scale?.Topics.Min ?? 1, scale?.Topics.Max ?? int.MaxValue);
        if (outline.Topics is null || !range.Contains(outline.Topics.Count))
            return new(false, [new("$.topics", "topic_count_out_of_range",
                scale is null ? "大纲至少包含一个主题。" : $"大纲须包含 {range} 个主题。")]);

        var topics = new Dictionary<string, CookOutlineTopicPayload>(StringComparer.Ordinal);
        for (var i = 0; i < outline.Topics.Count; i++)
        {
            var topic = outline.Topics[i];
            var path = $"$.topics[{i}]";
            if (topic is null || !IsValidTopicId(topic.Id))
            {
                issues.Add(new(path + ".id", "invalid_topic_id", "主题编号无效。"));
                continue;
            }
            if (!topics.TryAdd(topic.Id, topic))
                issues.Add(new(path + ".id", "duplicate_topic_id", "主题编号不能重复。"));
            if (!ValidTitle(topic.Title))
                issues.Add(new(path + ".title", "invalid_topic_title", "请填写有效的主题标题。"));
            if (!CourseScaleProfile.TopicWeight.Contains(topic.Weight))
                issues.Add(new(path + ".weight", "invalid_topic_weight", $"主题权重须在 {CourseScaleProfile.TopicWeight} 之间。"));
            if (topic.EstimatedMinutes < 1)
                issues.Add(new(path + ".estimated_minutes", "invalid_topic_duration", "预计用时须为正数。"));
            ValidateRefs(null, topic.SourceRefs, path + ".source_refs", allowedEvidenceCitationIds, issues);
        }

        ValidatePrerequisites(topics, issues);
        if (outline.ExamTemplate is { } exam)
        {
            if (!ReadableExamTemplate(exam, topics.ContainsKey) || !ValidTitle(exam.Title) ||
                exam.Sections.Any(section => !ValidTitle(section.Title)))
                issues.Add(new("$.exam_template", "invalid_exam_template",
                    "样卷须有有效时长、节标题、正整数题量与分值，题型和主题范围须有效。"));
            ValidateRefs(null, exam.SourceRefs, "$.exam_template.source_refs", allowedEvidenceCitationIds, issues);
            if (exam.SourceRefs?.Any(id => examPaperIds?.Contains(id) != true) == true)
                issues.Add(new("$.exam_template.source_refs", "not_exam_paper", "模板只能引用指定样卷的已确认页面。"));
        }
        if (outline.FormulaSheet is null || outline.Glossary is null ||
            outline.Glossary.Any(entry => !ValidGlossaryEntry(entry) || !ValidTitle(entry.Term) || !ValidTitle(entry.Definition)))
            issues.Add(new("$", "invalid_outline_metadata", "大纲的术语或公式表无效。"));

        var formulaIds = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < outline.FormulaSheet?.Count; i++)
        {
            var formula = outline.FormulaSheet[i];
            var path = $"$.formula_sheet[{i}]";
            if (formula is null || string.IsNullOrWhiteSpace(formula.Id) || !formulaIds.Add(formula.Id)
                || !ValidTitle(formula.Title) || !ValidFormula(formula.Latex))
            {
                issues.Add(new(path, "invalid_formula", "公式需要唯一编号、标题和可排版的 LaTeX。"));
                continue;
            }
            ValidateRefs(null, formula.Refs, path + ".refs", allowedEvidenceCitationIds, issues);
        }
        return new(issues.Count == 0, issues);
    }

    /// <summary>模型草稿与课包读取共用。时长须能精确换算成秒，单节与全卷总分须可表示。</summary>
    private static bool ReadableExamTemplate(ExamTemplatePayload? template, Func<string, bool> hasTopic)
    {
        if (template is null || string.IsNullOrWhiteSpace(template.Id) || string.IsNullOrWhiteSpace(template.Title)
            || template.DurationMinutes is <= 0 or > int.MaxValue / 60 || template.Sections is not { Count: > 0 }
            || !Strings(template.SourceRefs)) return false;
        long points = 0;
        foreach (var section in template.Sections)
        {
            if (section is null || string.IsNullOrWhiteSpace(section.Title) || section.QuestionCount <= 0 || section.PointsPerQuestion <= 0
                || !Strings(section.TopicIds) || !section.TopicIds.All(hasTopic)
                || section.ExerciseType is { } kind && !LearnFastDomainConstants.ExerciseTypes.All.Contains(kind)) return false;
            points += (long)section.QuestionCount * section.PointsPerQuestion;
            if (points > int.MaxValue) return false;
        }
        return true;
    }

    private bool ValidTitle(string? text) =>
        !string.IsNullOrWhiteSpace(text) && text.Length <= _limits.MaxBlockChars && !ContainsEmoji(text);

    private bool ValidFormula(string? latex) =>
        !string.IsNullOrWhiteSpace(latex) && latex.Length <= _limits.MaxBlockChars && _formulaCheck?.Invoke(latex) != false;

    private static bool IsValidTopicId(string id)
    {
        try
        {
            PathSandbox.ValidateSafeIdentifier(id, nameof(id));
            return true;
        }
        catch (ArgumentException)
        {
            // 大纲的编号将直接成为主题文件名，在提交阶段就返回可修复错误。
            return false;
        }
    }

    /// <summary>允许前向引用，按拓扑顺序消去没有先修要求的主题。剩余的依赖图一定含环。</summary>
    private static void ValidatePrerequisites(Dictionary<string, CookOutlineTopicPayload> topics, List<CourseValidationIssue> issues)
    {
        var remaining = new Dictionary<string, int>(StringComparer.Ordinal);
        var dependents = topics.Keys.ToDictionary(id => id, _ => new List<string>(), StringComparer.Ordinal);
        foreach (var (id, topic) in topics)
        {
            var predecessors = new HashSet<string>(StringComparer.Ordinal);
            if (topic.PrereqTopicIds is null)
            {
                issues.Add(new("$.topics", "invalid_prerequisite", "先修主题必须是编号数组。"));
                return;
            }
            foreach (var dependency in topic.PrereqTopicIds)
            {
                if (string.IsNullOrWhiteSpace(dependency) || !dependents.TryGetValue(dependency, out var next)
                    || !predecessors.Add(dependency))
                {
                    issues.Add(new("$.topics", "invalid_prerequisite", $"主题 {id} 的先修编号不存在或重复。"));
                    return;
                }
                next.Add(id);
            }
            remaining[id] = predecessors.Count;
        }
        var ready = new Queue<string>(remaining.Where(kv => kv.Value == 0).Select(kv => kv.Key));
        var visited = 0;
        while (ready.TryDequeue(out var current))
        {
            visited++;
            foreach (var next in dependents[current])
                if (--remaining[next] == 0) ready.Enqueue(next);
        }
        if (visited < topics.Count) issues.Add(new("$.topics", "cyclic_prerequisites", "主题间存在循环先修关系。"));
    }
}
