using System.Text.Json;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Chunking;

namespace LearnFast.Core.Cook;

/// <summary>大纲批准只提交可编辑的标题与主题，术语表、公式表和引用位置仍由宿主维护。</summary>
/// <remarks>版本同时绑定模型规划的输入和用户看到的那份快照，避免旧窗口批准另一次规划。</remarks>
public sealed record OutlineApproval(string Revision, string CourseTitle, IReadOnlyList<CookOutlineTopicPayload> Topics,
    bool UseExamTemplate = true)
{
    /// <summary>编辑器恢复和宿主审批使用相同的可编辑字段，样卷只从原始规划裁剪。应用后仍须校验。</summary>
    public CookOutlinePayload ApplyTo(CookOutlinePayload original) => original with
    {
        CourseTitle = CourseTitle,
        Topics = Topics,
        ExamTemplate = UseExamTemplate ? RestrictTemplate(original.ExamTemplate, Topics) : null
    };

    /// <summary>计划与审批都只能以人工标记且已确认的资料页作为样卷。规划时还要核对本轮实际读取的集合。</summary>
    public static IReadOnlySet<string> ExamPaperIds(IEnumerable<SourceManifestPayload> sources) =>
        sources.Where(source => source.IsExamPaper).SelectMany(SourceEvidence.ConfirmedPages)
            .Select(page => page.CitationId).ToHashSet(StringComparer.Ordinal);

    /// <summary>保留模板原有的考查范围。删掉最后一个指定主题时移除该节，不能把它变成全课任选。</summary>
    public static ExamTemplatePayload? RestrictTemplate(ExamTemplatePayload? template, IEnumerable<CookOutlineTopicPayload> topics)
    {
        if (template is null) return null;
        var ids = topics.Select(t => t.Id).ToHashSet(StringComparer.Ordinal);
        var sections = new List<ExamSectionBlueprintPayload>();
        foreach (var section in template.Sections)
        {
            if (section.TopicIds.Count == 0) sections.Add(section);
            else
            {
                var kept = section.TopicIds.Where(ids.Contains).ToArray();
                if (kept.Length > 0) sections.Add(section with { TopicIds = kept });
            }
        }
        return sections.Count > 0 ? template with { Sections = sections } : null;
    }

    public static string? RevisionOf(string? planKey, CookOutlinePayload? outline) =>
        string.IsNullOrEmpty(planKey) || outline is null ? null :
            ReuseKeyCalculator.ComputeTextSha256(planKey + "\n" + JsonSerializer.Serialize(outline, ContractsJsonContext.Default.CookOutlinePayload));

    /// <summary>用户只能从原大纲实际引用过、且仍有已确认原文的证据中选取出处。</summary>
    public static IReadOnlyDictionary<string, CitationPayload> Evidence(
        CookOutlinePayload outline, IEnumerable<SourceManifestPayload> sources)
    {
        var ids = CitationReferences.FromOutline(outline).ToHashSet(StringComparer.Ordinal);
        return sources.SelectMany(SourceEvidence.ConfirmedPages).Where(p => ids.Contains(p.CitationId))
            .ToDictionary(p => p.CitationId, p => p.Cite(p.Text), StringComparer.Ordinal);
    }
}
