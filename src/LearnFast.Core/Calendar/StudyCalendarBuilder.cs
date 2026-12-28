using System.Globalization;
using System.Text;
using LearnFast.Contracts.Phase3;
using LearnFast.Core.Abstractions;

namespace LearnFast.Core.Calendar;

/// <summary>
/// 三期 M3.1 跨课程学习日历构建与 RFC 5545 <c>.ics</c> 导出器（纯 Core 逻辑）。
/// </summary>
public static class StudyCalendarBuilder
{
    public static IReadOnlyList<CalendarEventPayload> BuildEvents(
        IReadOnlyList<CoursePlanInput> courses,
        DateTimeOffset utcNow,
        string todayLocalDate,
        TimeZoneInfo? timeZone = null)
    {
        ArgumentNullException.ThrowIfNull(courses);
        var events = new List<CalendarEventPayload>();

        var todayDate = StudyDate.Parse(todayLocalDate);

        string ToEffectiveLocalDate(DateTimeOffset dueUtc)
        {
            // 当前日期与 UTC 相差几天并不足以推断时区，尤其是跨午夜及夏令时变化的到期卡。
            var local = timeZone is null ? dueUtc.ToOffset(utcNow.Offset) : TimeZoneInfo.ConvertTime(dueUtc, timeZone);
            var d = DateOnly.FromDateTime(local.DateTime);
            if (d < todayDate)
            {
                // 逾期未完成项统一归并到当日待办，避免静默沉入过去日期被用户遗漏。
                return todayLocalDate;
            }

            return StudyDate.Write(d);
        }

        foreach (var c in courses)
        {
            if (c.Manifest.ExamDate is { } date && StudyDate.Parse(date) is not null)
            {
                events.Add(new CalendarEventPayload(
                    $"exam-{c.Manifest.Id}",
                    c.Manifest.Id,
                    "exam",
                    date,
                    c.Manifest.Title,
                    1));
            }

            var dueCardsByDate = c.Reviews.Cards.Values
                .Where(card => card.State != "new")
                .GroupBy(card => ToEffectiveLocalDate(card.DueUtc), StringComparer.Ordinal);
            foreach (var g in dueCardsByDate.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                events.Add(new CalendarEventPayload(
                    $"rev-{c.Manifest.Id}-{g.Key}",
                    c.Manifest.Id,
                    "due_reviews",
                    g.Key,
                    c.Manifest.Title,
                    g.Count()));
            }

            var dueMistakesByDate = c.Progress.MistakeBook.Values
                .GroupBy(m => ToEffectiveLocalDate(m.NextDueUtc), StringComparer.Ordinal);
            foreach (var g in dueMistakesByDate.OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                events.Add(new CalendarEventPayload(
                    $"mis-{c.Manifest.Id}-{g.Key}",
                    c.Manifest.Id,
                    "due_mistakes",
                    g.Key,
                    c.Manifest.Title,
                    g.Count()));
            }
        }

        return events
            .OrderBy(e => e.LocalDate, StringComparer.Ordinal)
            .ThenBy(e => e.Kind, StringComparer.Ordinal)
            .ThenBy(e => e.CourseId, StringComparer.Ordinal)
            .ToList();
    }

    public static string ExportIcs(IReadOnlyList<CalendarEventPayload> events, DateTimeOffset utcNow)
    {
        ArgumentNullException.ThrowIfNull(events);
        var sb = new StringBuilder();
        sb.Append("BEGIN:VCALENDAR\r\n");
        sb.Append("VERSION:2.0\r\n");
        sb.Append("PRODID:-//LearnFast//StudyCalendar//EN\r\n");
        sb.Append("CALSCALE:GREGORIAN\r\n");

        var dtStamp = utcNow.ToUniversalTime().ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        foreach (var ev in events)
        {
            if (StudyDate.Parse(ev.LocalDate) is not { } parsedDate)
            {
                // 拒绝非法或含换行的日期字段进入 ICS 防止属性注入。
                continue;
            }

            var compactDate = parsedDate.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
            var summary = EscapeIcs($"{ev.Title} ({ev.Kind}:{ev.Count})");
            sb.Append("BEGIN:VEVENT\r\n");
            sb.Append($"UID:{EscapeIcs(ev.Id)}@learnfast.local\r\n");
            sb.Append($"DTSTAMP:{dtStamp}\r\n");
            sb.Append($"DTSTART;VALUE=DATE:{compactDate}\r\n");
            sb.Append($"SUMMARY:{summary}\r\n");
            sb.Append("END:VEVENT\r\n");
        }

        sb.Append("END:VCALENDAR\r\n");
        return sb.ToString();
    }

    private static string EscapeIcs(string value) =>
        (value ?? string.Empty)
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace(";", "\\;", StringComparison.Ordinal)
            .Replace(",", "\\,", StringComparison.Ordinal)
            .Replace("\r", "", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
}
