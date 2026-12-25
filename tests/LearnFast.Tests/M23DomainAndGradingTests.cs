using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using LearnFast.Core.Scheduling;
using Xunit;

namespace LearnFast.Tests;

public sealed class M23DomainAndGradingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void MistakeBookManager_Follows1_3_7_16_35AndRemovesAfterFinalCorrect()
    {
        var progress = new ProgressPayload();
        progress = MistakeBookManager.RecordWrongAttempt(progress, "e1", "t01", Now);
        Assert.Equal(0, progress.MistakeBook["e1"].StageIndex);
        Assert.Equal(1, progress.MistakeBook["e1"].WrongCount);
        Assert.Equal(Now.AddDays(1), progress.MistakeBook["e1"].NextDueUtc);

        int[] expectedDays = [3, 7, 16, 35];
        for (var i = 0; i < expectedDays.Length; i++)
        {
            progress = MistakeBookManager.RecordCorrectReview(progress, "e1", Now);
            Assert.Equal(i + 1, progress.MistakeBook["e1"].StageIndex);
            Assert.Equal(Now.AddDays(expectedDays[i]), progress.MistakeBook["e1"].NextDueUtc);
        }

        // 第 5 次通过（35 天阶段后）应移出错题本。
        progress = MistakeBookManager.RecordCorrectReview(progress, "e1", Now);
        Assert.DoesNotContain("e1", progress.MistakeBook.Keys);

        // 再次做错重置回 stage 0 并累加错次。
        progress = MistakeBookManager.RecordWrongAttempt(progress, "e2", "t01", Now);
        progress = MistakeBookManager.RecordCorrectReview(progress, "e2", Now);
        progress = MistakeBookManager.RecordWrongAttempt(progress, "e2", "t01", Now);
        Assert.Equal(0, progress.MistakeBook["e2"].StageIndex);
        Assert.Equal(2, progress.MistakeBook["e2"].WrongCount);
        Assert.Single(MistakeBookManager.GetDueEntries(progress, Now.AddDays(2)));
    }

    [Fact]
    public void LearningStatsCalculator_ComputesStreakHeatmapAndTopicMastery()
    {
        var manifest = new CourseManifestPayload
        {
            Id = "c1",
            Title = "测试课",
            Topics = [new TopicSummaryPayload { Id = "t01", Title = "主题一", File = "topics/t01.json" }]
        };
        var progress = new ProgressPayload
        {
            DailyStudySeconds = new Dictionary<string, int>(StringComparer.Ordinal)
            {
                ["2026-12-23"] = 900,
                ["2026-12-24"] = 2000,
                ["2026-12-25"] = 4000
            }
        };

        var stats = LearningStatsCalculator.Compute(manifest, progress, new BetaMasteryCalculator(), Now, "2026-12-25", totalAttempts: 10, correctAttempts: 8, heatmapDaysCount: 7);
        Assert.Equal(6900, stats.TotalStudySeconds);
        Assert.Equal(3, stats.CurrentStreakDays);
        Assert.Equal(0.8, stats.AccuracyRatio, 6);
        Assert.Equal(7, stats.HeatmapDays.Count);
        Assert.Equal(4, stats.HeatmapDays[^1].IntensityLevel);
        Assert.Single(stats.TopicStats);
    }

    [Fact]
    public void GradingEngine_Phase2Types_HandleCorrectPartialWrongAndFormatError()
    {
        var engine = new GradingEngine();

        // 1. Ordering
        using var orderAns = JsonDocument.Parse("[0,2,1]");
        var orderEx = new ExercisePayload { Id = "o1", Type = LearnFastDomainConstants.ExerciseTypes.Ordering, TopicId = "t1", Prompt = "排序", Answer = orderAns.RootElement.Clone() };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, engine.SelfCheckAnswerKey(orderEx).Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, engine.Grade(orderEx, "A,C,B").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Partial, engine.Grade(orderEx, "0,1,2").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, engine.Grade(orderEx, "0,0,1").Outcome);

        // 2. Matching
        using var matchAns = JsonDocument.Parse("""{"0":"B","1":"A"}""");
        var matchEx = new ExercisePayload { Id = "m1", Type = LearnFastDomainConstants.ExerciseTypes.Matching, TopicId = "t1", Prompt = "匹配", Answer = matchAns.RootElement.Clone() };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, engine.SelfCheckAnswerKey(matchEx).Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Partial, engine.Grade(matchEx, "0:B,1:C").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, engine.Grade(matchEx, "bad").Outcome);

        // 3. Diagram Labeling
        using var labelAns = JsonDocument.Parse("""{"sun":"太阳","panel":"太阳能板"}""");
        var labelEx = new ExercisePayload { Id = "d1", Type = LearnFastDomainConstants.ExerciseTypes.DiagramLabeling, TopicId = "t1", Prompt = "标注", Answer = labelAns.RootElement.Clone() };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, engine.SelfCheckAnswerKey(labelEx).Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Partial, engine.Grade(labelEx, "sun:太阳,panel:电池").Outcome);

        // 4. Curve Prediction
        using var curveAns = JsonDocument.Parse("[0, 1, 0]");
        var curveEx = new ExercisePayload { Id = "c1", Type = LearnFastDomainConstants.ExerciseTypes.CurvePrediction, TopicId = "t1", Prompt = "画曲线", Answer = curveAns.RootElement.Clone(), Tolerance = 0.05 };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, engine.SelfCheckAnswerKey(curveEx).Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Partial, engine.Grade(curveEx, "0,1.01,0.8").Outcome);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, engine.Grade(curveEx, "0,1").Outcome);

        // 5. Open Ended
        var openBad = new ExercisePayload { Id = "oe0", Type = LearnFastDomainConstants.ExerciseTypes.OpenEnded, TopicId = "t1", Prompt = "论述" };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, engine.SelfCheckAnswerKey(openBad).Outcome);
        var openGood = openBad with { RubricCriteria = [new RubricCriterionPayload("r1", "论据", 5)] };
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, engine.SelfCheckAnswerKey(openGood).Outcome);
        Assert.Equal("requires_rubric_grader", engine.Grade(openGood, "我的解答").DiagnosticCode);
    }

    [Fact]
    public void ExerciseTemplateEngine_IsDeterministicBySeed()
    {
        var template = new ExerciseTemplatePayload
        {
            Id = "tpl_lin",
            TopicId = "t01",
            Pattern = "计算 {{a}} * {{b}} 的值。",
            DefaultSeed = 42,
            AnswerExpression = "a * b",
            Parameters = new Dictionary<string, TemplateParameterSpecPayload>(StringComparer.Ordinal)
            {
                ["a"] = new() { Min = 2, Max = 12 },
                ["b"] = new() { Min = 3, Max = 15 }
            }
        };

        var ex1 = ExerciseTemplateEngine.Instantiate(template, 42);
        var ex2 = ExerciseTemplateEngine.Instantiate(template, 42);
        var ex3 = ExerciseTemplateEngine.Instantiate(template, 99);

        Assert.Equal(ex1.Prompt, ex2.Prompt);
        Assert.Equal(ex1.Answer!.Value.GetRawText(), ex2.Answer!.Value.GetRawText());
        Assert.NotEqual(ex1.Id, ex3.Id);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, new GradingEngine().SelfCheckAnswerKey(ex1).Outcome);
    }
}
