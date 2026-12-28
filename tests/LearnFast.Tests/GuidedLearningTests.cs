using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Grading;
using LearnFast.Core.Exercises;
using LearnFast.Core.Scheduling;
using LearnFast.Core.Validation;
using Xunit;

namespace LearnFast.Tests;

public sealed class GuidedLearningTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void VariantChecksNamedParametersAndEvidenceWithoutGuessingMissingAnswers()
    {
        var template = new ExerciseTemplatePayload
        {
            Id = "area", TopicId = "a1", Pattern = "{{width}} × {{width}}", AnswerExpression = "width^2", Refs = ["source"],
            Parameters = new() { ["width"] = new() { Min = -7, Max = -7 } }
        };
        var manifest = Course("a", "2027-02-11") with
        {
            Citations = new() { ["source"] = new() { SourceId = "text", Quote = "Square the side", Locator = new() { Kind = "page", Page = 1 } } }
        };
        var validator = new CourseValidator(new GradingEngine(), CourseScaleLimits.Existing);
        var allowed = new HashSet<string> { "source" };
        var q = Assert.IsType<ExercisePayload>(validator.CreateVariant(manifest, template, 3, allowed));
        Assert.Equal(49, q.Answer!.Value.GetDouble());
        Assert.Equal(new TemplateInstancePayload("area", 3), q.TemplateInstance);
        Assert.Equal(q.Id, validator.CreateVariant(manifest, template, 9, allowed)?.Id);
        Assert.Null(validator.CreateVariant(manifest, template, 3, new HashSet<string>()));
        Assert.Null(validator.CreateVariant(manifest, template with { Refs = [] }, 3, allowed));
        Assert.Null(validator.CreateVariant(manifest, template with { AnswerExpression = null }, 3, allowed));
        Assert.Null(validator.CreateVariant(manifest, template with { AnswerExpression = "width/0" }, 3, allowed));
        Assert.Null(validator.CreateVariant(manifest, template with { Pattern = "{{unknown}}" }, 3, allowed));
        Assert.False(ExerciseTemplateEngine.TryInstantiate(template with
        {
            Parameters = new() { ["width"] = new() { Choices = ["2+3"] } }
        }, 3, out _));
        var legacy = new TopicFilePayload { TopicId = "a1", Templates = [template with { Refs = [] }] };
        Assert.False(validator.ValidateTopic(manifest, legacy, allowed).IsValid);
        Assert.True(validator.ValidateNextTopic(manifest, legacy, allowed, null, preserveUnknownBlocks: true).IsValid);
        Assert.False(ExerciseTemplateEngine.CanOffer(legacy.Templates[0]));
    }

    private static ExercisePayload Question(int difficulty, string topic = "t") => new()
    {
        Id = $"{topic}-{difficulty}", Type = "numeric", TopicId = topic, Difficulty = difficulty, Prompt = "Value?"
    };

    [Fact]
    public void SelectorStepsBothWaysAndRepeatsOnlyAfterAllAlternatives()
    {
        var pool = Enumerable.Range(1, 5).Select(d => Question(d)).ToArray();
        Assert.Equal("t-3", AdaptiveExerciseSelector.SelectNext(pool, 0.5, history: null)?.Id);
        var state = AdaptiveExerciseSelector.Record(new(), pool[2], true);
        Assert.Equal("t-4", AdaptiveExerciseSelector.SelectNext(pool, 0.55, state.PracticeHistory["t"])?.Id);
        state = AdaptiveExerciseSelector.Record(state, pool[2], false);
        Assert.Equal("t-2", AdaptiveExerciseSelector.SelectNext(pool, 0.45, state.PracticeHistory["t"])?.Id);
        Assert.Equal(["t-3"], state.PracticeHistory["t"].ExerciseIds);
        var allSeen = new PracticeHistoryPayload(["t-4", "t-1", "t-2", "t-3", "other", "t-5"], true, 1);
        Assert.Equal("t-4", AdaptiveExerciseSelector.SelectNext(pool, 0.4, allSeen)?.Id);
        Assert.Equal("t-5", AdaptiveExerciseSelector.SelectNext([pool[4]], 0.4, allSeen)?.Id);
    }

    [Fact]
    public void ReadingAndSkippingCannotCompleteAnIndependentCheck()
    {
        var first = ConceptMasteryTracker.RecordCheck(new(), "a", true);
        var skipped = ConceptMasteryTracker.Skip(first);
        Assert.True(skipped.PassedUnchecked);
        Assert.False(ConceptMasteryTracker.IsMastered(skipped));
        Assert.Same(skipped, ConceptMasteryTracker.RecordCheck(skipped, "a", true));
        var completed = ConceptMasteryTracker.RecordCheck(skipped, "b", true);
        Assert.False(completed.PassedUnchecked);
        Assert.True(ConceptMasteryTracker.IsMastered(completed));
        Assert.Same(completed, ConceptMasteryTracker.Skip(completed));
    }

    [Fact]
    public void OnlyAnIndependentDueAnswerAdvancesAStoredQuestion()
    {
        var q = Question(2);
        var wrong = MistakeBookManager.RecordAttempt(new(), q, false, false, Now);
        Assert.Same(wrong, MistakeBookManager.RecordAttempt(wrong, q, true, false, Now.AddHours(23)));
        Assert.Same(wrong, MistakeBookManager.RecordAttempt(wrong, q, true, true, Now.AddDays(1)));
        var passed = MistakeBookManager.RecordAttempt(wrong, q, true, false, Now.AddDays(1));
        Assert.Equal(1, passed.MistakeBook[q.Id].StageIndex);
        Assert.Same(q, passed.MistakeBook[q.Id].Question);
        Assert.Equal(Now.AddDays(4), passed.MistakeBook[q.Id].NextDueUtc);
        Assert.True(LearningSnapshot.IsReadable(passed));
        Assert.False(LearningSnapshot.IsReadable(passed with
        {
            MistakeBook = new() { [q.Id] = passed.MistakeBook[q.Id] with { Question = Question(3) } }
        }));
    }

    private static CourseManifestPayload Course(string id, string date) => new()
    {
        Id = id, Title = id, ExamDate = date,
        Topics = Enumerable.Range(1, 3).Select(n => new TopicSummaryPayload
        {
            Id = $"{id}{n}", Title = $"Part {n}", Weight = n, EstimatedMinutes = 5, File = $"{id}{n}.json", Status = "ready"
        }).ToList()
    };

    [Fact]
    public void DailyPlanRotatesByExamDateAndKeepsHigherGainFirstWithinACourse()
    {
        var scheduler = new DailyPlanScheduler(new BetaMasteryCalculator());
        CoursePlanInput[] courses = [new(Course("a", "2027-02-03"), new(), new()), new(Course("b", "2027-01-28"), new(), new())];
        var plan = scheduler.BuildPlan(courses, Now, "2026-12-28", 40);
        Assert.Equal(["b3", "a3", "b2", "a2"], plan.Items.Where(i => i.Kind == "lesson").Select(i => i.TargetId));
        Assert.Equal(40, plan.PlannedMinutes);
    }

    [Fact]
    public void DiagnosticRespectsTimeAndFiltersPreviouslyMeasuredAndDisputedItems()
    {
        var progress = new ProgressPayload { TopicMastery = new() { ["a2"] = new() { Alpha = 5, LastDecayUtc = Now } } };
        ExercisePayload[] pool = [Question(1, "a1"), Question(2, "a1"), Question(1, "a2"), Question(3, "a3"),
            Question(2, "a3") with { Review = new() { Status = "disputed" } }];
        var course = Course("a", "2027-01-20");
        var test = AdaptiveExerciseSelector.Diagnostic(course, pool, progress, new BetaMasteryCalculator(), Now, 4);
        Assert.Equal(["a3-3", "a1-1"], test.Select(q => q.Id));
        var shortTest = AdaptiveExerciseSelector.Diagnostic(course, pool, progress, new BetaMasteryCalculator(), Now, 2);
        Assert.Equal("a1-2", Assert.Single(shortTest).Id);
    }
}
