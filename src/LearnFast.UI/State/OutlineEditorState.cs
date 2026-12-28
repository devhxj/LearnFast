using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Cook;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Enhancers;

namespace LearnFast.App.State;

/// <summary>一份待批准大纲的编辑会话。可以恢复未提交的输入，审批版本与证据集合固定到用户看到的原规划。</summary>
public sealed class OutlineEditorState
{
    private readonly CookOutlinePayload _original;
    private readonly string _revision;
    private readonly ICourseValidator? _validator;
    private readonly HashSet<string> _allowed;
    private readonly IReadOnlySet<string> _examPaperIds;
    private readonly Dictionary<string, string> _titles;

    public OutlineEditorState(CookOutlinePayload outline, string? revision, CourseScaleProfile scale,
        IReadOnlyList<SourceManifestPayload> sources, ICourseValidator? validator, CourseArtwork? cover = null)
    {
        Cover = new(cover);
        Draft = _original = outline;
        _revision = revision ?? string.Empty;
        _validator = validator;
        Scale = scale;
        SelectedScale = scale.Tier;
        Evidence = OutlineApproval.Evidence(outline, sources);
        _allowed = Evidence.Keys.ToHashSet(StringComparer.Ordinal);
        _examPaperIds = OutlineApproval.ExamPaperIds(sources);
        _titles = sources.ToDictionary(s => s.SourceId, s => s.Title, StringComparer.Ordinal);
    }

    public CookOutlinePayload Draft { get; private set; }
    public CourseCoverDraft Cover { get; }
    public CourseScaleProfile Scale { get; }
    public string SelectedScale { get; private set; }
    public void SelectScale(string tier)
    {
        if (SelectedScale == tier) return;
        Cover.Cancel();
        SelectedScale = CourseScaleProfile.Resolve(tier).Tier;
    }

    internal OutlineEditsPayload? Capture() => !HasChanges && Scale.Tier == SelectedScale ? null :
        new(_revision, Draft.CourseTitle, Draft.Topics, Draft.ExamTemplate is not null, SelectedScale);

    /// <summary>允许用户接着填未完成的标题。其他结构与证据问题均不能绕过宿主校验，异常草稿只退回原规划。</summary>
    internal bool Restore(OutlineEditsPayload edits, bool reviewingSources = false)
    {
        if (edits.Revision != _revision || _validator is null || edits.CourseTitle is null ||
            edits.Topics is not { Count: > 0 } topics || topics.Count > Scale.Topics.Max ||
            topics.Any(t => t is not { Id.Length: > 0, Title: not null, PrereqTopicIds: not null, SourceRefs: not null }) ||
            !CourseScaleProfile.All.Any(s => s.Tier == edits.ScaleTier)) return false;
        var candidate = new OutlineApproval(_revision, edits.CourseTitle, topics, edits.UseExamTemplate).ApplyTo(_original);
        // 重新校对期间一部分原文尚未确认。手稿只能使用原规划内的编号，不能引入新的引用。
        // 这里的临时集合仅用于恢复输入，FirstIssue 和宿主批准仍只接受当前已确认的资料。
        var known = reviewingSources ? CitationReferences.FromOutline(_original).ToHashSet(StringComparer.Ordinal) : _allowed;
        var papers = reviewingSources ? (_original.ExamTemplate?.SourceRefs ?? []).ToHashSet(StringComparer.Ordinal) : _examPaperIds;
        var check = _validator.ValidateOutline(candidate, known, Scale, editedByUser: true, examPaperIds: papers);
        if (check.Issues.Any(i => i.Code is not ("invalid_course_title" or "invalid_topic_title"))) return false;
        Draft = candidate;
        SelectedScale = edits.ScaleTier;
        return true;
    }
    public IReadOnlyDictionary<string, CitationPayload> Evidence { get; }
    public bool HasChanges => !ReferenceEquals(Draft, _original);
    public bool CanAdd => Draft.Topics.Count < Scale.Topics.Max && Evidence.Count > 0;
    public string SourceName(string id) => _titles.GetValueOrDefault(id, id);
    public CourseValidationIssue? FirstIssue => _validator?.ValidateOutline(Draft, _allowed, Scale, editedByUser: true,
        examPaperIds: _examPaperIds).Issues.FirstOrDefault();
    public bool HasExamPaper => _examPaperIds.Count > 0;
    public ExamTemplatePayload? AvailableTemplate => OutlineApproval.RestrictTemplate(_original.ExamTemplate, Draft.Topics);

    public void ToggleExamTemplate() => Draft = Draft with { ExamTemplate = Draft.ExamTemplate is null ? AvailableTemplate : null };

    public OutlineApproval Approve() => new(_revision, Draft.CourseTitle.Trim(), Draft.Topics
        .Select(t => t with { Title = t.Title.Trim() }).ToArray(), Draft.ExamTemplate is not null);

    public void Reset() => Draft = _original;
    public void RenameCourse(string name) => Draft = Draft with { CourseTitle = name };
    public void RenameTopic(string id, string name) => Update(id, topic => topic with { Title = name });

    public void AdjustWeight(string id, int delta)
    {
        var weights = CourseScaleProfile.TopicWeight;
        Update(id, topic => topic with { Weight = Math.Clamp(topic.Weight + delta, weights.Min, weights.Max) });
    }

    public void AddTopic()
    {
        if (!CanAdd) return;
        var topic = new CookOutlineTopicPayload
        {
            Id = $"u-{Guid.NewGuid():N}", Title = "", EstimatedMinutes = Scale.MinutesPerTopic,
            SourceRefs = [Evidence.Keys.First()]
        };
        Draft = Draft with { Topics = [.. Draft.Topics, topic] };
    }

    public void RemoveTopic(string id)
    {
        if (Draft.Topics.Count <= 1) return;
        // 移除先修主题时同时去掉指向它的边，保留其他先修关系与原有主题编号。
        Draft = Draft with
        {
            Topics = Draft.Topics.Where(t => t.Id != id).Select(t => t.PrereqTopicIds.Contains(id)
                ? t with { PrereqTopicIds = t.PrereqTopicIds.Where(p => p != id).ToArray() } : t).ToArray()
        };
        if (Draft.ExamTemplate is not null) Draft = Draft with { ExamTemplate = AvailableTemplate };
    }

    public void ToggleReference(string topicId, string citationId)
    {
        if (!_allowed.Contains(citationId)) return;
        Update(topicId, topic =>
        {
            if (!topic.SourceRefs.Contains(citationId)) return topic with { SourceRefs = [.. topic.SourceRefs, citationId] };
            return topic.SourceRefs.Count > 1
                ? topic with { SourceRefs = topic.SourceRefs.Where(id => id != citationId).ToArray() }
                : topic;
        });
    }

    private void Update(string id, Func<CookOutlineTopicPayload, CookOutlineTopicPayload> transform) =>
        Draft = Draft with { Topics = Draft.Topics.Select(t => t.Id == id ? transform(t) : t).ToArray() };
}
