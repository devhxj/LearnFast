using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Core.Layout;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 读取检查视图（M1.6）：平板与桌面采用左清单右叠框双栏，手机端自动堆叠；统一等高控件、规范盒模型内边距与清晰语义配色。
/// </summary>
public sealed partial class IngestReviewView : Component
{
    public required IngestReviewState ReviewState { get; init; }
    public ISourcePageReader? SourceReader { get; init; }
    public string? CourseId { get; init; }
    public string? AttachmentTitle { get; init; }
    public Action? OnDiscardAttachment { get; init; }
    public required ThemePalette Palette { get; init; }
    /// <summary>同一份材料的编辑版本。更换 ReviewState 才重建编辑器，逐字修改只更新内容。</summary>
    public int Revision { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action? OnStateChanged { get; init; }
    public Action? OnProceedToOutline { get; init; }
    /// <summary>已有大纲且只查看资料时直接返回。实际修改后须明确重新规划并再审大纲。</summary>
    public bool HasOutline { get; set; }
    public bool NeedsReplanning { get; set; }
    public Action<string, int, ReviewRegionKey?>? OnProofreadPage { get; set; }
    public Action<string, int, ReviewRegionKey?>? OnVisionPage { get; set; }
    public Action<string, int>? OnReOcrPage { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };
        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("ingest.title"),
            trailing: AttachmentTitle is not null && OnDiscardAttachment is not null
                ? UiPrimitives.Button(p, layout, AppStrings.Get("ingest.discard_attachment"), UiButtonVariant.Secondary, OnDiscardAttachment) : null,
            leadingIcon: UiIconKind.Camera, iconTone: UiTone.Warning));

        var layoutBox = new Div
        {
            Style = $"display: flex; flex-direction: {(layout.UseSplitIngestReview ? "row" : "column")}; align-items: flex-start; gap: 20px; width: 100%;"
        };
        layoutBox.Children.Add(BuildSourceListColumn(p, layout));
        layoutBox.Children.Add(BuildPageOverlayColumn(p, layout));
        if (HasOutline && NeedsReplanning)
            root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("ingest.replan_notice"), UiTone.Warning));
        root.Children.Add(BuildFooterBar(p, layout));
        root.Children.Add(layoutBox);
        return root;
    }

    // 同一次检查可以调序、编辑和替换页面，资料和各自的页数不变。只缓存位置，每次渲染从当前快照读内容。
    // 这样在千页讲义内逐字校对时，AwAUI 可复用列表和滚动位置，不必为所有行重复建树。
    private sealed record SourceRow(int Source, int? Page);
    private SourceRow[]? _rows;
    private readonly Ref<Element> _list = new();

    private Node BuildSourceListColumn(ThemePalette p, AdaptiveLayoutProfile layout)
    {
        var widthRule = layout.UseSplitIngestReview ? $"width:{layout.IngestListWidthPx}px; flex-shrink:0;" : "width:100%;";
        var rowHeight = layout.IsTouchLayout ? 46 : 40;
        if (_rows is null)
        {
            _rows = ReviewState.Sources.SelectMany((src, i) =>
                Enumerable.Range(0, src.Pages.Count).Select(j => new SourceRow(i, j)).Prepend(new(i, null))).ToArray();
            // 深页首次挂载时尚无行元素。先按虚拟列表的估算高度定位，后续实测高度修正由列表自身锚定。
            // 只在创建行表时定位一次，不能在逐字编辑、切换选中行或用户手动滚动后再次跳转。
            var selected = Array.FindIndex(_rows, row => row.Page is { } index &&
                ReviewState.Sources[row.Source].SourceId == ReviewState.SelectedSourceId &&
                ReviewState.Sources[row.Source].Pages[index].PageNumber == ReviewState.SelectedPageNumber);
            if (selected > 1) Root?.RequestAfterLayout(() =>
            {
                if (_list.Current?.ScrollController is not { OffsetY: 0, MaxOffset.Y: > 0 } scroll) return;
                var center = (selected + .5) * rowHeight;
                if (center + rowHeight / 2d > scroll.ViewportSize.Height)
                    scroll.JumpTo(0, center - scroll.ViewportSize.Height / 2);
            });
        }
        return new AwAUI.Controls.ItemsControl
        {
            Ref = _list,
            Style = $"{widthRule} max-height:{(layout.UseSplitIngestReview ? 560 : 200)}px; overflow:auto; box-sizing:border-box; border:1px solid {p.BorderSoft}; background-color:{p.CardGlass}; border-radius:{UiDesignTokens.RadiusLg}px;",
            IsVirtualized = true,
            // 标题和低置信度提示可能换行，使用实测高度，避免遮住下一项。
            ItemHeight = null, EstimatedItemHeight = rowHeight,
            ItemsSource = _rows,
            ItemTemplate = item => BuildSourceRow((SourceRow)item!, p, layout, rowHeight)
        };
    }

    private Node BuildSourceRow(SourceRow row, ThemePalette p, AdaptiveLayoutProfile layout, int rowHeight)
    {
        var src = ReviewState.Sources[row.Source];
        if (row.Page is not { } index)
            return UiPrimitives.SectionListCard(p, layout, AppStrings.Format("ingest.source_pages", src.Title, src.Pages.Count),
                ReadingMethod(src), headerRight: null, rows: []);
        var page = src.Pages[index];
        var isSelected = ReviewState.SelectedSourceId == src.SourceId && ReviewState.SelectedPageNumber == page.PageNumber;
        var (tone, badgeText) = page.Status switch
        {
            Status.Confirmed => (UiTone.Success, AppStrings.Get("ingest.status_confirmed")),
            Status.Excluded => (UiTone.Neutral, AppStrings.Get("ingest.status_excluded")),
            Status.Failed => (UiTone.Danger, AppStrings.Get("ingest.status_failed")),
            _ when !SourceEvidence.HasContent(page) => (UiTone.Warning, AppStrings.Get("ingest.blank")),
            Status.PendingOcr => (UiTone.Warning, AppStrings.Get("ingest.status_pending_ocr")),
            _ => (UiTone.Warning, AppStrings.Get("ingest.status_pending_check"))
        };

        var flags = new List<string>();
        if (page.Status is not (Status.Failed or Status.Excluded))
        {
            if (page.Recognition is { OrientationDegrees: not 0 }) flags.Add(AppStrings.Get("ingest.direction"));
            var count = page.Lines.Count(IngestReviewState.IsLowConfidenceLine);
            if (count > 0) flags.Add(AppStrings.Format("ingest.low_count", count));
        }
        var location = SourceLabel.Location(SourceEvidence.Locate(src, page));
        var details = new Div { Style = "display:flex; flex-direction:column; min-width:0; gap:3px;" };
        details.Children.Add(new Text(location)
        {
            Style = $"font-size:13px; font-weight:{(isSelected ? "600" : "400")}; color:{(isSelected ? p.Indigo : p.Ink)};"
        });
        if (flags.Count > 0)
            details.Children.Add(new Text(string.Join(" · ", flags)) { Style = $"font-size:12px; color:{p.Cinnabar};" });
        // 资料行只有一个动作。页名固定，识别警告和确认状态作为说明，避免读屏器重复朗读子节点。
        var item = new Button
        {
            AriaLabel = location,
            Style = $"border-bottom: 1px solid {p.DividerSoft}; min-height: {rowHeight}px; padding: 6px 12px; cursor: pointer; display: flex; flex-direction: row; align-items: center; justify-content: space-between; gap: 8px; background-color: {(isSelected ? p.IndigoTint : "transparent")}; border-left: 3px solid {(isSelected ? p.Indigo : "transparent")}; box-sizing: border-box;",
            OnClick = _ =>
            {
                ReviewState.SelectedSourceId = src.SourceId;
                ReviewState.SelectedPageNumber = page.PageNumber;
                OnStateChanged?.Invoke();
            },
            Children =
            {
                details,
                UiPrimitives.Badge(p, badgeText, tone)
            }
        };
        item.Attributes.Add("aria-description", string.Join(" · ", new[] { src.Title, badgeText }.Concat(flags)));
        if (isSelected) item.Attributes.Add("aria-current", "page");
        return item;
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

        var source = ReviewState.SelectedSource;
        var srcId = source.SourceId;
        var pageNo = page.PageNumber;
        var isExcluded = page.Status == Status.Excluded;
        var actions = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; align-items:center; gap:8px; width:100%;" };
        void AddAction(string label, Action click, UiButtonVariant variant = UiButtonVariant.Secondary) =>
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(label), variant, click, compact: true));
        if (AttachmentTitle is null && source.SourceKind != LearnFastDomainConstants.SourceKinds.TopicSeed)
        {
            AddAction(source.IsExamPaper ? "ingest.unset_paper" : "ingest.set_paper", () =>
            {
                ReviewState.ToggleExamPaper(srcId);
                OnStateChanged?.Invoke();
            }, source.IsExamPaper ? UiButtonVariant.TintSuccess : UiButtonVariant.Secondary);
            if (source.IsExamPaper)
                card.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("ingest.paper_hint"), UiTone.Info));
        }
        void Move(int delta)
        {
            ReviewState.MovePageOrder(srcId, pageNo, delta);
            OnStateChanged?.Invoke();
        }
        if (source.Pages[0].PageNumber != pageNo) AddAction("ingest.move_up", () => Move(-1));
        if (source.Pages[^1].PageNumber != pageNo) AddAction("ingest.move_down", () => Move(1));
        if (ReviewState.Recognizing)
            AddAction("ingest.cancel_recognition", () => { ReviewState.DiscardRecognition(); OnStateChanged?.Invoke(); });
        if (ReviewState.CanEdit && !ReviewState.Recognizing && ReviewState.Candidate is null && !string.IsNullOrEmpty(page.ImagePath))
        {
            if (OnProofreadPage is not null && page.Lines.Any(l => !l.EditedByUser && !l.IsTable))
                AddAction("ingest.proofread", () => OnProofreadPage(srcId, pageNo, null));
            if (OnVisionPage is not null)
                AddAction("ingest.send_page", () => OnVisionPage(srcId, pageNo, null));
            if (OnReOcrPage is not null)
                AddAction("ingest.reocr", () => OnReOcrPage(srcId, pageNo));
        }
        AddAction(isExcluded ? "ingest.restore" : "ingest.exclude", () =>
        {
            ReviewState.ToggleExcludePage(srcId, pageNo);
            OnStateChanged?.Invoke();
        }, isExcluded ? UiButtonVariant.Secondary : UiButtonVariant.TintDanger);
        if (source.OriginalUnavailable)
        {
            card.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("source.original_changed"), UiTone.Warning));
            AddAction("source.detach", () =>
            {
                ReviewState.DetachUnavailableOriginal(srcId);
                OnStateChanged?.Invoke();
            });
        }
        if (!source.OriginalUnavailable && SourceEvidence.CanConfirm(page))
            AddAction("ingest.confirm_page", () =>
            {
                ReviewState.ConfirmPage(srcId, pageNo);
                OnStateChanged?.Invoke();
            }, UiButtonVariant.Success);
        card.Children.Add(actions);
        if (!isExcluded && CourseId is { } course && SourceReader is ISourceAudioReader { SupportsAudioClips: true } audio &&
            SourceAudioClip.FromPage(course, source, page) is { } clip)
            card.Children.Add(new SourceAudioPlayer { Key = clip, Reader = audio, Clip = clip, Palette = p, Layout = layout });
        if (!isExcluded && !source.OriginalUnavailable && source.CompanionSubtitle is not null)
            card.Children.Add(UiPrimitives.Badge(p, AppStrings.Get("source.companion"), UiTone.Info));

        if (page.Status == Status.Failed)
            card.Children.Add(UiPrimitives.AlertBanner(p, page.Text, UiTone.Danger));
        else if (!isExcluded)
        {
            if (page.Recognition is { } recognition) ShowRecognition(card, p, recognition);
            if (ReviewState.Recognizing)
                card.Children.Add(UiPrimitives.Badge(p, AppStrings.Get("ingest.reading"), UiTone.Info));
            if (ReviewState.Candidate is { Request.Annotation: null } candidate) card.Children.Add(BuildCandidate(candidate, p, layout));
            if (!SourceEvidence.HasContent(page))
                card.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get(
                    source.SourceKind == LearnFastDomainConstants.SourceKinds.Audio ? "ingest.no_speech" : "ingest.no_content"), UiTone.Warning));

            card.Children.Add(new PageCorrectionEditor
            {
                Key = (srcId, pageNo), Review = ReviewState, Page = page, SourceId = srcId, CourseId = CourseId,
                Reader = SourceReader, Layout = layout, Palette = p, OnChanged = OnStateChanged
            });
            if (ReviewState.Candidate is { Request.Annotation: not null } proposal)
                card.Children.Add(BuildCandidate(proposal, p, layout));
            else if (ReviewState.CanEdit && !ReviewState.Recognizing && ReviewState.Candidate is null &&
                     SourceAnnotation.Resolve(page, ReviewState.SelectedRegion) is { } annotation)
            {
                var tools = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px; width:100%;" };
                if (annotation.HasContext && OnProofreadPage is { } suggest)
                    tools.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(annotation.Key.Kind == ReviewRegionKind.Formula
                        ? "ingest.suggest_formula" : "ingest.suggest_caption"), UiButtonVariant.Secondary,
                        () => suggest(srcId, pageNo, annotation.Key), compact: true));
                if (annotation.HasImage && OnVisionPage is { } vision)
                    tools.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(annotation.Key.Kind == ReviewRegionKind.Formula
                        ? "ingest.read_formula" : "ingest.read_caption"), UiButtonVariant.Secondary,
                        () => vision(srcId, pageNo, annotation.Key), compact: true));
                if (tools.Children.Count > 0) card.Children.Add(tools);
            }
        }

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
        if (ReviewState.HasEligiblePages)
            right.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("ingest.confirm_all"), UiButtonVariant.Secondary, () => { ReviewState.ConfirmAllEligiblePages(); OnStateChanged?.Invoke(); }));
        var next = AttachmentTitle is not null ? AppStrings.Format("ingest.attach", AttachmentTitle)
            : HasOutline ? AppStrings.Get(NeedsReplanning ? "outline.replan" : "ingest.return_outline")
            : AppStrings.Get("ingest.to_outline") + " →";
        right.Children.Add(UiPrimitives.Button(p, layout, next, UiButtonVariant.Success, () => OnProceedToOutline?.Invoke(), enabled: canProceed));
        bar.Children.Add(right);
        return bar;
    }
}
