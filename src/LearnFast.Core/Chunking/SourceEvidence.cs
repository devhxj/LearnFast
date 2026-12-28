using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Security;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;
using Statuses = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.Core.Chunking;

/// <summary>已确认资料中的一页、一张幻灯片或一个时间片。页号是原始身份，数组位置只表示阅读顺序。</summary>
/// <remarks>只有当前清单可授权证据。索引提供候选，引用的定位与正文必须能够在这份清单上复核。</remarks>
public sealed class SourceEvidence
{
    private SourceEvidence(SourceManifestPayload source, SourcePagePayload page)
    {
        Source = source;
        Page = page;
        Locator = Locate(source, page);
    }

    public SourceManifestPayload Source { get; }
    public SourcePagePayload Page { get; }
    public SourceLocatorPayload Locator { get; }
    public string Text => DocumentChunker.BuildConfirmedPageText(Page);

    // 旧包的引用 ID 使用 p 加原页号，时间片也沿用该规则。展示与匹配只读 Locator。
    public string CitationId => $"cit_{Source.SourceId}_p{Page.PageNumber}";
    public string PageOrSegment => Locator.Kind == "time" ? $"seg-{Page.PageNumber:D4}" : $"p{Page.PageNumber:D4}";
    public string HeadingPath => $"{Source.Title} / " + (Locator.Kind switch
    {
        "slide" => $"幻灯片 {Page.PageNumber}",
        "time" => $"片段 {Page.PageNumber}",
        "url" => $"段落 {Page.PageNumber}",
        _ => $"第 {Page.PageNumber} 页"
    });

    public CitationPayload Cite(string excerpt) => new()
    {
        SourceId = Source.SourceId,
        SourceKind = Source.SourceKind,
        Locator = Locator,
        Quote = excerpt.Length <= 100 ? excerpt : excerpt[..(char.IsHighSurrogate(excerpt[99]) ? 99 : 100)]
    };

    /// <summary>正文、公式或图注至少有一项非空。待识别页须先完成识别或由用户补录。</summary>
    public static bool HasContent(SourcePagePayload page) =>
        !page.Text.AsSpan().TrimStart('\uFEFF').IsWhiteSpace()
        || page.FormulaRegions.Any(f => !string.IsNullOrWhiteSpace(f.Latex))
        || page.FigureRegions.Any(f => !string.IsNullOrWhiteSpace(f.Caption));

    public static bool CanConfirm(SourcePagePayload page) =>
        page.PageNumber > 0 && page.Status == Statuses.PendingCheck && HasContent(page);

    public static bool IsConfirmed(SourcePagePayload page) =>
        page.PageNumber > 0 && page.Status == Statuses.Confirmed && HasContent(page);

    private static bool HashChanged(SourceManifestPayload source) =>
        source.OriginalUnavailable || source.ConfirmedRawSha256 is not null &&
        !string.Equals(source.RawSha256, source.ConfirmedRawSha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>在资料文件边界拒绝显式 null、重复页号及不唯一的区域身份。旧包缺省集合仍由契约填充。</summary>
    public static bool IsReadable(SourceManifestPayload? source)
    {
        if (source is null || string.IsNullOrWhiteSpace(source.SourceId) || source.Title is null ||
            string.IsNullOrWhiteSpace(source.RawSha256) || string.IsNullOrWhiteSpace(source.SourceKind) ||
            source.Pages is null) return false;
        if (source.SourceKind == Kinds.Web && (!Uri.TryCreate(source.SourceUrl, UriKind.Absolute, out var url) ||
            !PublicNetworkAddressPolicy.IsPublicPage(url))) return false;
        var numbers = new HashSet<int>();
        foreach (var page in source.Pages)
        {
            if (page is null || page.Text is null || page.Status is null || page.PageNumber <= 0 ||
                !numbers.Add(page.PageNumber) || page.Lines is null || page.FormulaRegions is null || page.FigureRegions is null ||
                !Time(page.StartSeconds) || !Time(page.EndSeconds) || page.EndSeconds < page.StartSeconds) return false;
            if (page.Recognition is { } report && (!double.IsFinite(report.OrientationConfidence) ||
                report.OrientationConfidence is < 0 or > 1 || report.LayoutRegions < 0 || report.Tables < 0)) return false;
            if (page.Lines.Any(l => l is null || l.Text is null || !Box(l.Box) ||
                !double.IsFinite(l.Confidence) || l.Confidence is < 0 or > 1)) return false;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            if (page.FormulaRegions.Any(r => r is null || string.IsNullOrWhiteSpace(r.RegionId) ||
                !ids.Add(r.RegionId) || !Box(r.Box))) return false;
            // 公式与图示的 ID 分属两个集合；定位键还包含区域类型。
            ids.Clear();
            if (page.FigureRegions.Any(r => r is null || string.IsNullOrWhiteSpace(r.RegionId) ||
                !ids.Add(r.RegionId) || !Box(r.Box))) return false;
        }
        return true;

        static bool Box(double[]? box) => box is { Length: 4 } && box.All(v => double.IsFinite(v) && v is >= 0 and <= 1);
        static bool Time(double? seconds) => seconds is null || (double.IsFinite(seconds.Value) && seconds >= 0);
    }

    /// <summary>旧包没有确认哈希时保留原确认。原件变化后所有确认同时作废，防止只重新确认一页就恢复其他页。</summary>
    public static SourceManifestPayload InvalidateChangedSource(SourceManifestPayload source)
    {
        if (!IsReadable(source)) throw new InvalidDataException("资料清单的页、行或标注结构无效。");
        return HashChanged(source) ? RequireReview(source) : source;
    }

    /// <summary>原件或确认记录无法复核时保留校对内容，已确认页必须重新检查。</summary>
    public static SourceManifestPayload RequireReview(SourceManifestPayload source) => source with
    {
        ConfirmedRawSha256 = null,
        Pages = source.Pages.Select(p => p.Status == Statuses.Confirmed
            ? p with { Status = Statuses.PendingCheck } : p).ToArray()
    };

    public static IEnumerable<SourceEvidence> ConfirmedPages(SourceManifestPayload source) =>
        ConfirmedPages(source, CancellationToken.None);

    public static IEnumerable<SourceEvidence> ConfirmedPages(SourceManifestPayload source, CancellationToken cancellationToken)
    {
        if (HashChanged(source)) yield break;
        foreach (var page in source.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsConfirmed(page)) yield return new(source, page);
        }
    }

    /// <summary>网页使用离线快照的稳定段号。人工调序不改变定位，也不需再次访问网页。</summary>
    public static SourceLocatorPayload Locate(SourceManifestPayload source, SourcePagePayload page) =>
        source.SourceKind == Kinds.Web
            ? new() { Kind = "url", Url = source.SourceUrl, Anchor = $"p{page.PageNumber}", Segment = page.PageNumber }
            : Locate(source.SourceKind, page);

    /// <summary>没有时间信息的手工补录仍保留段号。</summary>
    public static SourceLocatorPayload Locate(string sourceKind, SourcePagePayload page) => sourceKind switch
    {
        Kinds.Pptx => new() { Kind = "slide", Slide = page.PageNumber },
        Kinds.Subtitle or Kinds.Audio => new()
        {
            Kind = "time", Segment = page.PageNumber, Start = page.StartSeconds, End = page.EndSeconds
        },
        _ => new() { Kind = "page", Page = page.PageNumber }
    };

    /// <summary>定位同一资料单元。区域框只用于页内高亮，旧的时间引用必须同时匹配起点和终点。</summary>
    public static bool SameLocation(SourceLocatorPayload first, SourceLocatorPayload second) =>
        first.Kind == second.Kind && first.Kind switch
        {
            "page" => first.Page is > 0 && first.Page == second.Page,
            "slide" => first.Slide is > 0 && first.Slide == second.Slide,
            "time" => first.Start == second.Start && first.End == second.End &&
                (first.Segment.HasValue && second.Segment.HasValue
                    ? first.Segment == second.Segment
                    : first.Start.HasValue && first.End.HasValue),
            "url" => !string.IsNullOrWhiteSpace(first.Url) && first.Url == second.Url && first.Anchor == second.Anchor
                && (!first.Segment.HasValue || !second.Segment.HasValue || first.Segment == second.Segment),
            _ => false
        };

    /// <summary>从当前清单复核检索片段或引用；旧索引的段号可以消除同一时间区间的歧义。</summary>
    public static SourceEvidence? Resolve(SourceManifestPayload source, SourceLocatorPayload locator,
        string? pageOrSegment = null, string? excerpt = null, CancellationToken cancellationToken = default)
    {
        if (HashChanged(source)) return null;
        SourceEvidence? match = null;
        // 先按原始编号缩小范围，避免为千页讲义的每条候选重新分配每页的定位对象。
        var number = locator.Kind switch { "page" => locator.Page, "slide" => locator.Slide, "time" or "url" => locator.Segment, _ => null };
        foreach (var page in source.Pages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if ((number.HasValue && number != page.PageNumber) || !IsConfirmed(page)) continue;
            var item = new SourceEvidence(source, page);
            if (!SameLocation(item.Locator, locator) || (pageOrSegment is not null && item.PageOrSegment != pageOrSegment))
                continue;
            if (excerpt is not null && !ContainsExcerpt(item.Text, excerpt)) continue;
            // 缺少可区分的段号时宁可只显示原摘录，不随意打开第一个同时间段。
            if (match is not null) return null;
            match = item;
        }
        return match;
    }

    private static bool ContainsExcerpt(string text, string excerpt)
    {
        if (string.IsNullOrWhiteSpace(excerpt)) return false;
        if (text.Contains(excerpt, StringComparison.Ordinal)) return true;
        // 切片时段间空行被折叠、段首尾被修剪。只允许切片器本身所做的规范化。
        return DocumentChunker.NormalizeParagraphs(text).Contains(excerpt, StringComparison.Ordinal);
    }
}
