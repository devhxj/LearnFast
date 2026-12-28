using System.Globalization;

namespace LearnFast.Core.Calendar;

/// <summary>课程考试日期和每日计划都以当地自然日计，不做 UTC 午夜换算。未填或已过期的考试不参与倒计时。</summary>
public static class StudyDate
{
    public const string Format = "yyyy-MM-dd";

    public static DateOnly? Parse(string? value) =>
        DateOnly.TryParseExact(value, Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    public static string Write(DateOnly date) => date.ToString(Format, CultureInfo.InvariantCulture);

    public static int? DaysUntilExam(string? examDate, DateOnly? today) =>
        Parse(examDate) is { } exam && today is { } current && exam >= current
            ? exam.DayNumber - current.DayNumber : null;
}
