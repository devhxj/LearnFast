using Xunit;

namespace LearnFast.Tests;

/// <summary>V6/V15 的成绩按参考语料总长度加权。测试直接编译基准程序使用的同一份评分实现。</summary>
public sealed class RecognitionScoreTests
{
    [Theory]
    [InlineData(true, "𠀀，ＡＢ１２", "𠀀ab12", "CER=0/5 (0.00%)")]
    [InlineData(true, "手写白板", "手抄白", "CER=2/4 (50.00%)")]
    [InlineData(true, "甲", "乙丙", "CER=2/1 (200.00%)")]
    [InlineData(false, "Don't re-read… 1", "DON’T re read １", "WER=0/4 (0.00%)")]
    [InlineData(false, "one two three", "one two two three", "WER=1/3 (33.33%)")]
    public void CountsEditsAfterNormalization(bool characters, string reference, string actual, string expected)
    {
        var score = new RecognitionScore(characters);
        score.Add(reference, actual, 32);
        Assert.Equal(expected + " empty=0 total=32ms", score.ToString());
    }

    [Fact]
    public void EmptyResultIsCountedAsOmissionsAndShortExamplesHaveLessWeight()
    {
        var score = new RecognitionScore(false);
        score.Add("one", "...", 3);
        score.Add("a longer reference", "a longer reference", 5);
        Assert.Equal("WER=1/4 (25.00%) empty=1 total=8ms", score.ToString());
    }

    [Fact]
    public void ReferenceMustContainAtLeastOneToken()
    {
        var score = new RecognitionScore(true);
        Assert.Throws<InvalidDataException>(() => score.Add("……", "字", 0));
    }
}
