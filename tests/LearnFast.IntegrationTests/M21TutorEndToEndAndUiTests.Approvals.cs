using LearnFast.Agent.Runners;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Calendar;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Grading;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Editing;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Tutor;
using Microsoft.Extensions.AI;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed partial class M21TutorEndToEndAndUiTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QuizAttemptsAreEphemeralAndApprovalCanBeUndone(bool tools)
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-quiz-");
        try
        {
            var (repo, retrieval, memory, conversations, manifest, _) = await SeedCourseAndIndexAsync(dir.FullName, ct);
            var grading = new GradingEngine();
            var edits = new CourseEditService(repo, grading);
            var tutor = new TutorService(repo, retrieval, memory, conversations,
                new TutorRoleRunner(() => new ScriptedTutorFakeChatClient(tools), grading), grading,
                () => new CapabilityProfile { SupportsTools = tools, ContextWindowTokens = 8192 }, edits: edits);
            var state = new TutorPageState { CourseId = manifest.Id };
            var request = new TutorTurnRequestPayload
            {
                ConversationId = state.ConversationId, CourseId = state.CourseId, ActiveTopicId = "t01",
                UserPrompt = "Try a question", RequestExercise = true
            };
            var path = Path.Combine(repo.GetCourseDirectory(manifest.Id), "topics", "t01.json");
            var original = await File.ReadAllBytesAsync(path, ct);
            var first = await tutor.SendTurnAsync(request, BaseNow, ct);
            var question = Assert.IsType<ExercisePayload>(first.ProposedExercise);
            Assert.All(question.Refs, id => Assert.Contains(first.Citations, c => c.CitationId == id));
            state.ApplyTurnResult(request.UserPrompt, first, BaseNow);
            var card = state.PracticeFor(state.Messages[^1]);
            Assert.Equal(1, card.Submit(question.Answer!.Value.GetString()!).Score);
            var second = await tutor.SendTurnAsync(request, BaseNow, ct);
            state.ApplyTurnResult(request.UserPrompt, second, BaseNow);
            Assert.NotNull(second.ProposedExercise);
            Assert.NotEqual(question.Id, second.ProposedExercise.Id);
            Assert.NotEqual(question.Prompt, second.ProposedExercise.Prompt);
            Assert.NotSame(card, state.PracticeFor(state.Messages[^1]));
            Assert.Equal(original, await File.ReadAllBytesAsync(path, ct));
            var progress = await repo.LoadProgressAsync(manifest.Id, ct);
            Assert.Empty(progress.MistakeBook);
            Assert.Equal(0, progress.TotalAttempts);
            var denied = Assert.Single(first.PendingApprovals);
            Assert.True((await tutor.ResolveApprovalAsync(denied.ApprovalId, false, false, BaseNow, ct)).Succeeded);
            Assert.Empty(await edits.ListPlansAsync(manifest.Id, ct));
            var accepted = Assert.Single(second.PendingApprovals);
            Assert.True((await tutor.ResolveApprovalAsync(accepted.ApprovalId, true, false, BaseNow, ct)).Succeeded);
            Assert.False((await tutor.ResolveApprovalAsync(accepted.ApprovalId, true, true, BaseNow, ct)).Succeeded);
            Assert.Contains((await repo.LoadTopicAsync(manifest.Id, "t01", ct))!.Exercises, e => e.Id == second.ProposedExercise.Id);
            var plan = Assert.Single(await edits.ListPlansAsync(manifest.Id, ct));
            Assert.True((await edits.UndoPlanAsync(manifest.Id, plan.PlanId, BaseNow, ct)).Succeeded);
            Assert.Equal(original, await File.ReadAllBytesAsync(path, ct));
            var restored = new TutorPageState { CourseId = manifest.Id };
            restored.LoadConversations(await conversations.ListAsync(manifest.Id, ct));
            Assert.Equal(4, restored.Messages.Count);
            Assert.NotNull(restored.LatestProposedExercise);
            Assert.Empty(restored.Approvals);
            Assert.All(restored.Messages, message => Assert.Empty(message.PendingApprovals));
        }
        finally { DeleteDirectoryForce(dir.FullName); }
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("en")]
    public void LocalChangesNeverReplaceOrSendTheChatDraft(string locale)
    {
        using var culture = AppStrings.PushScopedCulture(locale);
        var state = new TutorPageState { DraftInput = "original", ActiveTopicId = "area" };
        string? sent = null;
        TutorChangeRequest? request = null;
        using var window = new InteractionWindow(420, 1200);
        window.Mount(new TutorView
        {
            State = state, Palette = ThemePalette.WarmPaper, Layout = window.Layout,
            OnSendPrompt = text => sent = text, OnRequestExercise = text => sent = text,
            OnRequestChange = change => request = change
        });
        var local = AppStrings.Get("tutor.local_input");
        var actions = AppStrings.Get("tutor.actions");
        window.Click(actions);
        Assert.False(window.Has(AppStrings.Get("tutor.send_sample")));
        Assert.False(window.Has(AppStrings.Get("tutor.quiz")));
        window.Type(local, "private");
        Assert.Equal("private", state.LocalChangeDraft);
        window.Click(actions);
        Assert.Null(state.LocalChangeDraft);
        window.Click(actions);
        window.Type(local, "2027-02-15");
        window.Click(AppStrings.Get("edit.op_update_manifest"));
        Assert.Equal(new TutorChangeRequest.Exam(new DateOnly(2027, 2, 15)), request);
        window.Click(actions);
        window.Type(local, "new note");
        window.Click(AppStrings.Get("tutor.layer_" + LearnFastDomainConstants.MemoryLayers.CourseNote));
        var note = Assert.IsType<TutorChangeRequest.Memory>(request);
        Assert.Equal("area", note.TopicId);
        Assert.Equal("new note", note.Content);
        Assert.Null(sent);
        Assert.Null(state.LocalChangeDraft);
        Assert.Equal("original", state.DraftInput);
        window.Click(AppStrings.Get("tutor.send_sample"));
        Assert.Equal("original", sent);
    }

    [Fact]
    public async Task PageApprovalsRefreshThePlanAndTopicWithoutReplacingTheActiveConversation()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-inline-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Join(dir.FullName, "cfg"), dir.FullName,
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var course = await runtime.OpenSampleCourseAsync(ct);
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabTutor };
            await page.OpenCourseAsync(course.Id, MainPage.TabTutor);
            var state = Assert.IsType<TutorPageState>(page.TutorState);
            var study = Assert.IsType<StudyPageState>(page.StudyState);
            var count = study.Topic.Exercises.Count;
            await page.AskTutorAsync("quiz", requestExercise: true);
            var proposal = Assert.Single(state.Approvals);
            var practice = state.PracticeFor(state.Messages[^1]);
            practice.InputText = "未交答案";
            state.DraftInput = "保留这条追问";
            await page.ResolveApprovalAsync(proposal.ApprovalId, true);
            Assert.Same(study, page.StudyState);
            Assert.Same(state, page.TutorState);
            Assert.Equal(count + 1, study.Topic.Exercises.Count);
            Assert.Equal(MainPage.TabTutor, page.ActiveTabId);
            Assert.Equal("未交答案", state.PracticeFor(state.Messages[^1]).InputText);
            Assert.Equal("保留这条追问", state.DraftInput);
            Assert.Single(page.EditPlans!);
            var examDate = DateOnly.FromDateTime(DateTime.Now).AddDays(17);
            var newDate = StudyDate.Write(examDate);
            state.DraftInput = newDate;
            await page.RequestTutorChangeAsync(new TutorChangeRequest.Exam(examDate));
            var goal = state.Approvals[^1];
            Assert.True(goal.RequiresDoubleConfirm);
            await page.ResolveApprovalAsync(goal.ApprovalId, true);
            Assert.NotEqual(newDate, study.Manifest.ExamDate);
            var session = Assert.Single(state.Conversations);
            state.SelectConversation(null);
            state.DraftInput = "另一个草稿";
            state.SelectConversation(session);
            Assert.Null(state.ConfirmingApproval);
            await page.ResolveApprovalAsync(goal.ApprovalId, true);
            Assert.NotEqual(newDate, study.Manifest.ExamDate);
            await page.ResolveApprovalAsync(goal.ApprovalId, true);
            Assert.Equal(newDate, study.Manifest.ExamDate);
            Assert.Equal(newDate, Assert.Single(page.TodayPlan!.Exams).LocalDate);
            Assert.Equal(newDate, Assert.Single(page.CalendarEvents!, e => e.Kind == "exam").LocalDate);
            Assert.Equal(2, page.EditPlans!.Count);
            Assert.NotEmpty(page.CommitHistory!);
            var dateChange = page.EditPlans.Single(p => p.Items[0].Operation == LearnFastDomainConstants.CourseEditOperations.UpdateManifest);
            Assert.True((await runtime.CourseEdits.UndoPlanAsync(course.Id, dateChange.PlanId, cancellationToken: ct)).Succeeded);
            Assert.Equal(course.ExamDate, (await runtime.CourseRepository.LoadManifestAsync(course.Id, ct))!.ExamDate);
            state.SelectConversation(state.Conversations.Single(c => c.Messages.Count == 0));
            Assert.Equal("另一个草稿", state.DraftInput);
            Assert.Empty(state.Approvals);
            await page.RequestTutorChangeAsync(new TutorChangeRequest.Memory(LearnFastDomainConstants.MemoryLayers.CourseNote, "密码 123456"));
            var memory = Assert.Single(state.Approvals);
            Assert.True(memory.RequiresDoubleConfirm);
            await page.ResolveApprovalAsync(memory.ApprovalId, false);
            Assert.Equal(LearnFastDomainConstants.ApprovalStatuses.Rejected, state.Approvals[0].Status);
            Assert.Empty((await runtime.MemoryStore.LoadAsync(ct)).Store.Entries);
            Assert.Single(await runtime.TutorConversations.ListAsync(course.Id, ct));
        }
        finally { DeleteDirectoryForce(dir.FullName); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task IncompleteStructuredMessagesDoNotExposeAnswersOrIssueApprovals(bool tools)
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-structured-");
        try
        {
            var (repo, retrieval, memory, conversations, manifest, _) = await SeedCourseAndIndexAsync(dir.FullName, ct);
            var grading = new GradingEngine();
            var truncated = FakeChatTurn.Text("""{"reply_text":"试一试","exercise_proposal":{"answer":"private_answer",""")
                with { FinishReason = ChatFinishReason.Length };
            var tutor = new TutorService(repo, retrieval, memory, conversations,
                new TutorRoleRunner(() => new FakeChatClient([truncated]), grading), grading,
                () => new CapabilityProfile { SupportsTools = tools, ContextWindowTokens = 8192 });
            var visible = new List<string>();
            var turn = await tutor.SendTurnAsync(new TutorTurnRequestPayload
            {
                ConversationId = "incomplete", CourseId = manifest.Id, UserPrompt = "quiz", RequestExercise = true
            }, BaseNow, ct, visible.Add);
            Assert.NotEqual(LearnFastDomainConstants.RunEndReasons.Completed, turn.EndReason);
            Assert.Empty(turn.PendingApprovals);
            Assert.DoesNotContain("private_answer", string.Concat(visible) + turn.ReplyText, StringComparison.Ordinal);
            Assert.DoesNotContain("private_answer", (await conversations.LoadAsync(manifest.Id, "incomplete", ct))!.Messages[^1].Text, StringComparison.Ordinal);
        }
        finally { DeleteDirectoryForce(dir.FullName); }
    }
}
