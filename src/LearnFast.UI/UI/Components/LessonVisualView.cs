using AwAUI;
using AwAUI.Graphics;
using AwAUI.Svg;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Layout;
using LearnFast.Core.Validation;

namespace LearnFast.App.UI.Components;

/// <summary>教学图版。图片只走已确认资料引用，函数图和命名图元在本机求值。缩放和圈选不会改动原课程。</summary>
public sealed partial class LessonVisualView : Component
{
    public required ContentBlockPayload Block { get; init; }
    public required CourseManifestPayload Manifest { get; init; }
    public required ThemePalette Palette { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public ISourcePageReader? SourceReader { get; init; }
    public Action<string>? OnAsk { get; set; }
    private readonly Dictionary<string, double> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(double X, double Y)> _stroke = [];
    private readonly HashSet<string> _selected = new(StringComparer.Ordinal);
    private FunctionPlot? _plot;
    private double _zoom = 1;
    private bool _expanded;
    private int _paint;
    private long? _drawing;

    private ContentBlockPayload? _boundBlock;
    private CourseManifestPayload? _boundManifest;
    private (string Mode, DiagramSpec? Spec, SvgDocument? Document)? _vector;

    protected override Node Build()
    {
        var p = Palette;
        var plot = Block.Type == LearnFastDomainConstants.BlockTypes.FunctionPlot;
        // 首次 Build 早于 OnMount。切换课文或接纳新的属性时，滑杆与选区也必须跟随内容重置。
        if (!ReferenceEquals(_boundBlock, Block) || !ReferenceEquals(_boundManifest, Manifest))
        {
            _boundBlock = Block;
            _boundManifest = Manifest;
            _plot = plot ? FunctionPlot.Create(Block) : null;
            _vector = null;
            _zoom = 1;
            _expanded = false;
            _drawing = null;
            _stroke.Clear();
            _selected.Clear();
            _values.Clear();
        }
        var title = Block.Title ?? AppStrings.Get(plot ? "study.default_plot_title" : "study.default_diagram_title");
        var frame = new Div
        {
            Style = $"padding:12px; border-radius:16px; background-color:{p.SurfaceSubtleGlass}; border:1px solid {p.BorderSoft}; display:flex; flex-direction:column; gap:10px; width:100%; box-sizing:border-box;",
            Children = { new Text(title) { Style = $"font-size:14px; font-weight:700; color:{p.Ink};" } }
        };
        if (!plot && LessonContent.PictureReference(Block) is { } image && Manifest.Citations.TryGetValue(image, out var citation))
            frame.Children.Add(new SourceCitationView
            {
                Key = (Manifest.Id, image), CourseId = Manifest.Id, Reader = SourceReader, Citation = citation,
                PictureOnly = true, Layout = Layout, Palette = Palette
            });
        else DrawVector(frame, title, plot);
        if (!string.IsNullOrWhiteSpace(Block.Caption))
            frame.Children.Add(new Text(Block.Caption) { Style = $"color:{p.MutedInk}; font-size:14px;" });
        return frame;
    }

    // 轨迹预览只改变覆盖层。直到配色、选区或函数参数改变，沿用已验证的图形与本机解析结果。
    private (string Mode, DiagramSpec? Spec, SvgDocument? Document) ResolveVector(bool plot)
    {
        var p = Palette;
        var spec = plot ? _plot?.Draw(_values, _zoom) : Block.Kind switch
        {
            _ when LessonContent.IsUnitCircle(Block) => BuiltinWatercolorObjects.UnitCircle,
            LearnFastDomainConstants.AssetSourceKinds.Primitives => LessonContent.ResolveDiagram(Block),
            _ => null
        };
        string? markup = null;
        if (spec is not null)
        {
            var colored = _selected.Count == 0 ? spec : spec with
            {
                Primitives = spec.Primitives.Select(part => part.SelectionId is { } id && _selected.Contains(id)
                    ? part with { StrokeToken = "cinnabar", StrokeWidth = Math.Min(20, part.StrokeWidth + 1.2) } : part).ToArray()
            };
            try { markup = DiagramSerializer.RenderToSvg(colored, BuiltinWatercolorObjects.ToCorePalette(p.ModeId)); }
            catch (InvalidOperationException)
            {
                // 旧课的图元展开后可能超过字节预算，继续显示图注与可用控制。
            }
        }
        else if (!plot && Block.Kind == LearnFastDomainConstants.AssetSourceKinds.Svg) markup = LessonContent.ValidSvg(Block);
        else if (!plot && Block.Kind == LearnFastDomainConstants.AssetSourceKinds.Mermaid && Block.Mermaid is { } source
            && BuiltinWatercolorObjects.TryRenderMermaidOrFallback(source, p.IsDark) is { Ok: true } rendered) markup = rendered.Content;

        var document = markup is not null && SvgDocument.TryParse(markup, out var parsed, out _) ? parsed : null;
        return (p.ModeId, spec, document);
    }

    private void DrawVector(Div frame, string title, bool plot)
    {
        var p = Palette;
        if (_vector is null || _vector.Value.Mode != p.ModeId) _vector = ResolveVector(plot);
        var (_, spec, doc) = _vector.Value;
        if (doc is not null)
        {
            var selectable = OnAsk is not null && spec?.Primitives.Any(part => part.SelectionId is { Length: > 0 }) == true;
            frame.Children.Add(new DrawingSurface
            {
                AriaLabel = AppStrings.Format("study.visual_canvas", title), Height = _expanded ? 420 : 210,
                Style = $"width:100%; flex-shrink:0; cursor:{(selectable ? "crosshair" : "default")};",
                PaintVersion = ++_paint,
                Draw = context =>
                {
                    var box = context.ContentBox;
                    if (box.Width <= 0 || box.Height <= 0) return;
                    var dc = context.DrawingContext;
                    doc.Draw(dc, box, new SvgRenderOptions { TextRenderer = new TextEngineSvgTextRenderer(context.TextEngine) });
                    if (_stroke.Count < 2) return;
                    var bounds = Fit(box, doc.ViewBox);
                    var points = _stroke.Select(v => new Point(bounds.X + (float)(v.X - doc.ViewBox.X) * bounds.Width / doc.ViewBox.Width,
                        bounds.Y + (float)(v.Y - doc.ViewBox.Y) * bounds.Height / doc.ViewBox.Height)).ToArray();
                    dc.DrawPolyline(points, new SolidColorBrush(Color.Parse(p.Cinnabar)), new Stroke(2));
                },
                OnPointerDown = !selectable ? null : ev =>
                {
                    if (_drawing is not null || !AddPoint(ev, doc.ViewBox)) return;
                    _drawing = ev.PointerId;
                },
                OnPointerMove = !selectable ? null : ev =>
                {
                    if (_drawing == ev.PointerId && AddPoint(ev, doc.ViewBox)) Invalidate();
                },
                OnPointerUp = !selectable ? null : ev =>
                {
                    if (_drawing != ev.PointerId) return;
                    AddPoint(ev, doc.ViewBox);
                    foreach (var id in DiagramSelection.Select(spec!, _stroke, 2.5))
                        if (!_selected.Add(id)) _selected.Remove(id);
                    _vector = null;
                    CancelStroke();
                },
                OnPointerCancel = _ => CancelStroke(), OnPointerLeave = _ => CancelStroke()
            });
            if (selectable)
            {
                var parts = Row();
                foreach (var part in spec!.Primitives.Where(part => part.SelectionId is { Length: > 0 }).DistinctBy(part => part.SelectionId))
                {
                    var id = part.SelectionId!;
                    parts.Children.Add(UiPrimitives.Button(p, Layout, part.Label ?? id,
                        _selected.Contains(id) ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                        () => { if (!_selected.Add(id)) _selected.Remove(id); _vector = null; Invalidate(); }, compact: true));
                }
                frame.Children.Add(parts);
                if (_selected.Count != 0)
                {
                    var excerpt = DiagramSerializer.DescribeSelectedParts(spec, spec.Primitives.Select(part => part.SelectionId)
                        .OfType<string>().Where(_selected.Contains));
                    frame.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("study.ask_parts"), UiButtonVariant.TintInfo,
                        () => OnAsk?.Invoke(excerpt)));
                }
            }
        }
        else frame.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("study.visual_unavailable"), UiTone.Warning));
        var tools = Row();
        tools.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(_expanded ? "study.shrink" : "study.enlarge"),
            UiButtonVariant.Secondary, () => { _expanded = !_expanded; Invalidate(); }, compact: true));
        if (_plot is not null) PlotControls(frame, tools, _plot);
        frame.Children.Add(tools);
    }

    private void PlotControls(Div frame, Div tools, FunctionPlot plot)
    {
        void Change(double zoom)
        {
            _vector = null;
            _zoom = zoom;
            _selected.Clear();
            Invalidate();
        }
        foreach (var parameter in plot.Parameters)
        {
            var value = _values.GetValueOrDefault(parameter.Name, parameter.Value);
            frame.Children.Add(new Text($"{parameter.Name} = {value:G4}") { Style = $"color:{Palette.Ink};" });
            frame.Children.Add(new AwAUI.Controls.Slider
            {
                Key = parameter.Name, Name = parameter.Name, AriaLabel = parameter.Name, Minimum = parameter.Min, Maximum = parameter.Max, Value = value, SmallChange = parameter.Step,
                ValueChanged = next =>
                {
                    var steps = Math.Round((next - parameter.Min) / parameter.Step);
                    _values[parameter.Name] = Math.Clamp(parameter.Min + steps * parameter.Step, parameter.Min, parameter.Max);
                    Change(_zoom);
                }
            });
        }
        tools.Children.Add(UiPrimitives.Button(Palette, Layout, "−", UiButtonVariant.Secondary, () => Change(_zoom / 2),
            enabled: _zoom > 0.25, compact: true));
        tools.Children.Add(UiPrimitives.Button(Palette, Layout, "+", UiButtonVariant.Secondary, () => Change(_zoom * 2),
            enabled: _zoom < 8, compact: true));
        tools.Children.Add(UiPrimitives.Button(Palette, Layout, AppStrings.Get("study.plot_reset"), UiButtonVariant.Secondary,
            () => { _values.Clear(); Change(1); }, compact: true));
        var center = plot.XMin + (plot.XMax - plot.XMin) / 2;
        var radius = (plot.XMax - plot.XMin) / (2 * _zoom);
        frame.Children.Add(new Text($"x ∈ [{center - radius:G4}, {center + radius:G4}]") { Style = $"color:{Palette.MutedInk};" });
    }

    private static Div Row() => new() { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px; width:100%;" };

    private static Rect Fit(Rect box, Rect view)
    {
        var scale = Math.Min(box.Width / view.Width, box.Height / view.Height);
        var width = view.Width * scale;
        var height = view.Height * scale;
        return new Rect(box.X + (box.Width - width) / 2, box.Y + (box.Height - height) / 2, width, height);
    }

    // 选区只使用本地 SVG 的 viewBox，保留居中留白。命中测试和预览使用同一变换，限制长按积累的点数。
    private bool AddPoint(PointerEvent ev, Rect view)
    {
        if (ev.CurrentTarget is not { } target || _stroke.Count >= 256 || view.Width <= 0 || view.Height <= 0) return false;
        var bounds = Fit(target.GetBoundingClientRect(), view);
        if (bounds.Width <= 0 || bounds.Height <= 0 || !bounds.Contains(ev.Position)) return false;
        _stroke.Add((view.X + (ev.Position.X - bounds.X) * view.Width / bounds.Width,
            view.Y + (ev.Position.Y - bounds.Y) * view.Height / bounds.Height));
        return true;
    }

    private void CancelStroke()
    {
        if (_drawing is null) return;
        _drawing = null;
        _stroke.Clear();
        Invalidate();
    }
}
