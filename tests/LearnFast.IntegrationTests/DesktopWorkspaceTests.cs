using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Grading;
using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>从桌面组合根和真实页面动作进入，不向页面预先注入课程、题库或考试状态。</summary>
public sealed class DesktopWorkspaceTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FromSourceThroughApprovalStudyTutorReviewAndExam(bool topicSeed)
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-workspace-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "cfg"), Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabNewCourse };
            const string text = "三角函数中的参考角为终边与 x 轴所夹的锐角。";
            var path = Path.Combine(dir.FullName, "lecture.srt");
            await File.WriteAllTextAsync(path, $"1\n00:00:00,000 --> 00:00:05,000\n{text}\n", ct);
            await page.PrepareMaterialsAsync(topicSeed ? text : null, topicSeed ? [] : [path]);
            Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
            var review = Assert.IsType<IngestReviewState>(page.IngestState);
            var source = Assert.Single(review.Sources);
            review.ReplaceText(source.SourceId, source.Pages[0].PageNumber, text + " 例如 150° 的参考角是 30°。");
            Assert.False(review.CanEnterPlanning());
            await page.RunCookAsync(false);
            Assert.Empty(runtime.CourseRepository.ListCourseIds());
            review.ConfirmAllEligiblePages();
            await page.RunCookAsync(false);
            Assert.True(page.ActiveTabId == MainPage.TabOutline, $"{page.ActiveTabId}: {page.CookState?.PauseReason}");
            Assert.Empty(runtime.CourseRepository.ListCourseIds());
            var pending = Assert.Single(await runtime.CourseRepository.ListPendingRunsAsync(ct));
            page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabCourses };
            await page.RestoreCookAsync(pending);
            Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
            await page.RunCookAsync(true);
            Assert.Empty(await runtime.CourseRepository.ListPendingRunsAsync(ct));
            var panel = Assert.IsType<CookPanelState>(page.CookState);
            Assert.False(panel.IsPaused, panel.PauseReason);
            Assert.True(panel.ReadyTopicCount > 0);
            var id = Assert.Single(runtime.CourseRepository.ListCourseIds());
            var events = Path.Combine(runtime.CourseRepository.GetCourseDirectory(id), "runs", panel.RunId, "events.jsonl");
            var seq = File.ReadLines(events).Select(line => JsonSerializer.Deserialize(line, ContractsJsonContext.Default.CookEventLogEntryPayload)!.Sequence).ToArray();
            Assert.NotEmpty(seq);
            Assert.Equal(Enumerable.Range(1, seq.Length).Select(i => (long)i), seq);
            await page.OpenCourseAsync(id);
            Assert.Equal(id, page.ActiveCourseId);
            Assert.NotNull(page.StudyState);
            Assert.NotNull(page.TodayPlan);
            await page.AskTutorAsync("什么是参考角？");
            Assert.Equal(2, page.TutorState!.Messages.Count);
            Assert.False(page.TutorState.IsStreaming);
            await page.AskTutorAsync("再举个例子", side: true);
            Assert.Equal(2, page.TutorState.SideMessages.Count);
            var now = DateTimeOffset.UtcNow;
            var workspace = await CourseWorkspace.OpenAsync(runtime, id, now);
            Assert.Equal(2, workspace.Tutor.Messages.Count);
            Assert.Empty(workspace.Tutor.SideMessages);
            var card = Assert.Single(workspace.Practice);
            workspace.RecordGrade(card.Exercise, card.Submit("invalid"), false, "practice", now);
            Assert.Equal(0, workspace.Progress.TotalAttempts);
            workspace.RecordGrade(card.Exercise, card.Submit("25"), false, "practice", now);
            Assert.Single(workspace.Mistakes(now));
            await workspace.SaveStudyAsync(12);
            var before = workspace.Review.CurrentState;
            Assert.NotNull(before);
            await workspace.SaveReviewAsync(workspace.Review.RateCurrent(3, now)!);
            await workspace.SaveReviewAsync(workspace.Review.UndoLast(now)!);
            workspace.StartExam();
            var exam = Assert.IsType<ExamSessionState>(workspace.Exam);
            var question = exam.Instance.QuestionIds[0];
            exam.SetDraftAnswer(question, "30");
            exam.ToggleMark(question);
            exam.TickSeconds(4);
            await workspace.SaveExamAsync();

            var reopened = await CourseWorkspace.OpenAsync(runtime, id, now);
            Assert.Equal(1, reopened.Progress.TotalAttempts);
            Assert.Equal(12, reopened.Progress.DailyStudySeconds.Values.Sum());
            Assert.Equal(before, reopened.Review.Snapshot.Cards[before.CardId]);
            Assert.Equal(exam.Instance.RemainingSeconds, reopened.Exam!.Instance.RemainingSeconds);
            Assert.Contains(question, reopened.Exam.Instance.FlaggedQuestionIds);
            Assert.Equal("30", reopened.Exam.Instance.DraftAnswers[question]);
            Assert.True(reopened.Exam.Submit(runtime.Grading).TotalScore > 0);
            await reopened.SaveExamAsync();
            Assert.NotNull((await CourseWorkspace.OpenAsync(runtime, id, now)).Exam!.Report);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public async Task OpeningSamplePreservesEditsAndRebuildsLibrary()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-library-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "cfg"), Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var sample = await runtime.OpenSampleCourseAsync(TestContext.Current.CancellationToken);
            await runtime.CourseRepository.SaveManifestAsync(sample with { Title = "已编辑" }, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("已编辑", (await runtime.OpenSampleCourseAsync(TestContext.Current.CancellationToken)).Title);
            Assert.True(runtime.Onboarding.SampleCourseCopied);
            Assert.Equal(sample.Id, Assert.Single(runtime.CourseRepository.ListCourseIds()));
            Assert.NotEmpty(await runtime.RetrievalService.SearchAsync(sample.Id, "参考角", cancellationToken: TestContext.Current.CancellationToken));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Theory]
    [InlineData("A", "2")]
    [InlineData("B, C", "0,1")]
    [InlineData("0，2", "2,1")]
    [InlineData("D", "D")]
    public void BlindReviewRestoresOriginalOptionNumbers(string input, string expected)
    {
        Assert.Equal(expected, GradingEngine.RestoreChoiceOrder(input, [2, 0, 1]));
        Assert.Equal(input, GradingEngine.RestoreChoiceOrder(input, []));
    }
}
