using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Platform;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>笔画结束时保存一次完整草稿，取消只丢弃当前笔画。数值框直接更新同一组采样值。</summary>
internal sealed partial class CurveAnswerEditor : Component
{
    public required ThemePalette Palette { get; set; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public required ExercisePayload Exercise { get; init; }
    public required string Draft { get; set; }
    public required Action<string, bool> Save { get; set; }

    private PredictionPlot? _plot;
    private ExercisePayload? _bound;
    private string? _loaded;
    private string? _observed;
    private int _paint;
    private long? _pointer;
    private string? _beforeStroke;
    private string? _undo;
    private const float Gutter = 7;

    protected override Node Build()
    {
        // 指针抬起可能先触发子树重绘，父组件随后才回传新草稿。旧 Prop 不能在这两帧间重置撤回记录。
        if (_plot is null || !ReferenceEquals(_bound, Exercise) || (_observed != Draft && _loaded != Draft))
        {
            _plot = new(Exercise, Draft);
            _loaded = Draft;
            _bound = Exercise;
            _pointer = null;
            _undo = null;
        }
        _observed = Draft;
        var plot = _plot;
        var p = Palette;
        if (!plot.IsDrawable) return UiPrimitives.AlertBanner(p, AppStrings.Get("study.visual_unavailable"), UiTone.Warning);
        var box = new Div { Style = "display:flex; flex-direction:column; gap:8px; width:100%;" };
        box.Children.Add(new Text(AppStrings.Get("exercise.curve_help")) { Style = $"color:{p.MutedInk};" });
        var scale = ExerciseResponse.AnswerRow();
        scale.Children.Add(new Text(FormattableString.Invariant($"x ∈ [{plot.Positions[0]}, {plot.Positions[^1]}]    y ∈ [{plot.Range.Min}, {plot.Range.Max}]"))
            { Style = $"color:{p.Ink};" });
        if (plot.CanResize)
        {
            AddScale("y × 2", 2);
            AddScale("y ÷ 2", .5);
        }
        box.Children.Add(scale);
        box.Children.Add(Canvas(plot));
        var fields = ExerciseResponse.AnswerRow();
        for (var i = 0; i < plot.Positions.Count; ++i)
        {
            var index = i;
            var x = plot.Positions[i].ToString(CultureInfo.InvariantCulture);
            var field = new Div { Key = index, Style = "width:116px; display:flex; flex-direction:column; gap:4px;" };
            field.Children.Add(new Text($"x = {x}") { Style = $"font-size:12px; color:{p.MutedInk};" });
            field.Children.Add(new Input
            {
                AriaLabel = AppStrings.Format("exercise.sample", x), Value = plot.Samples[index],
                Style = ExerciseResponse.FieldStyle(p) + "width:100%;",
                OnInput = e =>
                {
                    plot.Samples[index] = e.Value ?? "";
                    _undo = null;
                    Commit(plot);
                }
            });
            fields.Children.Add(field);
        }
        box.Children.Add(fields);
        if (plot.Samples.Where((s, i) => s.Length > 0 && plot.Y(i) is null).Any())
            box.Children.Add(new Text(AppStrings.Get("exercise.curve_outside")) { Style = $"color:{p.CinnabarText};" });
        var actions = ExerciseResponse.AnswerRow();
        actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("exercise.stroke_undo"), UiButtonVariant.Secondary,
            () => { if (_undo is { } previous) Restore(previous); }, compact: true, enabled: _undo is not null));
        actions.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("exercise.clear"), UiButtonVariant.Ghost,
            () => Restore(""), compact: true, enabled: Draft.Length != 0));
        box.Children.Add(actions);
        return box;

        void AddScale(string label, double factor) => scale.Children.Add(UiPrimitives.Button(p, Layout, label, UiButtonVariant.Secondary,
            () => { plot.Resize(factor); Invalidate(); }, compact: true));

        void Restore(string draft)
        {
            _undo = null;
            GradingEngine.ReadSamples(Exercise, draft).CopyTo(plot.Samples, 0);
            Commit(plot);
        }
    }

    private void Commit(PredictionPlot plot)
    {
        _loaded = GradingEngine.WriteSamples(plot.Samples);
        Save(_loaded, true);
        Invalidate();
    }

    private DrawingSurface Canvas(PredictionPlot plot)
    {
        var p = Palette;
        var grid = Color.Parse(p.Border);
        var ink = Color.Parse(p.Indigo);
        return new DrawingSurface
        {
            AriaLabel = AppStrings.Get("exercise.curve_canvas"), Height = 200, PaintVersion = ++_paint,
            Style = $"width:100%; flex-shrink:0; cursor:crosshair; background-color:{p.Paper};",
            Draw = ctx =>
            {
                if (PlotArea(ctx.ContentBox) is not { } area) return;
                var dc = ctx.DrawingContext;
                for (var i = 0; i <= 4; ++i)
                {
                    var y = area.Y + area.Height * i / 4;
                    dc.DrawLine(new Point(area.X, y), new Point(area.X + area.Width, y), grid, new Stroke(1));
                }
                if (plot.Range.Min < 0 && plot.Range.Max > 0)
                {
                    var zero = area.Y + area.Height * (float)(plot.Range.Max / (plot.Range.Max - plot.Range.Min));
                    dc.DrawLine(new Point(area.X, zero), new Point(area.X + area.Width, zero), Color.Parse(p.MutedInk), new Stroke(1));
                }
                Point? last = null;
                for (var i = 0; i < plot.Samples.Length; ++i)
                {
                    var x = area.X + (float)plot.X(i) * area.Width;
                    dc.DrawLine(new Point(x, area.Y), new Point(x, area.Y + area.Height), grid, new Stroke(1));
                    if (plot.Y(i) is not { } y) { last = null; continue; }
                    var sample = new Point(x, area.Y + (float)y * area.Height);
                    if (last is { } previous) dc.DrawLine(previous, sample, ink, new Stroke(2));
                    dc.FillEllipse(new Rect(x - 4, sample.Y - 4, 8, 8), ink);
                    last = sample;
                }
            },
            OnPointerDown = ev =>
            {
                if (_pointer is not null || ev.PointerType == PointerType.Mouse && ev.Button != PointerButtons.Left) return;
                _pointer = ev.PointerId;
                _beforeStroke = _loaded;
                ev.CurrentTarget?.SetPointerCapture(ev.PointerId);
                DrawAt(ev);
            },
            OnPointerMove = ev => { if (_pointer == ev.PointerId) DrawAt(ev); },
            OnPointerUp = ev =>
            {
                if (_pointer != ev.PointerId) return;
                _pointer = null;
                DrawAt(ev);
                plot.EndStroke();
                ev.CurrentTarget?.ReleasePointerCapture(ev.PointerId);
                _undo = _beforeStroke;
                Commit(plot);
            },
            OnPointerCancel = ev =>
            {
                if (_pointer != ev.PointerId) return;
                _pointer = null;
                plot.EndStroke();
                GradingEngine.ReadSamples(Exercise, _beforeStroke ?? "").CopyTo(plot.Samples, 0);
                Invalidate();
            }
        };

        void DrawAt(PointerEvent ev)
        {
            if (ev.CurrentTarget is not { } target || PlotArea(target.GetBoundingClientRect()) is not { } area) return;
            plot.Draw((ev.Position.X - area.X) / area.Width, (ev.Position.Y - area.Y) / area.Height);
            Invalidate();
        }
    }

    private static Rect? PlotArea(Rect box) => box.Width > Gutter * 2 && box.Height > Gutter * 2
        ? new Rect(box.X + Gutter, box.Y + Gutter, box.Width - 2 * Gutter, box.Height - 2 * Gutter) : null;
}
