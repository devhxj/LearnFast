using System.Globalization;
using AwAUI;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>单页识别编辑器。页码和资料编号决定挂载身份，页内更新仅替换页面快照，保留输入法焦点。</summary>
public sealed partial class PageCorrectionEditor : Component
{
    public required IngestReviewState Review { get; init; }
    public required string SourceId { get; init; }
    public required SourcePagePayload Page { get; set; }
    public required ThemePalette Palette { get; init; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public string? CourseId { get; init; }
    public ISourcePageReader? Reader { get; init; }
    public Action? OnChanged { get; init; }

    private readonly Ref<Element> _editor = new();
    private ReviewRegionKind? _drawing;
    private Point? _firstCorner;
    private bool _focusNext;

    private sealed record Region(ReviewRegionKey Key, PageMark Mark, string Label, string Text, bool Uncertain = false);

    private List<Region> Regions()
    {
        var list = new List<Region>(Page.Lines.Count + Page.FormulaRegions.Count + Page.FigureRegions.Count);
        for (var i = 0; i < Page.Lines.Count; i++)
        {
            var line = Page.Lines[i];
            var low = IngestReviewState.IsLowConfidenceLine(line);
            var confidence = line.EditedByUser ? AppStrings.Get("ingest.corrected") :
                line.CorrectedByModel ? AppStrings.Get("ingest.proofread_line") :
                line.Confidence.ToString("P0", CultureInfo.InvariantCulture);
            list.Add(new(new(ReviewRegionKind.Line, i), new(line.Box, low ? Palette.Cinnabar : Palette.Indigo),
                AppStrings.Format("ingest.line", i + 1, confidence), line.Text, low));
        }
        for (var i = 0; i < Page.FormulaRegions.Count; i++)
        {
            var formula = Page.FormulaRegions[i];
            list.Add(new(new(ReviewRegionKind.Formula, Id: formula.RegionId), new(formula.Box, Palette.Indigo, Dashed: true),
                AppStrings.Format("ingest.formula", i + 1), formula.Latex ?? ""));
        }
        for (var i = 0; i < Page.FigureRegions.Count; i++)
        {
            var figure = Page.FigureRegions[i];
            list.Add(new(new(ReviewRegionKind.Figure, Id: figure.RegionId), new(figure.Box, Palette.Ochre, Dashed: true),
                AppStrings.Format("ingest.caption", i + 1), figure.Caption ?? ""));
        }
        return list;
    }

    protected override Node Build()
    {
        var p = Palette;
        var regions = Regions();
        var selection = Review.SelectedRegion;
        var selected = regions.FirstOrDefault(r => r.Key == selection) ??
            regions.FirstOrDefault(r => r.Uncertain) ?? regions.FirstOrDefault();
        var root = new Div { Style = "display:flex; flex-direction:column; gap:10px; width:100%; min-width:0;" };

        if (Reader is not null && CourseId is not null && Page.ImagePath is { Length: > 0 } path)
        {
            var image = new SourcePageImage(CourseId, SourceId, path);
            root.Children.Add(new PageImageView
            {
                Key = image, Reader = Reader, Image = image, Palette = p,
                Height = Layout.IsCompactPhone ? 218 : 265,
                Marks = regions.Select(r => r.Mark with { Selected = r.Key == selection }).ToArray(),
                FirstCorner = _firstCorner, OnPick = point => Pick(regions, point)
            });
            root.Children.Add(BuildAnnotationTools(regions));
        }
        else if (Reader is not null && CourseId is not null && selection.Kind == ReviewRegionKind.Figure &&
            Page.FigureRegions.FirstOrDefault(f => f.RegionId == selection.Id)?.CropPath is { Length: > 0 } picture)
        {
            var image = new SourcePageImage(CourseId, SourceId, picture, IsCrop: true);
            root.Children.Add(new PageImageView { Key = image, Reader = Reader, Image = image, Palette = p,
                Height = Layout.IsCompactPhone ? 218 : 265 });
        }

        if (regions.Count > 0)
        {
            root.Children.Add(new Text(AppStrings.Format("ingest.page_metrics", Page.Lines.Count, regions.Count(r => r.Uncertain),
                Page.FormulaRegions.Count, Page.FigureRegions.Count)) { Style = $"font-size:12px; color:{p.MutedInk};" });
            root.Children.Add(BuildNavigation(regions, selected!));
        }

        if (selection == ReviewRegionKey.WholePage || selected is null)
        {
            if (Page.Lines.Count > 0)
                root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("ingest.replace_warning"), UiTone.Warning));
            root.Children.Add(new TextArea
            {
                Key = "page-text", Ref = _editor, AriaLabel = AppStrings.Get("ingest.full_text"),
                Value = Page.Text, Style = $"min-height:120px; {EditorStyle()}",
                OnInput = ev =>
                {
                    Review.ChangeEditorText(SourceId, Page.PageNumber, ReviewRegionKey.WholePage, ev.Value ?? "");
                    OnChanged?.Invoke();
                }
            });
        }
        else
        {
            root.Children.Add(new Input
            {
                Key = selected.Key, Ref = _editor, AriaLabel = selected.Label, Value = selected.Text, Style = EditorStyle(),
                OnInput = ev =>
                {
                    Review.ChangeEditorText(SourceId, Page.PageNumber, selected.Key, ev.Value ?? "");
                    OnChanged?.Invoke();
                }
            });
            if (selected.Key.Kind == ReviewRegionKind.Line && selected.Key.LineIndex < Page.Lines.Count &&
                Page.Lines[selected.Key.LineIndex] is { OriginalText: { } original, IsTable: false } && original != selected.Text)
                root.Children.Add(new Text(AppStrings.Format("ingest.original_line", original))
                    { Style = $"font-size:13px; color:{p.MutedInk};" });
            if (selected.Key.Kind == ReviewRegionKind.Formula && !string.IsNullOrWhiteSpace(selected.Text))
                root.Children.Add(FormulaView.Build(selected.Text, p));
        }

        // Ref 在本次渲染提交后才指向新编辑器。仅主动选择时聚焦，流式更新或普通重绘不抢焦点。
        UseEffect(() =>
        {
            if (_focusNext)
            {
                _focusNext = false;
                _editor.Current?.Focus();
            }
            return null;
        }, [selection, _focusNext]);
        return root;
    }

    private string EditorStyle() => $"width:100%; box-sizing:border-box; padding:10px 12px; border-radius:8px; color:{Palette.Ink}; background-color:{Palette.Paper}; border:1px solid {Palette.Border};";

    private static Div Toolbar() => new() { Style = "display:flex; flex-direction:row; flex-wrap:wrap; align-items:center; gap:8px; width:100%;" };

    private Node Button(string key, Action action, UiButtonVariant variant = UiButtonVariant.Secondary) =>
        UiPrimitives.Button(Palette, Layout, AppStrings.Get(key), variant, action, compact: true);

    private Node BuildAnnotationTools(List<Region> regions)
    {
        var row = Toolbar();
        if (_drawing is null)
        {
            row.Children.Add(Button("ingest.add_formula", () => StartDrawing(ReviewRegionKind.Formula)));
            row.Children.Add(Button("ingest.add_figure", () => StartDrawing(ReviewRegionKind.Figure)));
            if (regions.Any(r => r.Key.Kind == ReviewRegionKind.Line))
                row.Children.Add(new Text(AppStrings.Get("ingest.line_hint")) { Style = $"font-size:12px; color:{Palette.MutedInk};" });
        }
        else
        {
            row.Children.Add(Button("ingest.cancel_region", () => StartDrawing(null)));
            row.Children.Add(new Text(AppStrings.Get(_firstCorner is null ? "ingest.first_corner" : "ingest.next_corner"))
                { Style = $"font-size:13px; color:{Palette.Indigo};" });
        }
        return row;
    }

    private Node BuildNavigation(List<Region> regions, Region selected)
    {
        var row = Toolbar();
        var index = regions.IndexOf(selected);
        if (Review.SelectedRegion != ReviewRegionKey.WholePage)
        {
            row.Children.Add(new Text(selected.Label)
                { Style = $"font-size:13px; font-weight:600; white-space:nowrap; flex-shrink:0; color:{(selected.Uncertain ? Palette.Cinnabar : Palette.Ink)};" });
            if (index > 0) row.Children.Add(Button("ingest.previous_region", () => Select(regions[index - 1].Key)));
            if (index + 1 < regions.Count) row.Children.Add(Button("ingest.next_region", () => Select(regions[index + 1].Key)));
            var nextLow = regions.Skip(index + 1).Concat(regions.Take(index)).FirstOrDefault(r => r.Uncertain);
            if (nextLow is not null) row.Children.Add(Button("ingest.next_low", () => Select(nextLow.Key), UiButtonVariant.TintDanger));
            if (selected.Key.Id is { } id)
                row.Children.Add(Button("ingest.remove_region", () =>
                {
                    Review.RemoveRegion(SourceId, Page.PageNumber, selected.Key.Kind, id);
                    OnChanged?.Invoke();
                }, UiButtonVariant.TintDanger));
            row.Children.Add(Button("ingest.full_text", () => Select(null)));
        }
        else row.Children.Add(UiPrimitives.Button(Palette, Layout, selected.Label, UiButtonVariant.Secondary,
            () => Select(selected.Key), compact: true));
        return row;
    }

    private void Select(ReviewRegionKey? key)
    {
        if (!Review.SelectRegion(key ?? ReviewRegionKey.WholePage)) return;
        _focusNext = true;
        StartDrawing(null);
        OnChanged?.Invoke();
    }

    private void StartDrawing(ReviewRegionKind? kind)
    {
        _drawing = kind;
        _firstCorner = null;
        Invalidate();
    }

    private void Pick(List<Region> regions, Point point)
    {
        if (_drawing is not { } kind)
        {
            // 文字框和手工框可能重叠。先选较小的框，所有框仍可通过前后按钮访问。
            var hit = regions.Where(r => r.Mark.Bounds(new Rect(0, 0, 1, 1))?.Contains(point) == true)
                .MinBy(r => r.Mark.Box[2] * r.Mark.Box[3]);
            if (hit is not null) Select(hit.Key);
            return;
        }
        if (_firstCorner is not { } corner)
        {
            _firstCorner = point;
            Invalidate();
            return;
        }
        double[] box = [Math.Min(corner.X, point.X), Math.Min(corner.Y, point.Y),
            Math.Abs((double)point.X - corner.X), Math.Abs((double)point.Y - corner.Y)];
        var id = Review.AddRegion(SourceId, Page.PageNumber, kind, box);
        if (id is null) return;
        Select(new ReviewRegionKey(kind, Id: id));
    }

}
