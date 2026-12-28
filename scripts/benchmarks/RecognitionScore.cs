using System.Text;

/// <summary>OCR 和语音基准共用的字符或单词错误率。按语料累计编辑距离，空结果按全部漏字计入。</summary>
internal sealed class RecognitionScore(bool characters)
{
    private long _edits;
    private long _reference;
    private int _empty;
    private long _elapsed;

    public void Add(string reference, string hypothesis, long elapsed)
    {
        var expected = Tokens(reference);
        var actual = Tokens(hypothesis);
        if (expected.Length == 0) throw new InvalidDataException("Empty reference.");
        var row = Enumerable.Range(0, actual.Length + 1).ToArray();
        for (var i = 0; i < expected.Length; i++)
        {
            var diagonal = row[0]++;
            for (var j = 0; j < actual.Length; j++)
            {
                var previous = row[j + 1];
                var replace = diagonal + (expected[i] == actual[j] ? 0 : 1);
                row[j + 1] = Math.Min(replace, Math.Min(previous, row[j]) + 1);
                diagonal = previous;
            }
        }
        _edits += row[^1];
        _reference += expected.Length;
        _elapsed += elapsed;
        if (actual.Length == 0) _empty++;
    }

    private string[] Tokens(string text)
    {
        var normalized = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        if (characters)
            return normalized.EnumerateRunes().Where(Rune.IsLetterOrDigit).Select(c => c.ToString()).ToArray();
        var words = new StringBuilder();
        foreach (var token in normalized.EnumerateRunes())
        {
            if (Rune.IsLetterOrDigit(token)) words.Append(token.ToString());
            else if (token.Value is not ('\'' or '’')) words.Append(' ');
        }
        return words.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }

    public override string ToString() => FormattableString.Invariant(
        $"{(characters ? "CER" : "WER")}={_edits}/{_reference} ({_edits * 100d / _reference:F2}%) empty={_empty} total={_elapsed}ms");
}
