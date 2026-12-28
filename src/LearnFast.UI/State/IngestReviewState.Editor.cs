using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.App.State;

/// <summary>键盘和口述共享页内选择。切页、重识别、修改内容都会使旧输入失效。</summary>
public sealed partial class IngestReviewState
{
    private ReviewRegionKey? _selection;
    public long EditorRevision { get; private set; }
    public bool CanEdit => SelectedPage?.Status is Status.PendingCheck or Status.PendingOcr or Status.Confirmed;

    public ReviewRegionKey SelectedRegion => _selection ??= DefaultRegion(SelectedPage);

    private static ReviewRegionKey DefaultRegion(SourcePagePayload? page)
    {
        if (page is null) return ReviewRegionKey.WholePage;
        for (var i = 0; i < page.Lines.Count; i++)
            if (IsLowConfidenceLine(page.Lines[i])) return new(ReviewRegionKind.Line, i);
        if (page.Lines.Count > 0) return new(ReviewRegionKind.Line, 0);
        if (page.FormulaRegions.Count > 0) return new(ReviewRegionKind.Formula, Id: page.FormulaRegions[0].RegionId);
        if (page.FigureRegions.Count > 0) return new(ReviewRegionKind.Figure, Id: page.FigureRegions[0].RegionId);
        return ReviewRegionKey.WholePage;
    }

    private static bool Exists(SourcePagePayload page, ReviewRegionKey key) => key.Kind switch
    {
        ReviewRegionKind.Line => key.LineIndex >= 0 && key.LineIndex < page.Lines.Count,
        ReviewRegionKind.Formula => page.FormulaRegions.Any(r => r.RegionId == key.Id),
        ReviewRegionKind.Figure => page.FigureRegions.Any(r => r.RegionId == key.Id),
        _ => key == ReviewRegionKey.WholePage
    };

    private void ResetEditor()
    {
        DiscardRecognition();
        _selection = null;
        EditorRevision++;
    }

    public bool SelectRegion(ReviewRegionKey key)
    {
        if (!CanEdit || SelectedPage is not { } page || !Exists(page, key)) return false;
        if (SelectedRegion != key)
        {
            DiscardRecognition();
            _selection = key;
            EditorRevision++;
        }
        return true;
    }

    public string EditorText
    {
        get
        {
            if (!CanEdit || SelectedPage is not { } page) return string.Empty;
            var key = SelectedRegion;
            return key.Kind switch
            {
                ReviewRegionKind.Line => page.Lines[key.LineIndex].Text,
                ReviewRegionKind.Formula => page.FormulaRegions.First(r => r.RegionId == key.Id).Latex ?? "",
                ReviewRegionKind.Figure => page.FigureRegions.First(r => r.RegionId == key.Id).Caption ?? "",
                _ => page.Text
            };
        }
    }

    /// <summary>只接受当前控件发出的编辑。整页替换需要用户先明确切到正文编辑器。</summary>
    public void ChangeEditorText(string sourceId, int page, ReviewRegionKey key, string value)
    {
        if (sourceId != SelectedSourceId || page != SelectedPageNumber || !CanEdit || key != SelectedRegion) return;
        switch (key.Kind)
        {
            case ReviewRegionKind.Page: ReplaceText(sourceId, page, value); break;
            case ReviewRegionKind.Line: UpdateLineText(sourceId, page, key.LineIndex, value); break;
            case ReviewRegionKind.Formula: UpdateFormulaLatex(sourceId, page, key.Id!, value); break;
            case ReviewRegionKind.Figure: UpdateFigureCaption(sourceId, page, key.Id!, value); break;
        }
    }
}
