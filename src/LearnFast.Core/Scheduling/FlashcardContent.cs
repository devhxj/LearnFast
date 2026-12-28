using System.Text;
using LearnFast.Contracts.Course;

namespace LearnFast.Core.Scheduling;

/// <summary>复习、检索与纯文本交换共用的闪卡内容。隐藏片段只显示顺序编号，不泄露长度或原文。</summary>
public static class FlashcardContent
{
    public static int BlankCount(CardPayload card) => card.Cloze?.Count(part => part.Hidden) ?? 0;

    public static string Sentence(CardPayload card, int revealed)
    {
        if (card.Cloze is not { Count: > 0 } parts) return string.Empty;
        var result = new StringBuilder();
        var blank = 0;
        foreach (var part in parts)
        {
            if (part.Hidden && ++blank > revealed) result.Append('〔').Append(blank).Append('〕');
            else result.Append(part.Text);
        }
        return result.ToString();
    }

    /// <summary>外部纯文本格式没有分步揭示或图片包。保留正面空位、背面完整句子和两面公式。</summary>
    public static string Text(CardPayload card, bool back)
    {
        var sentence = Sentence(card, back ? int.MaxValue : 0);
        var latex = (back ? card.BackMedia : card.FrontMedia)?.Latex;
        return string.Join("\n", new[] { back ? card.Back : card.Front, sentence, latex }.Where(s => !string.IsNullOrWhiteSpace(s)));
    }
}
