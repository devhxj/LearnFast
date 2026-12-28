using System.Text.Json;
using LearnFast.Contracts.Course;
using LearnFast.Core.Cook;
using LearnFast.Core.Grading;
using Xunit;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;
using Grade = LearnFast.Contracts.LearnFastDomainConstants.GradingOutcomes;

namespace LearnFast.Tests;

public sealed class AnswerCorrectionTests
{
    private static readonly GradingEngine Grading = new();

    private static ExercisePayload Original(string type, string key) => new()
    {
        Id = "q", TopicId = "t", Type = type, Prompt = "问题",
        Options = type is Types.SingleChoice or Types.MultiChoice or Types.Ordering ? ["甲", "乙", "丙"] : null,
        Answer = JsonElement.Parse(key), Diagnosis = new() { ["0"] = "旧诊断" }, Solution = "旧解析",
        Review = new() { Status = "disputed" }
    };

    [Theory]
    [InlineData(Types.SingleChoice, "1", "C", "2")]
    [InlineData(Types.MultiChoice, "[1]", "A,C", "0,2")]
    [InlineData(Types.TrueFalse, "true", "false", "false")]
    [InlineData(Types.ShortAnswer, "\"旧答案\"", "新答案", "新答案")]
    [InlineData(Types.Numeric, "4", "3/4", "0.75")]
    [InlineData(Types.Expression, "\"x+1\"", "x+2", "2+x")]
    [InlineData(Types.Ordering, "[0,1,2]", "C→B→A", "2,1,0")]
    [InlineData(Types.Matching, "{\"x\":\"a\",\"y\":\"b\"}", "x:b,y:a", "y:a,x:b")]
    [InlineData(Types.DiagramLabeling, "{\"A\":\"a\"}", "{\"A\":\"乙，丙\"}", "{\"A\":\"乙，丙\"}")]
    [InlineData(Types.CurvePrediction, "[1,2]", "0.25,-0.5", "0.25,-0.5")]
    public void AcceptsTheSameInputAsPracticeAndInvalidatesObsoleteFeedback(string type, string key, string response, string expected)
    {
        var original = Original(type, key);
        var parsed = GradingEngine.ParseAnswerKey(original, response);
        Assert.NotNull(parsed);
        var changed = ExerciseReview.Correct(original, parsed.Value, "新解析", Grading);
        Assert.NotNull(changed);
        Assert.Equal("corrected", changed.Review.Status);
        Assert.True(ExerciseReview.IsCurrent(changed));
        Assert.Null(changed.Diagnosis);
        Assert.Equal("新解析", changed.Solution);
        Assert.Equal("旧解析", original.Solution);
        Assert.Equal(Grade.Correct, Grading.Grade(changed, expected).Outcome);
    }

    [Theory]
    [InlineData(Types.SingleChoice, "1", "3")]
    [InlineData(Types.MultiChoice, "[1]", "A,A")]
    [InlineData(Types.TrueFalse, "true", "n/a")]
    [InlineData(Types.ShortAnswer, "\"字\"", "  ")]
    [InlineData(Types.Numeric, "1", "1/0")]
    [InlineData(Types.Numeric, "1", "2kg")]
    [InlineData(Types.Expression, "\"x\"", "x)")]
    [InlineData(Types.Ordering, "[0,1,2]", "0,1")]
    [InlineData(Types.Ordering, "[0,1,2]", "0,1,1")]
    [InlineData(Types.Matching, "{\"x\":\"a\"}", "y:a")]
    [InlineData(Types.Matching, "{\"x\":\"a\"}", "x:a,X:b")]
    [InlineData(Types.DiagramLabeling, "{\"a\":\"old\"}", "{\"a\":\"\"}")]
    [InlineData(Types.CurvePrediction, "[1,2]", "0.25")]
    [InlineData(Types.CurvePrediction, "[1,2]", "1,NaN")]
    [InlineData(Types.OpenEnded, "null", "参考答案")]
    public void CannotRedefineTheQuestionByChangingItsAnswerKey(string type, string key, string response)
    {
        var original = Original(type, key);
        if (GradingEngine.ParseAnswerKey(original, response) is { } parsed)
            Assert.Null(ExerciseReview.Correct(original, parsed, null, Grading));
    }

    [Fact]
    public void ReplacesAllOldShortAnswersAndConvertsNumericUnits()
    {
        var question = Original(Types.ShortAnswer, "\"旧答案\"") with { AcceptedAnswers = ["旧别名"] };
        var changed = ExerciseReview.Correct(question, JsonElement.Parse("\"新答案\""), null, Grading)!;
        Assert.Null(changed.AcceptedAnswers);
        Assert.Empty(changed.Solution);
        Assert.NotEqual(Grade.Correct, Grading.Grade(changed, "旧别名").Outcome);
        Assert.NotEqual(Grade.Correct, Grading.Grade(changed, "旧答案").Outcome);
        Assert.Equal(Grade.Correct, Grading.Grade(changed, "新答案").Outcome);
        Assert.Null(ExerciseReview.Correct(question, JsonElement.Parse("13"), null, Grading));
        var numeric = Original(Types.Numeric, "10") with { Unit = "m", UnitTable = new() { ["m"] = 1, ["cm"] = 0.01 } };
        Assert.Equal(0.5, GradingEngine.ParseAnswerKey(numeric, "50cm")!.Value.GetDouble());
        Assert.Null(GradingEngine.ParseAnswerKey(numeric, "2kg"));
    }
}
