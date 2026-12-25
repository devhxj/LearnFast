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
        string todayLocalDate)
    {
        ArgumentNullException.ThrowIfNull(courses);
        var events = new List<CalendarEventPayload>();

        foreach (var c in courses)
        {
            if (!string.IsNullOrWhiteSpace(c.Manifest.ExamDate)
                && DateOnly.TryParseExact(c.Manifest.ExamDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                events.Add(new CalendarEventPayload(
                    $"exam-{c.Manifest.Id}",
                    c.Manifest.Id,
                    "exam",
                    c.Manifest.ExamDate,
                    c.Manifest.Title,
                    1));
            }

            var dueCardsByDate = c.Reviews.Cards.Values
                .Where(card => card.State != "new")
                .GroupBy(card => card.DueUtc.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparer.Ordinal);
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
                .GroupBy(m => m.NextDueUtc.ToUniversalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparer.Ordinal);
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
            var compactDate = ev.LocalDate.Replace("-", "", StringComparison.Ordinal);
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
