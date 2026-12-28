using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>直接打开快速诊断、重练或考前速查，不受原课当前步骤的提问阻塞。无课文的课程也可直接练习和复习。</summary>
public sealed partial class StudyActivityView : Component
{
    public required CourseWorkspace Course { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public int Revision { get; set; }
    public ISourcePageReader? SourceReader { get; init; }
    public Action? OnReturn { get; init; }
    public Action? OnReview { get; init; }
    public Action? OnReference { get; init; }
    public Action? OnNextVariant { get; init; }
    public Action<ExerciseCardState>? OnAnswerFocus { get; init; }
    public Action<ExerciseCardState>? OnSubmit { get; init; }
    private (object Owner, string Id)? _citation;

    protected override Node Build()
    {
        var p = Palette;
        var manifest = Course.Manifest;
        var reference = Course.Activity == StudyActivity.Reference;
        var root = Column();
        var title = Course.Activity switch
        {
            StudyActivity.Reference => AppStrings.Format("today.formula_review", manifest.Title),
            StudyActivity.Diagnostic => AppStrings.Format("today.diagnostic", manifest.Title),
            StudyActivity.Mistakes => AppStrings.Get("mistakes.retry"),
            _ => AppStrings.Get("study.practice")
        };
        root.Children.Add(UiPrimitives.PageHeader(p, Layout, title));
        var actions = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
        if (Course.Activity != StudyActivity.Lesson)
            actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("study.return"), UiButtonVariant.Secondary, () => OnReturn?.Invoke()));
        if (Course.Review.CardCatalog.Count > 0)
            actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("nav.review"), UiButtonVariant.Primary, () => OnReview?.Invoke()));
        if (OnNextVariant is not null)
            actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("study.variant"), UiButtonVariant.Secondary, OnNextVariant));
        if (!reference && (manifest.FormulaSheet.Count > 0 || manifest.Glossary.Count > 0))
            actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("study.reference"), UiButtonVariant.Secondary, () => OnReference?.Invoke()));
        root.Children.Add(actions);

        if (reference)
        {
            foreach (var item in manifest.FormulaSheet)
            {
                var body = Column();
                body.Children.Add(FormulaView.Build(item.Latex, p));
                if (!string.IsNullOrWhiteSpace(item.Note)) body.Children.Add(new Text(item.Note) { Style = $"color:{p.Ink};" });
                AddReferences(body, item, item.Refs);
                root.Children.Add(UiPrimitives.SectionCard(p, Layout, title: item.Title, children: [body]));
            }
            foreach (var term in manifest.Glossary)
                root.Children.Add(UiPrimitives.SectionCard(p, Layout, title: term.Term,
                    children: [new Text(term.Definition) { Style = $"color:{p.Ink};" }]));
            if (manifest.FormulaSheet.Count == 0 && manifest.Glossary.Count == 0)
                root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("study.no_reference"), UiTone.Info));
            return root;
        }

        if (Course.Practice.Count == 0)
            root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("study.no_questions"), UiTone.Info));
        foreach (var card in Course.Practice)
        {
            var body = Column();
            body.Key = card;
            body.Children.Add(ExerciseResponse.Practice(p, Layout, card, c => OnSubmit?.Invoke(c), Invalidate,
                () => OnAnswerFocus?.Invoke(card)));
            if (card.AttemptsUsed > 0) AddReferences(body, card, card.Exercise.Refs);
            root.Children.Add(body);
        }
        return root;
    }

    private static Div Column() => new() { Style = "display:flex; flex-direction:column; gap:14px; width:100%; min-width:0;" };

    private void AddReferences(Div body, object owner, IReadOnlyList<string>? refs)
    {
        var number = 0;
        foreach (var id in (refs ?? []).Distinct(StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(id) || !Course.Manifest.Citations.TryGetValue(id, out var citation)) continue;
            // 同一出处可出现在多张卡片，只有点击的那一项展开原文。
            bool IsOpen() => _citation is { } current && ReferenceEquals(current.Owner, owner) && current.Id == id;
            body.Children.Add(UiPrimitives.Button(Palette, Layout, $"{AppStrings.Get("study.citations_title")} [{++number}]",
                UiButtonVariant.Secondary, () => { _citation = IsOpen() ? null : (owner, id); Invalidate(); }, compact: true));
            if (IsOpen())
                body.Children.Add(new SourceCitationView
                {
                    Key = (Course.Manifest.Id, id), Reader = SourceReader, CourseId = Course.Manifest.Id, Citation = citation,
                    Layout = Layout, Palette = Palette, OnClose = () => { _citation = null; Invalidate(); }
                });
        }
    }
}
