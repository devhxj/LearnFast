using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 读取检查视图（M1.6）：左侧资料与页序清单，右侧页图叠框（朱砂低置信度描边、虚线公式框与图示图注），底部确认门禁。
/// </summary>
public sealed class IngestReviewView : Component
{
    public required IngestReviewState ReviewState { get; init; }
    public required ThemePalette Palette { get; init; }
    public Action? OnStateChanged { get; init; }
    public Action? OnProceedToOutline { get; init; }
    public Action<string, int>? OnReOcrPage { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };
        root.Children.Add(new Text(AppStrings.Get("ingest.title")) { Style = $"font-size: 22px; font-weight: 700; color: {p.Ink};" });

        var layout = new Div { Style = "display: flex; flex-direction: row; gap: 16px;" };
        layout.Children.Add(BuildSourceListColumn(p));
        layout.Children.Add(BuildPageOverlayColumn(p));
        root.Children.Add(layout);
        root.Children.Add(BuildFooterBar(p));
        return root;
    }

    private Node BuildSourceListColumn(ThemePalette p)
    {
        var col = new Div
        {
            Style = $"width: 280px; padding: 14px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;"
        };

        foreach (var src in ReviewState.Sources)
        {
            col.Children.Add(new Text(AppStrings.Format("ingest.source_pages", src.Title, src.Pages.Count)) { Style = $"font-size: 13px; font-weight: 600; color: {p.Ink};" });
            foreach (var page in src.Pages)
            {
                var isSelected = ReviewState.SelectedSourceId == src.SourceId && ReviewState.SelectedPageNumber == page.PageNumber;
                var badgeColor = page.Status switch
                {
                    LearnFastDomainConstants.SourcePageStatuses.Confirmed => p.Moss,
                    LearnFastDomainConstants.SourcePageStatuses.Excluded => p.MutedInk,
                    LearnFastDomainConstants.SourcePageStatuses.Failed => p.Cinnabar,
                    _ => p.Ochre
                };
                var badgeText = page.Status switch
                {
                    LearnFastDomainConstants.SourcePageStatuses.Confirmed => AppStrings.Get("ingest.status_confirmed"),
                    LearnFastDomainConstants.SourcePageStatuses.Excluded => AppStrings.Get("ingest.status_excluded"),
                    LearnFastDomainConstants.SourcePageStatuses.Failed => AppStrings.Get("ingest.status_failed"),
                    LearnFastDomainConstants.SourcePageStatuses.PendingOcr => AppStrings.Get("ingest.status_pending_ocr"),
                    _ => AppStrings.Get("ingest.status_pending_check")
                };

                var row = new Div
                {
                    Style = $"padding: 6px 10px; border-radius: 6px; cursor: pointer; display: flex; flex-direction: row; justify-content: space-between; background-color: {(isSelected ? p.Paper : p.Card)}; border: 1px solid {(isSelected ? p.Indigo : p.Border)};",
                    OnClick = _ =>
                    {
                        ReviewState.SelectedSourceId = src.SourceId;
                        ReviewState.SelectedPageNumber = page.PageNumber;
                        OnStateChanged?.Invoke();
                    },
                    Children =
                    {
                        new Text(AppStrings.Format("ingest.page_item", page.PageNumber)) { Style = $"font-size: 12px; color: {p.Ink};" },
                        new Text(badgeText) { Style = $"font-size: 11px; color: {badgeColor};" }
                    }
                };
                col.Children.Add(row);
            }
        }

        return col;
    }

    private Node BuildPageOverlayColumn(ThemePalette p)
    {
        var page = ReviewState.SelectedPage;
        var card = new Div
        {
            Style = $"flex: 1; padding: 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 12px;"
        };

        if (page is null || ReviewState.SelectedSource is null)
        {
            card.Children.Add(new Text(AppStrings.Get("ingest.select_page_hint")) { Style = $"font-size: 14px; color: {p.MutedInk};" });
            return card;
        }

        var srcId = ReviewState.SelectedSource.SourceId;
        var pageNo = page.PageNumber;

        // 叠框预览区（归一化坐标映射为相对百分比，低置信度用朱砂描边，公式用虚线靛青框）。
        var canvas = new Div
        {
            Style = $"position: relative; width: 100%; height: 260px; border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border}; overflow: hidden;"
        };

        foreach (var line in page.Lines.Take(16))
        {
            if (line.Box.Length < 4) continue;
            var lowConf = IngestReviewState.IsLowConfidenceLine(line);
            var stroke = lowConf ? p.Cinnabar : p.Indigo;
            var left = line.Box[0] * 100.0;
            var top = line.Box[1] * 100.0;
            var width = Math.Max(4.0, line.Box[2] * 100.0);
            var height = Math.Max(5.0, line.Box[3] * 100.0);

            canvas.Children.Add(new Div
            {
                Style = $"position: absolute; left: {left:F1}%; top: {top:F1}%; width: {width:F1}%; height: {height:F1}%; border: 1px solid {stroke}; padding: 1px 3px;",
                Children = { new Text(line.Text) { Style = $"font-size: 11px; color: {(lowConf ? p.Cinnabar : p.Ink)};" } }
            });
        }

        foreach (var f in page.FormulaRegions)
        {
            if (f.Box.Length < 4) continue;
            canvas.Children.Add(new Div
            {
                Style = $"position: absolute; left: {f.Box[0] * 100:F1}%; top: {f.Box[1] * 100:F1}%; width: {Math.Max(8.0, f.Box[2] * 100):F1}%; height: {Math.Max(8.0, f.Box[3] * 100):F1}%; border: 1px dashed {p.Indigo};",
                Children = { new Text(string.IsNullOrWhiteSpace(f.Latex) ? AppStrings.Get("ingest.formula_pending") : f.Latex) { Style = $"font-size: 10px; color: {p.Indigo};" } }
            });
        }

        foreach (var fig in page.FigureRegions)
        {
            if (fig.Box.Length < 4) continue;
            canvas.Children.Add(new Div
            {
                Style = $"position: absolute; left: {fig.Box[0] * 100:F1}%; top: {fig.Box[1] * 100:F1}%; width: {Math.Max(8.0, fig.Box[2] * 100):F1}%; height: {Math.Max(8.0, fig.Box[3] * 100):F1}%; border: 1px dashed {p.Ochre};",
                Children = { new Text(string.IsNullOrWhiteSpace(fig.Caption) ? AppStrings.Get("ingest.figure_pending") : fig.Caption) { Style = $"font-size: 10px; color: {p.Ochre};" } }
            });
        }

        card.Children.Add(canvas);

        var lowCount = page.Lines.Count(IngestReviewState.IsLowConfidenceLine);
        card.Children.Add(new Text(AppStrings.Format("ingest.page_metrics", page.Lines.Count, lowCount, page.FormulaRegions.Count, page.FigureRegions.Count))
        {
            Style = $"font-size: 12px; color: {p.MutedInk};"
        });

        var actions = new Div { Style = "display: flex; flex-direction: row; gap: 8px; flex-wrap: wrap;" };
        actions.Children.Add(SmallButton(p, AppStrings.Get("ingest.move_up"), p.MutedInk, () => { ReviewState.MovePageOrder(srcId, pageNo, -1); OnStateChanged?.Invoke(); }));
        actions.Children.Add(SmallButton(p, AppStrings.Get("ingest.move_down"), p.MutedInk, () => { ReviewState.MovePageOrder(srcId, pageNo, +1); OnStateChanged?.Invoke(); }));
        var isExcluded = page.Status == LearnFastDomainConstants.SourcePageStatuses.Excluded;
        actions.Children.Add(SmallButton(p, isExcluded ? AppStrings.Get("ingest.restore") : AppStrings.Get("ingest.exclude"), p.Cinnabar, () => { ReviewState.ToggleExcludePage(srcId, pageNo); OnStateChanged?.Invoke(); }));
        actions.Children.Add(SmallButton(p, AppStrings.Get("ingest.reocr"), p.Indigo, () => OnReOcrPage?.Invoke(srcId, pageNo)));
        actions.Children.Add(SmallButton(p, AppStrings.Get("ingest.confirm_page"), p.Moss, () => { ReviewState.ConfirmPage(srcId, pageNo); OnStateChanged?.Invoke(); }));
        card.Children.Add(actions);

        return card;
    }

    private Node BuildFooterBar(ThemePalette p)
    {
        var canProceed = ReviewState.CanEnterPlanning();
        var bar = new Div
        {
            Style = $"padding: 12px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: row; justify-content: space-between; align-items: center;"
        };

        var hint = canProceed
            ? AppStrings.Format("ingest.confirmed_summary", ReviewState.ConfirmedPageCount)
            : AppStrings.Get("ingest.blocked_hint");

        bar.Children.Add(new Text(hint) { Style = $"font-size: 13px; color: {(canProceed ? p.Moss : p.Cinnabar)};" });

        var right = new Div { Style = "display: flex; flex-direction: row; gap: 8px;" };
        right.Children.Add(SmallButton(p, AppStrings.Get("ingest.confirm_all"), p.Indigo, () => { ReviewState.ConfirmAllEligiblePages(); OnStateChanged?.Invoke(); }));
        right.Children.Add(new Div
        {
            Style = $"padding: 6px 14px; border-radius: 8px; background-color: {(canProceed ? p.Moss : p.MutedInk)}; cursor: {(canProceed ? "pointer" : "default")};",
            OnClick = _ =>
            {
                if (canProceed)
                {
                    OnProceedToOutline?.Invoke();
                }
            },
            Children = { new Text(AppStrings.Get("ingest.to_outline")) { Style = $"font-size: 13px; color: {p.Card};" } }
        });
        bar.Children.Add(right);
        return bar;
    }

    private static Node SmallButton(ThemePalette p, string label, string bg, Action onClick) => new Div
    {
        Style = $"padding: 6px 12px; border-radius: 6px; background-color: {bg}; cursor: pointer;",
        OnClick = _ => onClick(),
        Children = { new Text(label) { Style = $"font-size: 12px; color: {p.Card};" } }
    };
}
