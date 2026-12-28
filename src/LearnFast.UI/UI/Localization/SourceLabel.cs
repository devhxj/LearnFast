using System.Globalization;
using LearnFast.Contracts.Course;

namespace LearnFast.App.UI.Localization;

/// <summary>读取、学习、检索和导师卡片共享的资料定位显示。定位缺失时不得臆造页号。</summary>
public static class SourceLabel
{
    public static string Format(string title, SourceLocatorPayload locator) =>
        AppStrings.Format("study.source_label", title, Location(locator));

    public static string Location(SourceLocatorPayload locator) => locator.Kind switch
    {
        "slide" when locator.Slide is > 0 => AppStrings.Format("source.slide", locator.Slide),
        "page" when locator.Page is > 0 => AppStrings.Format("ingest.page_item", locator.Page),
        "time" when Stamp(locator.Start) is { } start =>
            Stamp(locator.End) is { } end && locator.End >= locator.Start ? $"{start}–{end}" : start,
        "time" when locator.Segment is > 0 => AppStrings.Format("source.segment", locator.Segment),
        "url" when locator.Segment is > 0 => AppStrings.Format("source.paragraph", locator.Segment),
        "url" => locator.Anchor ?? locator.Url ?? AppStrings.Get("common.unknown"),
        _ => AppStrings.Get("common.unknown")
    };

    private static string? Stamp(double? value)
    {
        if (value is not { } seconds || !double.IsFinite(seconds) || seconds < 0 ||
            seconds >= TimeSpan.MaxValue.TotalSeconds) return null;
        var time = TimeSpan.FromMilliseconds(Math.Round(seconds * 1000));
        var hours = time.TotalHours < 1 ? "" : ((long)time.TotalHours).ToString("D2", CultureInfo.InvariantCulture) + ":";
        return hours + time.ToString(@"mm\:ss\.fff", CultureInfo.InvariantCulture).TrimEnd('0').TrimEnd('.');
    }
}
