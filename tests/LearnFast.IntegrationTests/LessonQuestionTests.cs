using System.Text.Json;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using Xunit;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;
using Outcomes = LearnFast.Contracts.LearnFastDomainConstants.GradingOutcomes;

namespace LearnFast.IntegrationTests;

/// <summary>同一课堂题应同时通过提交校验、显示、分步门控、首答记账和自由预览。</summary>
public sealed class LessonQuestionTests
{
    private static ContentBlockPayload Multiple => new()
    {
        Type = "ask", Kind = Types.MultiChoice, Prompt = "选出所有偶数", Options = ["两个", "三个", "四个"],
        Answer = JsonElement.Parse("[0,2]"), Diagnosis = new() { ["1"] = "三不能被二整除。" }, Refs = ["cit_ref"]
    };
    private static ContentBlockPayload Number => new()
    {
        Type = "ask", Kind = Types.Numeric, Prompt = "半米是多少厘米？", Answer = JsonElement.Parse("50"),
        Unit = "cm", UnitTable = new() { ["m"] = 1, ["cm"] = 0.01 }, Tolerance = 0.0001, Refs = ["cit_ref"]
    };

    private static StudyPageState Open(params ContentBlockPayload[] blocks)
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var lesson = topics[0].Lessons[0] with { Steps = [[.. blocks, new() { Type = "text", Markdown = "后续讲解", Refs = ["cit_ref"] }]] };
        return new(manifest, topics[0] with { Lessons = [lesson] }, lesson);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HeadlessEditorKeepsTheStepClosedUntilAValidExplicitSubmission(bool multi)
    {
        using var lang = AppStrings.PushScopedCulture("zh-Hans");
        using var ui = new InteractionWindow(1320, 1300);
        var block = multi ? Multiple : Number;
        var study = Open(block);
        var attempts = new List<ExercisePayload>();
        ui.Mount(new StudyView
        {
            State = study, Palette = ThemePalette.WarmPaper,
            OnAnsweredQuestion = (exercise, result) => attempts.Add(exercise)
        });
        ui.WaitFor(AppStrings.Get("exercise.submit"));
        ui.Click(AppStrings.Get("exercise.submit"));
        Assert.Equal(Outcomes.FormatError, study.AnswerFor(block)?.Outcome);
        Assert.True(study.CurrentStepHasBlockingAsk);
        Assert.Empty(attempts);
        if (multi)
        {
            ui.Click("四个");
            ui.Click("两个");
        }
        else ui.Type(block.Prompt!, "0.5m");
        Assert.Single(study.VisibleBlocks);
        Assert.Null(study.AnswerFor(block));
        ui.Click(AppStrings.Get("exercise.submit"));
        Assert.Equal(Outcomes.Correct, study.AnswerFor(block)?.Outcome);
        Assert.False(study.CurrentStepHasBlockingAsk);
        Assert.Equal("后续讲解", study.VisibleBlocks.Last().Markdown);
        ui.Click(AppStrings.Get("exercise.submit"));
        Assert.Equal(block.Kind, Assert.Single(attempts).Type);
        Assert.Equal(1, study.ConceptState.ConsecutiveFirstTryCorrect);
    }

    [Fact]
    public void MultiAndNumericKeysShareValidationPreviewAndFirstAttemptRules()
    {
        var multi = Multiple;
        var numeric = Number;
        var study = Open(multi, numeric);
        var validator = new CourseValidator(new GradingEngine());
        var result = validator.ValidateTopic(study.Manifest, study.Topic, study.Manifest.Citations.Keys.ToHashSet());
        Assert.True(result.IsValid, string.Join(",", result.Issues.Select(i => i.Code)));
        var raw = JsonSerializer.Serialize(numeric, ContractsJsonContext.Default.ContentBlockPayload);
        var copy = JsonSerializer.Deserialize(raw, ContractsJsonContext.Default.ContentBlockPayload)!;
        Assert.True(LessonContent.TryCreateQuestion(copy, out var quiz));
        Assert.Equal(Outcomes.Correct, new GradingEngine().Grade(quiz, "1/2m").Outcome);
        Assert.Null(study.AnswerAsk(numeric, "50cm"));
        var answer = study.AnswerAsk(multi, "1");
        Assert.Equal(multi.Diagnosis!["1"], answer?.Result.Feedback);
        Assert.Null(study.AnswerAsk(multi, "0,2"));
        Assert.True(study.CurrentStepHasBlockingAsk);
        Assert.Null(study.AnswerAsk(numeric, "bad"));
        Assert.True(study.CurrentStepHasBlockingAsk);
        Assert.NotNull(study.AnswerAsk(numeric, "50 cm"));
        Assert.False(study.CurrentStepHasBlockingAsk);
        var viewed = Open(multi, numeric);
        viewed.Mode = StudyWalkMode.Reading;
        viewed.PreviewAnswer(multi);
        viewed.PreviewAnswer(numeric);
        Assert.Equal("两个 · 四个", viewed.PreviewedAnswer(multi));
        Assert.Equal("50 cm", viewed.PreviewedAnswer(numeric));
        viewed.Mode = StudyWalkMode.Guided;
        Assert.True(viewed.CurrentStepHasBlockingAsk);
        Assert.Null(viewed.AnswerAsk(multi, "0,2"));
        Assert.Null(viewed.AnswerAsk(numeric, "50cm"));
        Assert.Empty(viewed.ConceptState.UsedExerciseIds);
    }

    [Theory]
    [InlineData(Types.SingleChoice, "-1")]
    [InlineData(Types.MultiChoice, "[1,1]")]
    [InlineData(Types.MultiChoice, "[]")]
    [InlineData(Types.MultiChoice, "[1,8]")]
    [InlineData(Types.MultiChoice, "[\"0\"]")]
    [InlineData(Types.Numeric, "null")]
    [InlineData(Types.Numeric, "1e999")]
    [InlineData(Types.TrueFalse, "false")]
    public void InvalidQuestionsCannotEnterAPlanOrBlockAnExistingLesson(string type, string answer)
    {
        var question = (type == Types.Numeric ? Number : Multiple) with { Kind = type, Answer = JsonElement.Parse(answer) };
        Assert.False(LessonContent.TryCreateQuestion(question, out _));
        var study = Open(question);
        Assert.False(study.CurrentStepHasBlockingAsk);
        Assert.Equal(2, study.VisibleBlocks.Count);
        var check = new CourseValidator(new GradingEngine()).ValidateTopic(study.Manifest, study.Topic, study.Manifest.Citations.Keys.ToHashSet());
        Assert.Contains(check.Issues, i => i.Code == "invalid_ask");
    }
}
