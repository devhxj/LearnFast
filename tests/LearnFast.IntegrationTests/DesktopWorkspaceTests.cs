using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Calendar;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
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
            await page.PrepareMaterialsAsync(text, [], "2027-02-29");
            Assert.Equal(MainPage.TabNewCourse, page.ActiveTabId);
            Assert.Null(page.IngestState);
            var targetDate = DateOnly.FromDateTime(DateTime.Now).AddDays(5);
            await page.PrepareMaterialsAsync(topicSeed ? text : null, topicSeed ? [] : [path],
                StudyDate.Write(targetDate), topicSeed ? 4 : null);
            Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
            var review = Assert.IsType<IngestReviewState>(page.IngestState);
            var source = Assert.Single(review.Sources);
            if (topicSeed) Assert.Contains("4/5", source.Pages[0].Text, StringComparison.Ordinal);
            Assert.DoesNotContain(StudyDate.Write(targetDate), source.Pages[0].Text, StringComparison.Ordinal);
            review.ReplaceText(source.SourceId, source.Pages[0].PageNumber, text + " 例如 150° 的参考角是 30°。");
            Assert.False(review.CanEnterPlanning());
            await page.RunCookAsync(false);
            Assert.Empty(runtime.CourseRepository.ListCourseIds());
            review.ConfirmAllEligiblePages();
            await page.RunCookAsync(false);
            Assert.True(page.ActiveTabId == MainPage.TabOutline, $"{page.ActiveTabId}: {page.CookState?.PauseReason}");
            Assert.Empty(runtime.CourseRepository.ListCourseIds());
            var pending = Assert.Single(await runtime.CourseRepository.ListPendingRunsAsync(ct));
            Assert.Equal(targetDate, pending.ExamDate);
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
            Assert.True(panel.IsTerminal);
            Assert.False(panel.CanResume);
            Assert.Equal(LearnFastDomainConstants.RunEndReasons.Completed, panel.EndReason);

            // 模拟排队的按钮回调和仍持有旧检查点的课程列表。两者都不能重启刚定稿的运行。
            var record = Path.Combine(Path.GetDirectoryName(events)!, "run.json");
            var beforeRun = await File.ReadAllTextAsync(record, ct);
            var beforeEvents = await File.ReadAllTextAsync(events, ct);
            await page.RunCookAsync(true);
            await page.RunCookAsync(false);
            await page.RestoreCookAsync(pending);
            Assert.Same(panel, page.CookState);
            Assert.Equal(MainPage.TabCookPanel, page.ActiveTabId);
            Assert.Equal(beforeRun, await File.ReadAllTextAsync(record, ct));
            Assert.Equal(beforeEvents, await File.ReadAllTextAsync(events, ct));
            await page.OpenCourseAsync(id);
            Assert.Equal(id, page.ActiveCourseId);
            Assert.NotNull(page.StudyState);
            Assert.NotNull(page.TodayPlan);
            var countdown = Assert.Single(page.TodayPlan.Exams);
            Assert.Equal(StudyDate.Write(targetDate), countdown.LocalDate);
            Assert.Equal(StudyDate.DaysUntilExam(countdown.LocalDate, StudyDate.Parse(page.TodayPlan.LocalDate)), countdown.DaysLeft);
            Assert.Equal(countdown.LocalDate, Assert.Single(page.CalendarEvents!, e => e.Kind == "exam").LocalDate);
            Assert.Equal(countdown.LocalDate, page.StudyState.Manifest.ExamDate);
            Assert.NotEmpty(page.StudyState.Manifest.Citations);
            Assert.All(page.StudyState.Manifest.Citations.Values, c => Assert.Equal(source.SourceKind, c.SourceKind));
            await page.AskTutorAsync("什么是参考角？");
            Assert.Equal(2, page.TutorState!.Messages.Count);
            Assert.False(page.TutorState.IsStreaming);
            await page.AskTutorAsync("再举个例子", side: true);
            Assert.Equal(2, page.TutorState.SideMessages.Count);
            var now = DateTimeOffset.UtcNow;
            var workspace = await CourseWorkspace.OpenAsync(runtime, id, now);
            Assert.Equal(2, workspace.Tutor.Messages.Count);
            Assert.Empty(workspace.Tutor.SideMessages);
            var scale = CourseScaleProfile.Compact;
            Assert.Equal(scale.Topics.Min, workspace.Topics.Count);
            Assert.All(workspace.Topics, t => Assert.Equal(scale.Exercises.Min, t.Exercises.Count));
            Assert.Equal(scale.Exercises.Min, workspace.Practice.Count);
            var card = workspace.Practice[0];
            workspace.RecordGrade(card.Exercise, card.Submit("invalid"), false, "practice", now);
            Assert.Equal(0, workspace.Progress.TotalAttempts);
            workspace.RecordGrade(card.Exercise, card.Submit("-1"), false, "practice", now);
            Assert.Single(workspace.Mistakes(now));
            await workspace.SaveStudyAsync(12);
            var before = workspace.Review.CurrentState;
            Assert.NotNull(before);
            await workspace.SaveReviewAsync(workspace.Review.RateCurrent(3, now)!);
            await workspace.SaveReviewAsync(workspace.Review.UndoLast(now)!);
            workspace.StartExam();
            var exam = Assert.IsType<ExamSessionState>(workspace.Exam);
            var question = exam.Instance.QuestionIds[0];
            var correct = exam.Exercises[question].Answer!.Value.GetRawText();
            exam.SetDraftAnswer(question, correct);
            exam.ToggleMark(question);
            exam.TickSeconds(4);
            await workspace.SaveExamAsync();

            var reopened = await CourseWorkspace.OpenAsync(runtime, id, now);
            Assert.Equal(1, reopened.Progress.TotalAttempts);
            Assert.Equal(12, reopened.Progress.DailyStudySeconds.Values.Sum());
            Assert.Equal(before, reopened.Review.Snapshot.Cards[before.CardId]);
            Assert.Equal(exam.Instance.RemainingSeconds, reopened.Exam!.Instance.RemainingSeconds);
            Assert.Contains(question, reopened.Exam.Instance.FlaggedQuestionIds);
            Assert.Equal(correct, reopened.Exam.Instance.DraftAnswers[question]);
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
