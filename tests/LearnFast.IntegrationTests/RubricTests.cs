using System.Text.Json;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Grading;
using LearnFast.Infrastructure.Grading;
using LearnFast.Infrastructure.Llm;
using Microsoft.Extensions.AI;
using Xunit;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.IntegrationTests;

/// <summary>离线模拟独立评分者，检查协议、宿主分项换算、拒绝路径与裁判的信息边界。</summary>
public sealed class RubricTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static ExercisePayload Question => new()
    {
        Type = Types.OpenEnded, Id = "proof", TopicId = "geometry", Prompt = "Explain your reasoning",
        RubricCriteria = [new("rule", "Rule", 8), new("example", "Example", 2)]
    };

    private static string Response(double proof, double example, string comment)
    {
        CriterionGradePayload[] points = [new("example", example, comment), new("rule", proof, comment)];
        var json = JsonSerializer.Serialize(points, ContractsJsonContext.Default.IReadOnlyListCriterionGradePayload);
        return $$"""{"criteria":{{json}},"score":1,"feedback":"{{comment}}"}""";
    }

    [Fact]
    public async Task SingleUsesOnlyWeightedRawPointsAndReordersCriteria()
    {
        var client = new FakeChatClient([FakeChatTurn.Text(Response(3.5, 2, "partial"))]);
        var service = new OpenEndedGradingService(() => client);
        var result = await service.GradeAsync(Question, "explanation", cancellationToken: Ct);
        Assert.Equal(0.55, result.NormalizedScore);
        Assert.Equal(10, result.MaxPoints);
        Assert.Equal([0.55], result.GraderScores);
        Assert.Equal(["rule", "example"], result.Criteria!.Select(e => e.Id));
        Assert.Equal([3.5, 2], result.Criteria!.Select(e => e.Points));
        Assert.Equal("partial", result.Criteria![0].Reason);
        var request = Assert.Single(client.RecordedRequests);
        Assert.Contains("max_points", request[1].Text);
        Assert.Contains("label=\"student_response\"", request[1].Text);
        Assert.False(result.UsedMultiGrader);
        Assert.False(result.SelfGraded);
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""null""")]
    [InlineData("""[{"id":"rule","points":2,"reason":"ok"}]""")]
    [InlineData("""[{"id":"rule","points":2,"reason":"ok"},{"id":"rule","points":2,"reason":"again"}]""")]
    [InlineData("""[{"id":"rule","points":2,"reason":"ok"},{"id":"missing","points":2,"reason":"other"}]""")]
    [InlineData("""[{"id":"rule","points":2,"reason":"ok"},{"id":"example","points":2.01,"reason":"too high"}]""")]
    [InlineData("""[{"id":"rule","points":-1,"reason":"low"},{"id":"example","points":1,"reason":"ok"}]""")]
    [InlineData("""[{"id":"rule","reason":"missing"},{"id":"example","points":0,"reason":"ok"}]""")]
    [InlineData("""[{"id":"rule","points":1,"points":2,"reason":"two"},{"id":"example","points":1,"reason":"ok"}]""")]
    [InlineData("""[{"id":"rule","points":1,"reason":"  "},{"id":"example","points":1,"reason":"ok"}]""")]
    [InlineData("""[{"id":"rule","points":1e999,"reason":"inf"},{"id":"example","points":1,"reason":"ok"}]""")]
    public async Task BadCriteriaNeverFallBackToDeclaredScore(string entries)
    {
        var service = new OpenEndedGradingService(() => new FakeChatClient(
            [FakeChatTurn.Text("""{"score":1,"criteria":""" + entries + "}")]));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.GradeAsync(Question, "answer", cancellationToken: Ct));
    }

    [Fact]
    public async Task FourGradersAverageBothMiddleAssessmentsWithoutCallingJudgeAtThreshold()
    {
        var replies = new Queue<string>([Response(5, 2, "b"), Response(3, 1.5, "a"), Response(6, 0, "c"), Response(4, 1, "d")]);
        var service = new OpenEndedGradingService(() => new FakeChatClient([FakeChatTurn.Text(replies.Dequeue())]));
        var grade = await service.GradeAsync(Question, "response", true, 4, Ct);
        Assert.Empty(replies);
        Assert.Equal([.7, .45, .6, .5], grade.GraderScores);
        Assert.Equal(0.55, grade.NormalizedScore);
        Assert.Equal([5, .5], grade.Criteria!.Select(x => x.Points));
        Assert.Equal("d\nc", grade.Criteria![0].Reason);
        Assert.True(grade.UsedMultiGrader);
        Assert.False(grade.UsedJudgeTieBreak);
    }

    [Fact]
    public async Task DisagreementPromptsIndependentJudgeWithScoresOnly()
    {
        var clients = new[] { Response(6, 2, "high"), Response(1, 0, "private notes"), Response(4, 1, "mid"), Response(4, 2, "final") }
            .Select(raw => new FakeChatClient([FakeChatTurn.Text(raw)])).ToArray();
        var index = 0;
        var service = new OpenEndedGradingService(() => clients[index++]);
        var grade = await service.GradeAsync(Question, "response", true, 3, Ct);
        var judge = Assert.Single(clients[3].RecordedRequests);
        Assert.DoesNotContain("private notes", judge[1].Text);
        Assert.Contains("0.8,0.1,0.5", judge[1].Text);
        Assert.True(grade.UsedJudgeTieBreak);
        Assert.Equal("final", grade.JudgeFeedback);
        Assert.Equal(.6, grade.NormalizedScore);
        Assert.All(grade.Criteria!, entry => Assert.Equal("final", entry.Reason));
        Assert.Equal([4, 2], grade.Criteria!.Select(x => x.Points));
    }

    [Fact]
    public async Task TruncatedReplyCannotFinalizeAnExamEvenWithACompleteJsonObject()
    {
        var service = new OpenEndedGradingService(() => new FakeChatClient([
            FakeChatTurn.Text(Response(6, 1, "ok")) with { FinishReason = ChatFinishReason.Length }]));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.GradeAsync(Question, "response", cancellationToken: Ct));
    }

    [Fact]
    public void MissingAndOutOfRangeSelfScoresAreNotConvertedToRealGrades()
    {
        var points = new Dictionary<string, double> { ["rule"] = 6 };
        Assert.Throws<InvalidDataException>(() => OpenEndedGradingService.CreateSelfGraded(Question, points));
        foreach (var value in new[] { double.NaN, double.PositiveInfinity, -.01, 2.01 })
        {
            points["example"] = value;
            Assert.Throws<InvalidDataException>(() => OpenEndedGradingService.CreateSelfGraded(Question, points));
        }
        points["example"] = 0;
        Assert.Equal(.6, OpenEndedGradingService.CreateSelfGraded(Question, points).NormalizedScore);
        Assert.False(RubricScoring.HasValidCriteria(Question with { RubricCriteria = [new("r", "same", 1), new("r", "same", 2)] }));
    }
}
