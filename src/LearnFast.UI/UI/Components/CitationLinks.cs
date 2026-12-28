using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>按当前条目的引用顺序提供出处按钮。每个条目只展开自己的原文，同一课的其他题目不共享展开状态。</summary>
internal sealed partial class CitationLinks : Component
{
    public required CourseManifestPayload Manifest { get; init; }
    public required IReadOnlyList<string> References { get; init; }
    public required ThemePalette Palette { get; set; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public ISourcePageReader? Reader { get; init; }
    private readonly State<string?> _active = new(null);

    protected override Node Build()
    {
        var root = new Div { Style = "display:flex; flex-direction:column; gap:8px; width:100%; min-width:0;" };
        var buttons = ExerciseResponse.AnswerRow();
        var ids = References.Where(id => !string.IsNullOrWhiteSpace(id) && Manifest.Citations.ContainsKey(id))
            .Distinct(StringComparer.Ordinal).ToArray();
        var selected = _active.Value;
        for (var index = 0; index < ids.Length; index++)
        {
            var id = ids[index];
            buttons.Children.Add(UiPrimitives.Button(Palette, Layout, $"{AppStrings.Get("study.citations_title")} [{index + 1}]",
                selected == id ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary,
                () => _active.Value = _active.Value == id ? null : id, compact: true));
        }
        if (ids.Length > 0) root.Children.Add(buttons);
        if (selected is not null && ids.Contains(selected, StringComparer.Ordinal))
            root.Children.Add(new SourceCitationView
            {
                Key = (Manifest.Id, selected), Reader = Reader, CourseId = Manifest.Id, Citation = Manifest.Citations[selected],
                Palette = Palette, Layout = Layout, OnClose = () => _active.Value = null
            });
        return root;
    }
}
