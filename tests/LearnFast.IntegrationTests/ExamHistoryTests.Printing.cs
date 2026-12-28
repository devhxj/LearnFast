using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Core.Abstractions;
using Xunit;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExamStatuses;

namespace LearnFast.IntegrationTests;

public sealed partial class ExamHistoryTests
{
    private sealed class PrintDialogs(string folder) : IPlatformFileDialogService
    {
        public Task<string?> PickOpenFileAsync(string title, IReadOnlyList<string> allowedExtensions, CancellationToken ct) =>
            throw new NotSupportedException();

        public Task<string?> PickSaveFileAsync(string title, string defaultFileName, string extension, CancellationToken ct) =>
            Task.FromResult<string?>(Path.Join(folder, defaultFileName.EndsWith("-answers.html", StringComparison.Ordinal)
                ? "answers.html" : "paper." + extension));
    }

    [Theory]
    [InlineData(null, "zh-Hans")]
    [InlineData(Status.InProgress, "en")]
    [InlineData(Status.Grading, "ko")]
    [InlineData(Status.Submitted, "zh-Hans")]
    public async Task ToolsPrintWhatWasSelectedWithoutStartingAnExamOrGivingAwayAnswers(string? state, string cultureTag)
    {
        using var culture = AppStrings.PushScopedCulture(cultureTag);
        var question = state == Status.Grading ? Written : Exercise;
        var course = await CreateAsync(question);
        if (state is not null)
        {
            course.StartExam(Now);
            var session = course.Exam!;
            session.SetDraftAnswer(Question, state == Status.Grading ? "my written answer" : "1");
            if (state == Status.Grading) Assert.True(session.BeginAssessment());
            else if (state == Status.Submitted) session.Submit(_runtime.Grading, Now);
            await course.SaveExamAsync();
        }

        using var ui = new InteractionWindow(1320, 1550);
        var page = new MainPage { Runtime = _runtime, InitialTab = MainPage.TabPhase3 };
        ui.Mount(page);
        var blank = AppStrings.Get("phase3.export_exam");
        var key = AppStrings.Get("phase3.export_exam_key");
        ui.WaitFor(blank);
        Assert.Equal(state, page.ExamState?.Instance.Status);
        Assert.Equal(state == Status.Submitted, ui.Has(key));
        ui.Click(blank);
        var path = Path.Join(_directory.FullName, "paper.html");
        ui.WaitFor(AppStrings.Format("action.saved", path));
        var html = File.ReadAllText(path);
        Assert.Contains(question.Prompt, html, StringComparison.Ordinal);
        Assert.Contains(AppStrings.Get("exercise.kind." + question.Type), html, StringComparison.Ordinal);
        Assert.DoesNotContain(question.Solution, html, StringComparison.Ordinal);
        Assert.DoesNotContain("my written answer", html, StringComparison.Ordinal);
        if (state == Status.Submitted)
        {
            ui.Click(key);
            var answers = Path.Join(_directory.FullName, "answers.html");
            ui.WaitFor(AppStrings.Format("action.saved", answers));
            Assert.Contains("太阳 — " + question.Solution, File.ReadAllText(answers), StringComparison.Ordinal);
        }
        ui.Click(AppStrings.Get("phase3.export_md"));
        var handout = Path.Join(_directory.FullName, "paper.md");
        ui.WaitFor(AppStrings.Format("action.saved", handout));
        var md = File.ReadAllText(handout);
        Assert.Contains(AppStrings.Get("print.exercises"), md, StringComparison.Ordinal);
        Assert.Contains(AppStrings.Get("print.sources"), md, StringComparison.Ordinal);
        Assert.Contains(Quote, md, StringComparison.Ordinal);
        Assert.DoesNotContain(question.Solution, md, StringComparison.Ordinal);
        Assert.Equal(state, page.ExamState?.Instance.Status);
        if (state is null) Assert.Empty(Repo.ListExamIds(Course));
    }
}
