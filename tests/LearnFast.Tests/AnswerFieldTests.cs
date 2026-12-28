using System.Text.Json;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Cook;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using Xunit;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Tests;

/// <summary>公开题面只定义可填写的字段。标准答案不能改变表单大小，更正后也不能借旧提示泄露新答案。</summary>
public sealed class AnswerFieldTests
{
    private static readonly GradingEngine Grading = new();
    private static ExercisePayload Question(string type, string answer) => new()
    {
        Id = "q", TopicId = "t", Prompt = "问", Type = type, Answer = JsonElement.Parse(answer)
    };
    private static ExercisePayload Diagram => Question(Types.DiagramLabeling, """{"red":"红","blue":"蓝"}""") with
    {
        Primitives = [new("circle", [0, 0, 5], "red", "红"), new("line", [1, 2, 3, 4], "blue", "蓝"),
            new("rect", [4, 3, 10, 8], "decoration", "辅助文字")],
        LabelTargets = [new("blue", "蓝"), new("red", "红")]
    };

    [Fact]
    public void PublicGeometryAndReviewerResponsesUseNeutralMarkers()
    {
        var ex = Diagram;
        Assert.Equal("correct", Grading.SelfCheckAnswerKey(ex).Outcome);
        var diagram = ExerciseDiagram.Create(ex)!;
        Assert.Equal(["P2", "P1", null], diagram.PublicParts.Select(p => p.PartId));
        Assert.All(diagram.PublicParts, p => Assert.Null(p.Label));
        Assert.Equal("correct", Grading.Grade(ex, diagram.RestoreResponse("P1:蓝,P2:红")).Outcome);
        Assert.Equal("incorrect", Grading.Grade(ex, diagram.RestoreResponse("P1:红,P2:蓝")).Outcome);
        Assert.Empty(diagram.RestoreResponse("red:红,blue:蓝"));
        Assert.Empty(diagram.RestoreResponse("P2:红,p2:蓝"));
        var json = JsonSerializer.Serialize(ex, ContractsJsonContext.Default.ExercisePayload);
        Assert.Contains("\"label_targets\"", json);
        Assert.Contains("\"primitives\"", json);
        Assert.Equal(ExerciseReview.Fingerprint(ex), ExerciseReview.Fingerprint(JsonSerializer.Deserialize(json, ContractsJsonContext.Default.ExercisePayload)!));
    }

    [Fact]
    public void CannotStoreMissingOrAmbiguousAnswerFields()
    {
        var ex = Diagram;
        var ordering = Question(Types.Ordering, "[0,1,2]");
        ExercisePayload[] invalid =
        [
            ex with { Primitives = [] },
            ex with { Primitives = [new("axis", [], "red"), new("circle", [0, 0, 2], "blue")] },
            ex with { Primitives = [new("circle", [0, 0, 500], "red"), new("circle", [0, 0, 2], "blue")] },
            ex with { Primitives = [.. ex.Primitives!, ex.Primitives![0]] },
            ex with { LabelTargets = [new("red", ""), new("missing", "")] },
            ex with { LabelTargets = [new("red", ""), new("red", "")] },
            ex with { LabelTargets = null },
            ex with { Answer = JsonElement.Parse("""{"blue":"蓝"}""") },
            Question(Types.Matching, """{"x":"A","X":"B"}"""),
            Question(Types.Matching, """{"x":" "}"""),
            Question(Types.Matching, """{" ":"B"}"""),
            ordering with { Options = ["A", "B"] },
            ordering with { Options = ["A", "B", "B"] },
            ordering with { Answer = JsonElement.Parse("[0,1,1]") },
            ordering with { Answer = JsonElement.Parse("[0,1,3]") }
        ];
        Assert.All(invalid, question => Assert.Equal("format_error", Grading.SelfCheckAnswerKey(question).Outcome));
        Assert.Equal("correct", Grading.SelfCheckAnswerKey(ex with { Primitives = null }).Outcome);
        Assert.Equal("correct", Grading.SelfCheckAnswerKey(ordering).Outcome);
    }

    [Fact]
    public void CurveFieldsMustBeFiniteOrderedAndReachable()
    {
        var ex = Question(Types.CurvePrediction, "[1,2,1]") with { PredictionSamplePoints = [1, 4, 6], PredictionYRange = new(1, 2) };
        Assert.Equal("correct", Grading.SelfCheckAnswerKey(ex).Outcome);
        ExercisePayload[] invalid =
        [
            ex with { PredictionSamplePoints = [1, 2] },
            ex with { PredictionSamplePoints = [1, 2, 2] },
            ex with { PredictionSamplePoints = [1, 5, 4] },
            ex with { PredictionSamplePoints = [1, double.NaN, 2] },
            ex with { PredictionSamplePoints = [-double.MaxValue, 2, double.MaxValue] },
            ex with { PredictionYRange = new(2, 1) },
            ex with { PredictionYRange = new(-1, 1) },
            ex with { PredictionYRange = new(-double.MaxValue, double.MaxValue) },
            ex with { Tolerance = -1 },
            ex with { Tolerance = double.NaN }
        ];
        Assert.All(invalid, question => Assert.Equal("format_error", Grading.SelfCheckAnswerKey(question).Outcome));
        Assert.Null(ExerciseReview.Correct(ex, JsonElement.Parse("[0,1,1]"), "", Grading));
        Assert.NotNull(ExerciseReview.Correct(ex, JsonElement.Parse("[1,1,1]"), "", Grading));
    }

    [Theory]
    [InlineData("1,,2,1")]
    [InlineData("1, ,1")]
    [InlineData("1,1e999,1")]
    [InlineData("1,NaN,1")]
    [InlineData("1 1")]
    public void MissingAndInvalidSamplesCannotShiftOrBeMarkedComplete(string input)
    {
        var ex = Question(Types.CurvePrediction, "[1,2,1]");
        Assert.False(GradingEngine.IsResponseComplete(ex, input));
        Assert.Equal("format_error", Grading.Grade(ex, input).Outcome);
        Assert.True(GradingEngine.IsResponseComplete(ex, "[1, 2, 1]"));
        Assert.True(GradingEngine.IsResponseComplete(ex, "3 3 3"));
        Assert.Equal("correct", Grading.Grade(ex, "1 2 1").Outcome);
        Assert.Equal("correct", Grading.Grade(ex, "[1, 2, 1]").Outcome);
    }

    [Fact]
    public void NumericDraftKeepsAnUnfinishedEditAndSeparatorsInItsOriginalCell()
    {
        var ex = Question(Types.CurvePrediction, "[1,2,3,4]");
        string[] samples = ["", "1.2e-", "1,2", " 4 "];
        var saved = GradingEngine.WriteSamples(samples);
        Assert.Equal(samples, GradingEngine.ReadSamples(ex, saved));
        Assert.False(GradingEngine.IsResponseComplete(ex, saved));
        Assert.Null(GradingEngine.ParseAnswerKey(ex, saved));
        Assert.Equal("1,2,3,4", GradingEngine.WriteSamples(["1", "2", "3", "4"]));
    }

    [Fact]
    public void NoSuggestionCanTurnAnOldHintIntoTheAnswer()
    {
        var original = Question(Types.ShortAnswer, "\"甲方\"") with { Hints = ["请从乙方的角度考虑"] };
        Assert.Null(ExerciseReview.Correct(original, JsonElement.Parse("\"乙方\""), "更正", Grading));
        Assert.NotNull(ExerciseReview.Correct(original, JsonElement.Parse("\"丙方\""), "更正", Grading));
    }

    [Theory]
    [InlineData("-x^2", "(−(x ^ 2))")]
    [InlineData("(-x)^2", "((−x) ^ 2)")]
    [InlineData("2x+1", "((2 × x) + 1)")]
    [InlineData("π×sqrt(4)", "(π × sqrt(4))")]
    [InlineData("x+2", "(x + 2)")]
    public void ParsePreviewKeepsActualOrderAndPrecedence(string text, string expected)
    {
        Assert.True(MathExpressionEngine.TryParse(text, out var expr, out _));
        Assert.Equal(expected, MathExpressionEngine.Describe(expr!));
    }
}
