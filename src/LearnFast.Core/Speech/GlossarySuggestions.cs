using System.Text;
using LearnFast.Contracts.Course;

namespace LearnFast.Core.Speech;

/// <summary>文本模型只选择术语编号，不提供可直接写入草稿的新文本。编号只在本次请求的清单中有效。</summary>
public sealed record GlossarySuggestion(string Before, int Term);

/// <summary>限定可发送的资料及允许修改的片段，避免把模型改写的句子、数字或其他课程的术语写入口述。</summary>
public static partial class GlossaryHotwordCorrector
{
    public const int MaxSuggestions = 12;

    /// <summary>不发送定义、别名、文档、用户历史或其他输入框的内容。</summary>
    public static string[] SelectCorrectionTerms(IReadOnlyList<GlossaryEntryPayload> glossary) =>
        glossary.Select(entry => entry.Term?.Trim()).OfType<string>().Where(IsTerm)
            .Distinct(StringComparer.Ordinal).Take(128).ToArray();

    /// <summary>原词须唯一、完整、互不相交且保留数字。全批通过后才从右向左改动一次。</summary>
    public static HotwordCorrectionResult ApplySuggestions(string text, IReadOnlyList<string> terms,
        IReadOnlyList<GlossarySuggestion> suggestions)
    {
        if (suggestions.Count > MaxSuggestions) throw new InvalidDataException();
        var edits = new List<(int Offset, string From, string To)>();
        foreach (var (before, index) in suggestions)
        {
            if (index < 0 || index >= terms.Count || !IsTerm(before) || !IsTerm(terms[index])) throw new InvalidDataException();
            var after = terms[index];
            var offset = text.IndexOf(before, StringComparison.Ordinal);
            if (offset < 0 || offset != text.LastIndexOf(before, StringComparison.Ordinal)
                || IsPureAsciiWord(before) && !HasAsciiWordBoundaries(text, offset, before.Length)
                || !before.Where(char.IsDigit).SequenceEqual(after.Where(char.IsDigit))
                || before.Length > after.Length * 2 || after.Length > before.Length * 2) throw new InvalidDataException();
            if (before == after) continue;
            // 不允许模型将已正确的术语（或其中一个字）变成另一术语。
            foreach (var term in terms)
            {
                var at = text.IndexOf(term, Math.Max(0, offset - term.Length + 1), StringComparison.Ordinal);
                if (at >= 0 && at < offset + before.Length) throw new InvalidDataException();
            }
            edits.Add((offset, before, after));
        }

        var end = text.Length;
        var result = new StringBuilder(text);
        var applied = new List<(string From, string To)>();
        foreach (var (offset, from, to) in edits.OrderByDescending(e => e.Offset))
        {
            if (offset + from.Length > end) throw new InvalidDataException();
            result.Remove(offset, from.Length).Insert(offset, to);
            end = offset;
            applied.Add((from, to));
        }
        applied.Reverse();
        return new(text, result.ToString(), applied);
    }

    private static bool IsTerm(string? word) => word is { Length: >= 2 and <= 32 } && word == word.Trim()
        && word.Any(char.IsLetter) && word.All(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_');
}
