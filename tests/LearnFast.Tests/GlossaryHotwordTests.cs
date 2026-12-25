using LearnFast.Contracts.Course;
using LearnFast.Core.Speech;
using Xunit;

namespace LearnFast.Tests;

public sealed class GlossaryHotwordTests
{
    [Fact]
    public void HotwordCorrectorBuildsDeduplicatedListAndAppliesUndoableReplacements()
    {
        GlossaryEntryPayload[] glossary =
        [
            new("参考角", "终边与 x 轴夹角", ["参看角", "参考脚"]),
            new("单位圆", "半径为 1 的圆", ["单味圆"])
        ];

        var hotwords = GlossaryHotwordCorrector.BuildHotwordList(glossary);
        Assert.Contains("参考角", hotwords);
        Assert.Contains("参考脚", hotwords);
        Assert.Contains("单位圆", hotwords);

        var res = GlossaryHotwordCorrector.ApplyGlossaryAliases("请计算 150 度的参考脚和单味圆坐标", glossary);
        Assert.True(res.WasModified);
        Assert.Equal("请计算 150 度的参考角和单位圆坐标", res.CorrectedText);
        Assert.Equal("请计算 150 度的参考脚和单味圆坐标", res.OriginalText);
        Assert.Equal(2, res.AppliedReplacements.Count);

        var unchanged = GlossaryHotwordCorrector.ApplyGlossaryAliases("参考角已是标准术语", glossary);
        Assert.False(unchanged.WasModified);
    }
}
