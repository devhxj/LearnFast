using LearnFast.Contracts.Tutor;

namespace LearnFast.Core.Tutor;

/// <summary>外部文献是只读的补充线索。普通主对话每轮最多携带一条，不能作为课程证据、旁问材料或自动出题依据。</summary>
public static class TutorWebSources
{
    public const int MaxQueryLength = 200;
    public const int MaxResults = 5;

    public static bool CanAttach(bool side, bool requestExercise, string? exercisePrompt) =>
        !side && !requestExercise && string.IsNullOrWhiteSpace(exercisePrompt);

    public static bool IsValid(TutorWebSourcePayload? source)
    {
        if (source is not { Title.Length: > 0 and <= 300, Publisher.Length: <= 160, Doi.Length: > 0 and <= 256 } ||
            string.IsNullOrWhiteSpace(source.Title) || source.Title.Any(char.IsControl) || source.Publisher.Any(char.IsControl))
            return false;
        // 只显示可核对的 DOI 标识。忽略响应中的 URL、重定向地址和 HTML。
        var id = source.Doi;
        var slash = id.IndexOf('/');
        return id.StartsWith("10.", StringComparison.Ordinal) && slash is >= 7 and <= 12 && slash + 1 < id.Length &&
            id.AsSpan(3, slash - 3).IndexOfAnyExceptInRange('0', '9') < 0 &&
            !id.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or '"' or '\\');
    }
}
