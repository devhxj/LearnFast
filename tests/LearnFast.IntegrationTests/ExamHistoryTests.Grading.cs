using System.Text.Json;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Grading;
using Xunit;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExamStatuses;

namespace LearnFast.IntegrationTests;

public sealed partial class ExamHistoryTests
{
    private static ExercisePayload Written => Exercise with
    {
        Type = Types.OpenEnded, Prompt = "解释公转，举例说明。", Options = null,
        Answer = JsonElement.Parse("\"绕另一物体运动\""),
        RubricCriteria = [new("meaning", "定义", 3), new("example", "举例", 1)]
    };

    [Fact]
    public async Task WrittenExamDoesNotRevealKeyBeforeSubmissionAndResumesPartialSelfAssessment()
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        var ex = Written;
        var course = await CreateAsync(ex);
        course.StartExam(Now);
        await course.SaveExamAsync();
        var meaning = AppStrings.Format("exercise.criterion", "定义", 3);
        var example = AppStrings.Format("exercise.criterion", "举例", 1);
        var grading = AppStrings.Format("exam.grading", 0, 1);
        var reference = AppStrings.Format("study.ask_answer", ex.Answer!.Value.GetString()!);
        using (var ui = new InteractionWindow(1320, 1400))
        {
            var page = new MainPage { Runtime = _runtime, InitialTab = MainPage.TabExam };
            ui.Mount(page);
            ui.WaitFor(ex.Prompt);
            ui.Type(ex.Prompt, "地球绕太阳运动");
            Assert.False(ui.Has(reference));
            Assert.False(ui.Has(ex.Solution));
            Assert.False(ui.Has(meaning));
            ui.Click(AppStrings.Get("exam.submit"));
            ui.WaitFor(grading);
            Assert.True(ui.Has(reference));
            Assert.True(ui.Has(ex.Solution));
            Assert.Equal(Status.Grading, page.ExamState!.Instance.Status);
            ui.Type(meaning, "2");
            var first = page.ExamState.Instance;
            ui.TypeFocused(".5");
            Assert.Equal("2", first.RubricDrafts![ex.Id]["meaning"]);
            Assert.Equal("2.5", page.ExamState.Instance.RubricDrafts![ex.Id]["meaning"]);
            ui.Click(AppStrings.Get("exercise.self"));
            Assert.True(ui.Has(AppStrings.Get("exercise.invalid")));
            Assert.Empty(page.ExamState.Instance.Results);
        }
        var saved = await ReopenAsync();
        Assert.Equal(0, saved.Progress.TotalAttempts);
        Assert.Equal("2.5", saved.Exam!.Instance.RubricDrafts![ex.Id]["meaning"]);
        using (var ui = new InteractionWindow(1320, 1400))
        {
            var page = new MainPage { Runtime = _runtime, InitialTab = MainPage.TabExam };
            ui.Mount(page);
            ui.WaitFor(grading);
            ui.Type(example, "1");
            ui.Click(AppStrings.Get("exercise.self"));
            ui.WaitFor(AppStrings.Get("exam.details"));
            Assert.Equal(1.75, page.ExamState!.Report!.TotalScore);
            Assert.Null(page.ExamState.Instance.RubricDrafts);
            ui.Click(AppStrings.Format("exam.open_detail", 1));
            Assert.True(ui.Has("定义 · 2.5 / 3"));
            Assert.True(ui.Has("举例 · 1 / 1"));
            Assert.True(ui.Has(AppStrings.Get("exercise.graded_self")));
        }
        var report = await ReopenAsync();
        Assert.Equal(1, report.Progress.TotalAttempts);
        Assert.Equal(1.75, report.Exam!.Report!.TotalScore);
        Assert.Equal(2, report.Exam.Instance.Results[ex.Id].Assessment!.Criteria!.Count);
        Assert.Null(report.Exam.Instance.RubricDrafts);
    }

    [Fact]
    public async Task EachQuestionKeepsItsOwnRubricAndLockedGradeThroughAnotherRestart()
    {
        var one = Written;
        var two = Written with { Id = "moon", Prompt = "描述月球的公转。" };
        var course = await CreateAsync(one, two);
        course.StartExam(Now);
        var exam = course.Exam!;
        exam.SetDraftAnswer(one.Id, "first");
        exam.SetDraftAnswer(two.Id, "second");
        Assert.True(exam.BeginAssessment());
        var a = exam.AssessmentCard(one.Id);
        a.UpdateRubricInput("meaning", "2");
        exam.SaveRubricDraft(a);
        var b = exam.AssessmentCard(two.Id);
        b.UpdateRubricInput("meaning", ".");
        b.UpdateRubricInput("unknown", "3");
        Assert.True(exam.SaveRubricDraft(b));
        Assert.Single(exam.Instance.RubricDrafts![two.Id]);
        var modelGrade = await _runtime.OpenEndedGrader.GradeAsync(one, a.InputText, true, cancellationToken: Ct);
        exam.ScoreRubric(one.Id, modelGrade);
        Assert.False(exam.SaveRubricDraft(a));
        Assert.False(exam.IsPending(a));
        Assert.Equal([two.Id], exam.Instance.RubricDrafts!.Keys);
        await course.SaveExamAsync();
        var resumed = await ReopenAsync();
        var active = resumed.Exam!;
        Assert.Equal([two.Id], active.PendingRubrics);
        Assert.Equal(".", active.AssessmentCard(two.Id).RubricInputs["meaning"]);
        Assert.Throws<InvalidOperationException>(() => active.AssessmentCard(one.Id));
        Assert.Throws<InvalidOperationException>(() => active.ScoreRubric(one.Id, modelGrade));
        var grade = OpenEndedGradingService.CreateSelfGraded(two, new Dictionary<string, double> { ["meaning"] = 3, ["example"] = 1 });
        active.ScoreRubric(two.Id, grade);
        Assert.Equal(3, active.Submit(_runtime.Grading, Now).TotalScore);
        await resumed.SaveExamAsync();
        var final = (await ReopenAsync()).Exam!;
        Assert.True(final.Instance.Results[two.Id].Assessment!.SelfGraded);
        var firstGrade = final.Instance.Results[one.Id].Assessment!;
        Assert.Equal(3, firstGrade.GraderScores.Count);
        Assert.Equal(modelGrade.Criteria, firstGrade.Criteria);
        Assert.Equal("Fake AI · 50%", firstGrade.Criteria![0].Reason);
        Assert.Empty(final.PendingRubrics);
        Assert.Null(final.Instance.RubricDrafts);
        var corrupt = final.Instance with { Results = new(final.Instance.Results)
        {
            [one.Id] = final.Instance.Results[one.Id] with { Assessment = firstGrade with { NormalizedScore = .9 } }
        }};
        Assert.False(LearningSnapshot.IsReadable(corrupt));
        Assert.Throws<InvalidOperationException>(() => final.ScoreRubric(two.Id, grade));
    }

    [Fact]
    public async Task PracticeShowsAnswerOnlyOnExplicitSelfReviewAndDoesNotRequireAModel()
    {
        var ex = Written;
        var workspace = await CreateAsync(ex);
        workspace.SetPractice([ex]);
        var card = Assert.Single(workspace.Practice);
        using var ui = new InteractionWindow(1120, 1400);
        ui.Mount(new StudyActivityView { Palette = ThemePalette.WarmPaper, Course = workspace, CanGradeWithModel = false });
        Assert.True(ui.Has(AppStrings.Get("exercise.no_model")));
        Assert.False(ui.Has(AppStrings.Get("exercise.single")));
        ui.Click(AppStrings.Get("exercise.compare"));
        Assert.False(ui.Has(ex.Solution));
        ui.Type(ex.Prompt, "定义");
        ui.TypeFocused("和举例");
        Assert.Equal("定义和举例", card.InputText);
        Assert.False(ui.Has(ex.Solution));
        ui.Click(AppStrings.Get("exercise.compare"));
        Assert.True(ui.Has(ex.Solution));
        Assert.True(card.Assisted);
        Assert.Equal(0, card.AttemptsUsed);
        ui.Type(AppStrings.Format("exercise.criterion", "定义", 3), "3");
        ui.Type(AppStrings.Format("exercise.criterion", "举例", 1), "0");
        Assert.Equal(3, card.ReadSelfAssessment()!["meaning"]);
        ui.Type(ex.Prompt, "修改");
        Assert.Null(card.ReadSelfAssessment());
        Assert.Empty(card.RubricInputs);
    }
}
