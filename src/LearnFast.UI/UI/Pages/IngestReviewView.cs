using System.Globalization;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 读取检查视图（M1.6）：平板与桌面采用左清单右叠框双栏，手机端自动堆叠；统一等高控件、规范盒模型内边距与清晰语义配色。
/// </summary>
public sealed partial class IngestReviewView : Component
{
    public required IngestReviewState ReviewState { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action? OnStateChanged { get; init; }
    public Action? OnProceedToOutline { get; init; }
    public Action<string, int>? OnVisionPage { get; init; }
    public Action<string, int>? OnReOcrPage { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };
        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("ingest.title"), leadingIcon: UiIconKind.Camera, iconTone: UiTone.Warning));

        var layoutBox = new Div
        {
            Style = $"display: flex; flex-direction: {(layout.UseSplitIngestReview ? "row" : "column")}; align-items: flex-start; gap: 20px; width: 100%;"
        };
        layoutBox.Children.Add(BuildSourceListColumn(p, layout));
        layoutBox.Children.Add(BuildPageOverlayColumn(p, layout));
        root.Children.Add(layoutBox);
        root.Children.Add(BuildFooterBar(p, layout));
        return root;
    }

    private Node BuildSourceListColumn(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var widthRule = layout.UseSplitIngestReview ? $"width: {layout.IngestListWidthPx}px; flex-shrink: 0;" : "width: 100%;";
        var col = new Div
        {
            Style = $"{widthRule} display: flex; flex-direction: column; gap: 12px; box-sizing: border-box;"
        };

        foreach (var src in ReviewState.Sources)
        {
            var pageRows = new List<Node>(src.Pages.Count);
            foreach (var page in src.Pages)
            {
                var isSelected = ReviewState.SelectedSourceId == src.SourceId && ReviewState.SelectedPageNumber == page.PageNumber;
                var (tone, badgeText) = page.Status switch
                {
                    LearnFastDomainConstants.SourcePageStatuses.Confirmed => (UiTone.Success, AppStrings.Get("ingest.status_confirmed")),
                    LearnFastDomainConstants.SourcePageStatuses.Excluded => (UiTone.Neutral, AppStrings.Get("ingest.status_excluded")),
                    LearnFastDomainConstants.SourcePageStatuses.Failed => (UiTone.Danger, AppStrings.Get("ingest.status_failed")),
                    LearnFastDomainConstants.SourcePageStatuses.PendingOcr => (UiTone.Warning, AppStrings.Get("ingest.status_pending_ocr")),
                    _ => (UiTone.Warning, AppStrings.Get("ingest.status_pending_check"))
                };

                var rowHeight = layout.IsTouchLayout ? 46 : 40;
                pageRows.Add(new Div
                {
                    Style = $"height: {rowHeight}px; padding: 0 14px; cursor: pointer; display: flex; flex-direction: row; align-items: center; justify-content: space-between; gap: 8px; background-color: {(isSelected ? p.IndigoTint : "transparent")}; border-left: 3px solid {(isSelected ? p.Indigo : "transparent")}; box-sizing: border-box;",
                    OnClick = _ =>
                    {
                        ReviewState.SelectedSourceId = src.SourceId;
                        ReviewState.SelectedPageNumber = page.PageNumber;
                        OnStateChanged?.Invoke();
                    },
                    Children =
                    {
                        new Text(AppStrings.Format("ingest.page_item", page.PageNumber))
                        {
                            Style = $"font-size: 13px; font-weight: {(isSelected ? "600" : "400")}; color: {(isSelected ? p.Indigo : p.Ink)};"
                        },
                        UiPrimitives.Badge(p, badgeText, tone)
                    }
                });
            }

            col.Children.Add(UiPrimitives.SectionListCard(
                p,
                layout,
                title: AppStrings.Format("ingest.source_pages", src.Title, src.Pages.Count),
                subtitle: null,
                headerRight: null,
                rows: pageRows));
        }

        return col;
    }

    private Node BuildPageOverlayColumn(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var page = ReviewState.SelectedPage;
        var card = new Div
        {
            Style = $"flex: 1; min-width: 0; width: 100%; padding: {(layout.IsCompactPhone ? 14 : 20)}px; border-radius: {UiDesignTokens.RadiusMd}px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 14px; box-sizing: border-box;"
        };

        if (page is null || ReviewState.SelectedSource is null)
        {
            card.Children.Add(new Text(AppStrings.Get("ingest.select_page_hint")) { Style = $"font-size: 14px; color: {p.MutedInk};" });
            return card;
        }

        var srcId = ReviewState.SelectedSource.SourceId;
        var pageNo = page.PageNumber;
        card.Children.Add(new TextArea
        {
            Value = page.Text,
            Style = $"min-height:120px; width:100%; padding:12px; border-radius:8px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border};",
            OnInput = ev =>
            {
                ReviewState.ReplaceText(srcId, pageNo, ev.Value ?? string.Empty);
                OnStateChanged?.Invoke();
            }
        });

        // 叠框预览区：盒模型显式 box-sizing + 合理内边距与 overflow: hidden，彻底消除文字顶破虚线框。
        var canvas = new Div
        {
            Style = $"position: relative; width: 100%; height: 280px; border-radius: 8px; background-color: {p.Paper}; border: 1px solid {p.Border}; overflow: hidden; box-sizing: border-box;"
        };

        static string FmtPct(double value) => Math.Clamp(value, 0.0, 100.0).ToString("F1", CultureInfo.InvariantCulture);

        foreach (var line in page.Lines.Take(16))
        {
            if (line.Box.Length < 4) continue;
            var lowConf = IngestReviewState.IsLowConfidenceLine(line);
            var stroke = lowConf ? p.Cinnabar : p.Indigo;
            var bg = lowConf ? p.CinnabarTint : p.Card;
            var left = line.Box[0] * 100.0;
            var top = line.Box[1] * 100.0;
            var width = Math.Max(6.0, line.Box[2] * 100.0);
            var height = Math.Max(9.0, line.Box[3] * 100.0);

            canvas.Children.Add(new Div
            {
                Style = $"position: absolute; left: {FmtPct(left)}%; top: {FmtPct(top)}%; width: {FmtPct(width)}%; height: {FmtPct(height)}%; border: 1px solid {stroke}; background-color: {bg}; border-radius: 4px; padding: 3px 6px; box-sizing: border-box; overflow: hidden; display: flex; align-items: center;",
                Children = { new Text(line.Text) { Style = $"font-size: 11px; color: {(lowConf ? p.Cinnabar : p.Ink)}; white-space: nowrap;" } }
            });
        }

        foreach (var f in page.FormulaRegions)
        {
            if (f.Box.Length < 4) continue;
            canvas.Children.Add(new Div
            {
                Style = $"position: absolute; left: {FmtPct(f.Box[0] * 100)}%; top: {FmtPct(f.Box[1] * 100)}%; width: {FmtPct(Math.Max(12.0, f.Box[2] * 100))}%; height: {FmtPct(Math.Max(12.0, f.Box[3] * 100))}%; border: 1px dashed {p.Indigo}; background-color: {p.IndigoTint}; border-radius: 4px; padding: 4px 8px; box-sizing: border-box; overflow: hidden; display: flex; align-items: center;",
                Children = { new Text(string.IsNullOrWhiteSpace(f.Latex) ? AppStrings.Get("ingest.formula_pending") : UiPrimitives.FormatMathDisplay(f.Latex)) { Style = $"font-size: 12px; font-weight: 600; color: {p.Indigo};" } }
            });
        }

        foreach (var fig in page.FigureRegions)
        {
            if (fig.Box.Length < 4) continue;
            canvas.Children.Add(new Div
            {
                Style = $"position: absolute; left: {FmtPct(fig.Box[0] * 100)}%; top: {FmtPct(fig.Box[1] * 100)}%; width: {FmtPct(Math.Max(12.0, fig.Box[2] * 100))}%; height: {FmtPct(Math.Max(12.0, fig.Box[3] * 100))}%; border: 1px dashed {p.Ochre}; background-color: {p.OchreTint}; border-radius: 4px; padding: 6px 8px; box-sizing: border-box; overflow: hidden; display: flex; align-items: flex-start;",
                Children = { new Text(string.IsNullOrWhiteSpace(fig.Caption) ? AppStrings.Get("ingest.figure_pending") : fig.Caption) { Style = $"font-size: 11px; font-weight: 500; color: {p.OchreText}; line-height: 1.35;" } }
            });
        }

        card.Children.Add(canvas);

        var lowCount = page.Lines.Count(IngestReviewState.IsLowConfidenceLine);
        card.Children.Add(new Text(AppStrings.Format("ingest.page_metrics", page.Lines.Count, lowCount, page.FormulaRegions.Count, page.FigureRegions.Count))
        {
            Style = $"font-size: 12px; color: {p.MutedInk}; font-variant-numeric: tabular-nums;"
        });

        var actions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; justify-content: space-between; gap: 10px; width: 100%;" };
        var leftGroup = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 8px;" };
        leftGroup.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("ingest.move_up"), UiButtonVariant.Secondary, () => { ReviewState.MovePageOrder(srcId, pageNo, -1); OnStateChanged?.Invoke(); }, compact: true));
        leftGroup.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("ingest.move_down"), UiButtonVariant.Secondary, () => { ReviewState.MovePageOrder(srcId, pageNo, +1); OnStateChanged?.Invoke(); }, compact: true));
        if (OnVisionPage is not null)
            leftGroup.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("share.vision_title"), UiButtonVariant.Secondary, () => OnVisionPage(srcId, pageNo), compact: true));
        leftGroup.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("ingest.reocr"), UiButtonVariant.Secondary, () => OnReOcrPage?.Invoke(srcId, pageNo), compact: true));
        var isExcluded = page.Status == LearnFastDomainConstants.SourcePageStatuses.Excluded;
        leftGroup.Children.Add(UiPrimitives.Button(p, layout, isExcluded ? AppStrings.Get("ingest.restore") : AppStrings.Get("ingest.exclude"), UiButtonVariant.TintDanger, () => { ReviewState.ToggleExcludePage(srcId, pageNo); OnStateChanged?.Invoke(); }, compact: true));

        actions.Children.Add(leftGroup);
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("ingest.confirm_page"), UiButtonVariant.Success, () => { ReviewState.ConfirmPage(srcId, pageNo); OnStateChanged?.Invoke(); }, compact: true));
        card.Children.Add(actions);

        return card;
    }

    private Node BuildFooterBar(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var canProceed = ReviewState.CanEnterPlanning();
        var bar = new Div
        {
            Style = $"padding: 12px {(layout.IsCompactPhone ? 14 : 20)}px; border-radius: {UiDesignTokens.RadiusMd}px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 12px; width: 100%; box-sizing: border-box;"
        };

        var hint = canProceed
            ? AppStrings.Format("ingest.confirmed_summary", ReviewState.ConfirmedPageCount)
            : AppStrings.Get("ingest.blocked_hint");

        bar.Children.Add(new Text(hint) { Style = $"font-size: 13px; font-weight: 500; color: {(canProceed ? p.MossText : p.Cinnabar)};" });

        // 两个底部动作按钮共用 UiPrimitives.Button 同一规格，确保像素级等高齐平。
        var right = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
        right.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("ingest.confirm_all"), UiButtonVariant.Secondary, () => { ReviewState.ConfirmAllEligiblePages(); OnStateChanged?.Invoke(); }));
        right.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("ingest.to_outline") + " →", UiButtonVariant.Success, () => OnProceedToOutline?.Invoke(), enabled: canProceed));
        bar.Children.Add(right);
        return bar;
    }
}
