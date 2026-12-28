using LearnFast.Contracts;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.State;

/// <summary>一次朗读固定到点击时可见的内容。动画每幕一段，普通文本按语句分段，未揭示的后文和答题键不会进入语音请求。</summary>
public sealed record StudyNarration(string Text, FilmPlayback? Film = null, int Scene = 0)
{
    public static IReadOnlyList<StudyNarration> Plan(StudyPageState study)
    {
        var result = new List<StudyNarration>();
        var blocks = study.Mode == StudyWalkMode.Reading ? study.Lesson.Steps.SelectMany(s => s) : study.VisibleBlocks;
        foreach (var block in blocks)
        {
            if (block.Type == LearnFastDomainConstants.BlockTypes.Film && block.Scenes is { } scenes)
            {
                var player = study.Playback(block);
                for (var i = 0; i < scenes.Count; ++i)
                    if (!string.IsNullOrWhiteSpace(scenes[i].Caption)) result.Add(new(scenes[i].Caption, player, i));
            }
            else if (block.Type is LearnFastDomainConstants.BlockTypes.Heading or LearnFastDomainConstants.BlockTypes.Text
                or LearnFastDomainConstants.BlockTypes.Callout or LearnFastDomainConstants.BlockTypes.Formula
                && TtsService.BuildSpeakableTextForBlock(block) is { } text)
                result.AddRange(TtsService.SplitSentences(text).Select(sentence => new StudyNarration(sentence)));
        }
        return result;
    }
}
