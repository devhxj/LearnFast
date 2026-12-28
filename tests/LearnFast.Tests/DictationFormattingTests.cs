using LearnFast.Core.Speech;
using Xunit;

namespace LearnFast.Tests;

public sealed class DictationFormattingTests
{
    [Theory]
    [InlineData("上午九点十分上课，十一点半休息", "上午9:10上课，11:30休息。")]
    [InlineData("请解释百分之二十五点五", "请解释25.5%。")]
    [InlineData("长度是九点一米，重两千克", "长度是9.1米，重2千克。")]
    [InlineData("一千二百米和三千米", "1200米和3千米。")]
    [InlineData("二零二六年十二月二十八日", "2026年12月28日。")]
    [InlineData("还有一百零三页和一百二十三题", "还有103页和123题。")]
    [InlineData("九点一和一百二米", "九点一和一百二米。")]
    [InlineData("一千二米，二十五点七十分", "一千二米，二十五点七十分。")]
    [InlineData("please explain twenty-five percent of fifty kilograms", "please explain 25% of 50 kilograms.")]
    [InlineData("five minutes at two pm", "5 minutes at 2 pm.")]
    [InlineData("The total is 72%.", "The total is 72%.")]
    [InlineData("这句话是什么意思？", "这句话是什么意思？")]
    [InlineData("一二三", "一二三。")]
    public void ProseIsIdempotentAndVerbatimTargetsPreserveEveryCharacter(string input, string output)
    {
        Assert.Equal(output, DictationFormatter.Format(input, DictationPurpose.Prose));
        Assert.Equal(output, DictationFormatter.Format(output, DictationPurpose.CourseMessage));
        Assert.Equal(input, DictationFormatter.Format(input, DictationPurpose.Verbatim));
    }

    [Theory]
    [InlineData("甲词和甲词", "甲词", 0)]
    [InlineData("这是参考角", "考角", 1)]
    [InlineData("abc", "ab", 1)]
    [InlineData("变量ab2", "ab2", 1)]
    [InlineData("参考脚", "参考脚", -1)]
    [InlineData("参考脚", "参考脚", 2)]
    [InlineData("三角形", "不匹配", 1)]
    public void RejectsAmbiguousTermsPartialWordsAndDigitChanges(string text, string from, int index) =>
        Assert.Throws<InvalidDataException>(() =>
            GlossaryHotwordCorrector.ApplySuggestions(text, ["参考角", "单位圆"], [new(from, index)]));

    [Fact]
    public void RejectsOverlapsAndKeepsOriginalOffsetsForLengthChanges()
    {
        string[] terms = ["等边三角形", "半径"];
        Assert.Throws<InvalidDataException>(() =>
            GlossaryHotwordCorrector.ApplySuggestions("三角行", terms, [new("三角行", 0), new("角行", 1)]));
        var result = GlossaryHotwordCorrector.ApplySuggestions("三角行和半经", terms,
            [new("半经", 1), new("三角行", 0)]);
        Assert.Equal("等边三角形和半径", result.CorrectedText);
        Assert.Equal(["三角行", "半经"], result.AppliedReplacements.Select(p => p.From));
    }
}
