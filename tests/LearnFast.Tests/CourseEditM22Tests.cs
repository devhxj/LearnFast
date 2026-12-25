using LearnFast.Core.Editing;
using Xunit;

namespace LearnFast.Tests;

public sealed class CourseEditM22Tests
{
    [Fact]
    public void ThreeWayMergeUndo_RevertsCleanlyWhenDiskUnchanged()
    {
        var before = "line1\nline2\nline3";
        var after = "line1\nline2_edited\nline3\nadded_by_ai";

        var merged = ThreeWayMergeEngine.MergeUndo("topics/t01.json", before, after, currentDiskText: after);
        Assert.False(merged.HadConflicts);
        Assert.Empty(merged.Conflicts);
        Assert.Equal(before, merged.MergedText);
    }

    [Fact]
    public void ThreeWayMergeUndo_PreservesNonConflictingUserEdit()
    {
        var before = "a\nb\nc\nd\ne";
        var after = "a\nb\nc\nd\ne\nai_added";
        var userEdited = "a_user_fix\nb\nc\nd\ne\nai_added";

        var merged = ThreeWayMergeEngine.MergeUndo("topics/t01.json", before, after, userEdited);
        Assert.False(merged.HadConflicts);
        Assert.Equal("a_user_fix\nb\nc\nd\ne", merged.MergedText);
    }

    [Fact]
    public void ThreeWayMergeUndo_OnConflictKeepsUserEditAndReportsConflict()
    {
        var before = "title: old\nbody: same";
        var after = "title: ai_new\nbody: same";
        var userEdited = "title: user_final\nbody: same";

        var merged = ThreeWayMergeEngine.MergeUndo("topics/t01.json", before, after, userEdited);
        Assert.True(merged.HadConflicts);
        Assert.Single(merged.Conflicts);
        Assert.Equal("title: user_final\nbody: same", merged.MergedText);
        Assert.Equal(1, merged.Conflicts[0].StartLine);
    }

    [Fact]
    public void BuildLineDiff_EmitsDeterministicMinusAndPlusLines()
    {
        var diff = ThreeWayMergeEngine.BuildLineDiff("alpha\nbeta", "alpha\ngamma\ndelta");
        Assert.Equal(["- beta", "+ gamma", "+ delta"], diff);
    }
}
