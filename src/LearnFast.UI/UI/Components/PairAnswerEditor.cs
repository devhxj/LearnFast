using AwAUI.Svg;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>逐行填写配对。标注题中点图或用键盘进入同一个输入框，答案只按原始锚点保存。</summary>
internal sealed partial class PairAnswerEditor : Component
{
    public required ThemePalette Palette { get; set; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public required ExercisePayload Exercise { get; init; }
    public required string Draft { get; set; }
    public required Action<string, bool> Save { get; set; }

    private ExercisePayload? _bound;
    private ExerciseDiagram? _diagram;
    private readonly Dictionary<string, Ref<Element>> _fields = new(StringComparer.Ordinal);
    private string? _selected;
    private int _paint;

    protected override Node Build()
    {
        if (!ReferenceEquals(_bound, Exercise))
        {
            _bound = Exercise;
            _diagram = ExerciseDiagram.Create(Exercise);
            _fields.Clear();
            _selected = null;
        }
        var p = Palette;
        var controls = new Div { Style = "display:flex; flex-direction:column; gap:8px; width:100%;" };
        var values = GradingEngine.ReadPairs(Draft);
        if (_diagram is { } diagram)
        {
            controls.Children.Add(new Text(AppStrings.Get("exercise.label_help")) { Style = $"color:{p.MutedInk};" });
            controls.Children.Add(Draw(diagram));
            foreach (var (marker, key) in diagram.KeysByMarker) AddField(marker, key);
        }
        else
        {
            // 含图的新版题目即使损坏，也不把私有部件名回退显示给学习者。
            if (Exercise.Primitives is not null)
                return UiPrimitives.AlertBanner(p, AppStrings.Get("study.visual_unavailable"), UiTone.Warning);
            foreach (var key in GradingEngine.PairKeys(Exercise)) AddField(key, key);
        }
        return controls;

        void AddField(string marker, string key)
        {
            if (!_fields.TryGetValue(marker, out var field)) _fields[marker] = field = new();
            var row = ExerciseResponse.AnswerRow();
            row.Key = marker;
            row.Children.Add(new Text(marker) { Style = $"font-weight:600; color:{(_selected == marker ? p.Cinnabar : p.Ink)};" });
            row.Children.Add(new Input
            {
                Ref = field, Value = values.GetValueOrDefault(key, ""), AriaLabel = AppStrings.Format("exercise.pair", marker),
                Style = ExerciseResponse.FieldStyle(p) + "flex:1; min-width:100px;",
                OnFocus = _ =>
                {
                    if (_diagram is null || _selected == marker) return;
                    _selected = marker;
                    Invalidate();
                },
                OnInput = e =>
                {
                    values[key] = e.Value ?? "";
                    Save(GradingEngine.WritePairs(values), true);
                }
            });
            controls.Children.Add(row);
        }
    }

    private Node Draw(ExerciseDiagram diagram)
    {
        var p = Palette;
        var spec = diagram.Spec;
        if (_selected is { } selected)
            spec = spec with
            {
                Primitives = spec.Primitives.Select(part => part.PartId == selected ?
                    part with { StrokeToken = "cinnabar", StrokeWidth = 2.5 } : part).ToArray()
            };
        var markup = DiagramSerializer.RenderToSvg(spec, BuiltinWatercolorObjects.ToCorePalette(p.ModeId), showMarkers: true);
        if (!SvgDocument.TryParse(markup, out var doc, out _) || doc is null)
            return UiPrimitives.AlertBanner(p, AppStrings.Get("study.visual_unavailable"), UiTone.Warning);
        return new DrawingSurface
        {
            AriaLabel = AppStrings.Get("exercise.label_canvas"), Height = Layout.IsCompactPhone ? 210 : 260,
            Style = "width:100%; flex-shrink:0; cursor:crosshair;", PaintVersion = ++_paint,
            Draw = context => doc.Draw(context.DrawingContext, context.ContentBox,
                new SvgRenderOptions { TextRenderer = new TextEngineSvgTextRenderer(context.TextEngine) }),
            OnPointerUp = ev =>
            {
                if (DiagramViewport.Project(ev, doc.ViewBox) is not { } point) return;
                // 圆心和形状边缘都能选中，编号优先于相交的笔画。
                var marker = spec.Primitives.LastOrDefault(part => part.PartId is not null &&
                    DiagramSelection.Center(part) is { } center &&
                    double.Hypot(point.X - center.X, point.Y - center.Y) <= DiagramSerializer.MarkerRadius)?.PartId
                    ?? DiagramSelection.Select(spec, [point], 2.5).FirstOrDefault();
                if (marker is not null && _fields.TryGetValue(marker, out var field)) field.Current?.Focus();
            }
        };
    }
}
