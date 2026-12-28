using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Cook;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;
using LearnFast.Core.Validation;

namespace LearnFast.App.UI.Components;

/// <summary>课程与主题标题就地编辑。主题行始终以主题 ID 为键，避免增删和校验提示打断输入法会话。</summary>
public sealed partial class OutlineEditorView : Component
{
    public required OutlineEditorState Editor { get; init; }
    public required ThemePalette Palette { get; init; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public int Revision { get; set; }
    public string? CourseId { get; init; }
    public ISourcePageReader? Reader { get; init; }
    public Action? OnEdit { get; init; }
    public Action? OnApprove { get; init; }
    public Action<CourseCoverDraft>? OnGenerateCover { get; init; }
    private string? _previewTopic;
    private string? _previewCitation;
    private string? _focusTopic;
    private readonly Ref<Element> _newTitle = new();

    private void Change(Action edit)
    {
        edit();
        OnEdit?.Invoke();
        Invalidate();
    }

    protected override Node Build()
    {
        var draft = Editor.Draft;
        var p = Palette;
        var issue = Editor.FirstIssue;
        var root = new Div { Style = "display:flex; flex-direction:column; gap:12px; width:100%; min-width:0;" };
        var actions = Row();
        actions.Children.Add(Button("outline.start_cook", () => OnApprove?.Invoke(), UiButtonVariant.Success,
            issue is null && !Editor.Cover.Generating));
        actions.Children.Add(Button("outline.add", () => Change(() =>
        {
            Editor.AddTopic();
            _focusTopic = Editor.Draft.Topics[^1].Id;
        }), enabled: Editor.CanAdd));
        actions.Children.Add(Button("outline.reset", () => Change(() =>
        {
            Editor.Reset();
            _previewTopic = _previewCitation = null;
        }), UiButtonVariant.Ghost, Editor.HasChanges));
        var name = Title("course", draft.CourseTitle, AppStrings.Get("outline.name"), Editor.RenameCourse);
        root.Children.Add(UiPrimitives.SectionCard(p, Layout, title: AppStrings.Get("outline.name"),
            subtitle: AppStrings.Format("outline.count", draft.Topics.Count), headerRight: Layout.IsCompactPhone ? null : actions,
            children: Layout.IsCompactPhone ? [name, actions] : [name]));

        if (OnGenerateCover is not null || Editor.Cover.Selected is not null || Editor.Cover.Preview is not null)
            root.Children.Add(new CourseCoverEditor
            {
                Key = Editor.Cover, Draft = Editor.Cover, Palette = p, Layout = Layout, Revision = Revision,
                OnGenerate = OnGenerateCover, OnEdit = OnEdit
            });
        if (Editor.HasExamPaper) root.Children.Add(ExamTemplatePreview());
        var list = new Div { Style = $"display:flex; flex-direction:column; width:100%; background-color:{p.CardGlass}; border:1px solid {p.BorderSoft}; border-radius:16px; box-sizing:border-box;" };
        for (var i = 0; i < draft.Topics.Count; i++) list.Children.Add(TopicRow(draft.Topics[i], i));
        root.Children.Add(list);
        if (issue is not null)
        {
            var message = issue.Code switch
            {
                "invalid_course_title" or "invalid_topic_title" => "outline.title_required",
                "unauthorized_citation" or "missing_citation" => "outline.citation_required",
                _ => "outline.invalid"
            };
            root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get(message), UiTone.Warning));
        }
        UseEffect(() =>
        {
            if (_focusTopic is not null)
            {
                _focusTopic = null;
                _newTitle.Current?.Focus();
            }
            return null;
        }, [_focusTopic]);
        return root;
    }

    private Node ExamTemplatePreview()
    {
        if (Editor.AvailableTemplate is not { } template)
            return UiPrimitives.AlertBanner(Palette, AppStrings.Get("outline.no_paper"), UiTone.Warning);
        var enabled = Editor.Draft.ExamTemplate is not null;
        var actions = Row();
        actions.Children.Add(Button(enabled ? "outline.skip_paper" : "outline.keep_paper",
            () => Change(Editor.ToggleExamTemplate), enabled ? UiButtonVariant.Secondary : UiButtonVariant.TintInfo));
        foreach (var id in template.SourceRefs)
            if (Editor.Evidence.TryGetValue(id, out var citation))
                actions.Children.Add(UiPrimitives.Button(Palette, Layout,
                    SourceLabel.Format(Editor.SourceName(citation.SourceId), citation.Locator), UiButtonVariant.TintInfo,
                    () => Preview("", id), compact: true));
        var children = new List<Node> { actions };
        if (_previewTopic == "" && _previewCitation is { } selected && Editor.Evidence.TryGetValue(selected, out var original))
            children.Add(new SourceCitationView
            {
                Key = selected, CourseId = CourseId ?? "", Citation = original, Reader = Reader,
                Palette = Palette, Layout = Layout, OnClose = () => Preview("", selected)
            });
        if (enabled)
            foreach (var section in template.Sections)
                children.Add(UiPrimitives.AlignedRow(Palette, Layout, section.Title,
                    section.ExerciseType is { } kind ? AppStrings.Get("exercise.kind." + kind) : null,
                    UiPrimitives.Badge(Palette, AppStrings.Format("exam.section", section.QuestionCount, section.PointsPerQuestion), UiTone.Info)));
        return UiPrimitives.SectionCard(Palette, Layout, template.Title, enabled
            ? AppStrings.Format("exam.preview", template.Sections.Sum(s => s.QuestionCount),
                template.Sections.Sum(s => (long)s.QuestionCount * s.PointsPerQuestion), template.DurationMinutes)
            : AppStrings.Get("outline.weighted_exam"), children: children.ToArray());
    }

    private Node TopicRow(CookOutlineTopicPayload topic, int index)
    {
        var p = Palette;
        var border = index == 0 ? "" : $"border-top:1px solid {p.DividerSoft};";
        var body = new Div
        {
            Key = topic.Id,
            Style = $"{border} padding:14px 18px; display:flex; flex-direction:column; gap:8px; width:100%; box-sizing:border-box;"
        };
        var main = Row();
        main.Children.Add(new Text($"{index + 1:D2}") { Style = $"color:{p.MutedInk}; font-size:13px;" });
        main.Children.Add(Title(topic.Id, topic.Title, AppStrings.Format("outline.topic_name", index + 1),
            title => Editor.RenameTopic(topic.Id, title)));
        var buttons = Layout.IsCompactPhone ? Row() : main;
        buttons.Children.Add(new Text(AppStrings.Get("outline.weight")) { Style = $"color:{p.MutedInk}; font-size:12px;" });
        buttons.Children.Add(WeightButton(topic.Id, -1, topic.Weight > CourseScaleProfile.TopicWeight.Min));
        buttons.Children.Add(UiPrimitives.Badge(p, topic.Weight.ToString(System.Globalization.CultureInfo.InvariantCulture), UiTone.Info));
        buttons.Children.Add(WeightButton(topic.Id, 1, topic.Weight < CourseScaleProfile.TopicWeight.Max));
        buttons.Children.Add(Button("outline.remove", () => Change(() => Editor.RemoveTopic(topic.Id)),
            UiButtonVariant.TintDanger, Editor.Draft.Topics.Count > 1));
        body.Children.Add(main);
        if (buttons != main) body.Children.Add(buttons);

        var refs = Row();
        refs.Children.Add(new Text(AppStrings.Format("outline.minutes", topic.EstimatedMinutes))
            { Style = $"font-size:12px; color:{p.MutedInk};" });
        foreach (var id in topic.SourceRefs)
        {
            if (!Editor.Evidence.TryGetValue(id, out var citation)) continue;
            var label = SourceLabel.Format(Editor.SourceName(citation.SourceId), citation.Locator);
            refs.Children.Add(UiPrimitives.Button(p, Layout, label, UiButtonVariant.TintInfo,
                () => Preview(topic.Id, id), compact: true));
        }
        if (Editor.Evidence.Count > 1)
            refs.Children.Add(Button("outline.sources", () => Preview(topic.Id, null), UiButtonVariant.Ghost));
        body.Children.Add(refs);
        if (_previewTopic != topic.Id) return body;
        if (_previewCitation is { } selected && Editor.Evidence.TryGetValue(selected, out var original))
        {
            body.Children.Add(new SourceCitationView
            {
                Key = selected, CourseId = CourseId ?? "", Citation = original, Reader = Reader,
                Palette = p, Layout = Layout, OnClose = () => Preview(topic.Id, selected)
            });
        }
        else
        {
            var choices = Row();
            foreach (var (id, citation) in Editor.Evidence)
            {
                var active = topic.SourceRefs.Contains(id);
                var label = (active ? "✓ " : "+ ") + SourceLabel.Format(Editor.SourceName(citation.SourceId), citation.Locator);
                choices.Children.Add(UiPrimitives.Button(p, Layout, label,
                    active ? UiButtonVariant.TintSuccess : UiButtonVariant.Secondary,
                    () => Change(() => Editor.ToggleReference(topic.Id, id)), compact: true, enabled: !active || topic.SourceRefs.Count > 1));
            }
            body.Children.Add(choices);
        }
        return body;
    }

    private Input Title(string id, string value, string label, Action<string> update) => new()
    {
        Ref = _focusTopic == id ? _newTitle : null, Key = id, AriaLabel = label, Placeholder = label, Value = value,
        Style = $"flex:1; min-width:0; padding:9px 12px; box-sizing:border-box; border:1px solid {Palette.Border}; border-radius:8px; color:{Palette.Ink}; background-color:{Palette.Paper};",
        OnInput = ev => Change(() => update(ev.Value ?? ""))
    };

    private void Preview(string topic, string? citation)
    {
        _previewTopic = _previewTopic == topic && _previewCitation == citation ? null : topic;
        _previewCitation = citation;
        Invalidate();
    }

    private Node WeightButton(string id, int delta, bool enabled) => UiPrimitives.Button(Palette, Layout,
        delta < 0 ? "−" : "+", UiButtonVariant.Secondary, () => Change(() => Editor.AdjustWeight(id, delta)),
        compact: true, enabled: enabled);

    private Node Button(string key, Action click, UiButtonVariant variant = UiButtonVariant.Secondary, bool enabled = true) =>
        UiPrimitives.Button(Palette, Layout, AppStrings.Get(key), variant, click, compact: true, enabled: enabled);

    private static Div Row() => new() { Style = "display:flex; flex-direction:row; align-items:center; flex-wrap:wrap; gap:8px; min-width:0;" };
}
