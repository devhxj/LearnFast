using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using Xunit;
using Outcomes = LearnFast.Contracts.LearnFastDomainConstants.GradingOutcomes;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Tests;

public sealed class ExamScoringTests
{
    [Fact]
    public void MixedSectionsCannotConsumeTheOnlyMatchingTypedQuestions()
    {
        ExercisePayload[] pool =
        [
            Exercise("number", "a"), Exercise("other", "a") with { Type = Types.ShortAnswer },
            Exercise("extra", "b") with { Type = Types.ShortAnswer }
        ];
        var template = new ExamTemplatePayload
        {
            Id = "mixed", Title = "Mixed", DurationMinutes = 28, Sections =
            [
                new("Mixed", [], 1, 4), new("A", ["a"], 1, 7), new("Numbers", [], 1, 10, Types.Numeric)
            ]
        };
        for (var seed = 0; seed < 50; seed++)
        {
            var plan = ExamPlanner.Plan("exam", "c", template, pool, seed);
            Assert.Equal(0, plan.MissingQuestions);
            Assert.Equal(["extra", "other", "number"], plan.Instance.QuestionIds);
            Assert.Equal(10, plan.Instance.QuestionPoints["number"]);
            Assert.Equal(21, plan.TotalPoints);
        }
        var missing = ExamPlanner.Plan("exam", "c", template, pool[..2], 1);
        Assert.Equal(1, missing.MissingQuestions);
        Assert.False(missing.UsedCourseFallback);
        var none = template with { Sections = [new("Unavailable", [], 8, 10, Types.Ordering)] };
        var fallback = ExamPlanner.Plan("exam", new CourseManifestPayload
        {
            Id = "c", Title = "Course", Topics = [new() { Id = "a", Title = "A", File = "topics/a.json" }], ExamTemplates = [none]
        }, pool, 2);
        Assert.True(fallback.UsedCourseFallback);
        Assert.Equal(8, fallback.MissingQuestions);
        Assert.Equal(2, fallback.Instance.QuestionIds.Count);
    }

    [Fact]
    public void PlanUsesTopicWeightsAndDifficultyWithoutASampleAndHonorsOverlappingSections()
    {
        var course = new CourseManifestPayload
        {
            Id = "c", Title = "Numbers", Topics =
            [
                new() { Id = "low", Title = "Intro", Weight = 2, File = "topics/low.json" },
                new() { Id = "high", Title = "Advanced", Weight = 5, File = "topics/high.json" }
            ]
        };
        ExercisePayload[] pool = [Exercise("a", "high", 4), Exercise("b", "low", 3), Exercise("c", "low", 1),
            Exercise("d", "high", 4) with { Review = new() { Status = LearnFastDomainConstants.ExerciseReviewStatuses.Disputed } }];
        var plan = ExamPlanner.Plan("ex", course, pool, 10);
        Assert.Equal(["c", "b", "a"], plan.Instance.QuestionIds);
        Assert.Equal("c", plan.Instance.CurrentQuestionId);
        Assert.Equal(9, plan.TotalPoints);
        Assert.Equal(8 * 60, plan.Instance.RemainingSeconds);
        Assert.Equal(2, plan.Sections.Count);
        Assert.Equal(5, plan.Instance.QuestionPoints["a"]);

        var template = new ExamTemplatePayload
        {
            Id = "template", Title = "Spring", DurationMinutes = 70,
            Sections = [new("A", ["low"], 1, 2), new("B", ["low", "high"], 3, 8)]
        };
        var custom = ExamPlanner.Plan("ex", course with { ExamTemplates = [template] }, pool, 17);
        Assert.Equal(18, custom.TotalPoints);
        Assert.Equal(70 * 60, custom.Instance.RemainingSeconds);
        Assert.Equal([1, 2], custom.Sections.Select(s => s.QuestionCount));
        Assert.Equal(3, custom.Instance.QuestionIds.Distinct().Count());
        Assert.Equal(custom.Instance.QuestionIds, ExamPlanner.Plan("ex", "c", template, pool.Reverse().ToArray(), 17).Instance.QuestionIds);
        Assert.DoesNotContain("d", custom.Instance.QuestionIds);
    }

    [Fact]
    public void ReviewFavorsUntestedQuestionsAndAllocatesByLostPointsWithoutFullScoreTopics()
    {
        var exam = new ExamInstancePayload
        {
            ExamId = "ex", CourseId = "c", Status = "submitted", QuestionIds = ["a", "b", "c", "deleted"],
            QuestionPoints = new() { ["a"] = 9, ["b"] = 5, ["c"] = 7, ["deleted"] = 1 },
            Results = new() { ["a"] = new("heavy", Outcomes.Incorrect, 0), ["b"] = new("light", Outcomes.Partial, 1),
                ["c"] = new("perfect", Outcomes.Correct, 7), ["deleted"] = new("gone", Outcomes.Incorrect, 0) }
        };
        ExercisePayload[] items =
        [
            Exercise("a", "heavy"), Exercise("b", "light"), Exercise("c", "perfect"), Exercise("d", "perfect"),
            Exercise("new", "heavy"), Exercise("another", "heavy") with { Type = Types.TrueFalse },
            Exercise("disputed", "heavy") with { Review = new() { Status = LearnFastDomainConstants.ExerciseReviewStatuses.Disputed } },
            Exercise("fresh", "light")
        ];
        var pool = items.ToDictionary(e => e.Id);
        var report = ExamScoring.Score(exam, pool, new GradingEngine());
        Assert.Equal(8, report.TotalScore);
        Assert.Equal(22, report.MaxScore);
        Assert.Equal(["a", "b"], report.WrongQuestions(pool).Select(e => e.Id));
        Assert.Equal(["new", "another", "fresh"], report.Practice(pool, 3).Select(e => e.Id));
        Assert.Equal(["new", "another", "fresh", "a", "b"], report.Practice(pool, 10).Select(e => e.Id));
        Assert.Empty(report.Practice(pool, 0));
        var perfect = ExamScoring.Score(exam with { QuestionIds = ["c"] }, pool, new GradingEngine());
        Assert.Empty(perfect.Practice(pool, 5));
        Assert.Empty(perfect.WrongQuestions(pool));
    }

    private static ExercisePayload Exercise(string id, string topic, int difficulty = 2) =>
        new() { Id = id, TopicId = topic, Type = Types.Numeric, Difficulty = difficulty, Prompt = id };
}
