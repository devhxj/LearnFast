using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Cook;
using LearnFast.Core.Exercises;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using End = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.IntegrationTests;

public sealed partial class CookInterventionTests
{
    /// <summary>制造一次独立答案分歧，裁决和最终装配仍由真实运行器完成。</summary>
    private static async Task<(ExercisePayload Question, CookPanelState Panel)> DisputedAsync(DesktopAppRuntime app)
    {
        var request = await SeedAsync(app);
        var changed = false;
        var probe = new Probe(app)
        {
            AfterSubmit = session =>
            {
                if (changed || session.AnswerDraft is not { } answer) return;
                changed = true;
                session.RecordAnswerDraft(answer with { Answer = "-12345" });
            }
        };
        var result = await probe.Runner.RunAsync(request, Ct);
        Assert.Equal(End.Completed, result.EndReason);
        Assert.Equal(3, result.TopicsReady);
        var repo = app.CourseRepository;
        var path = Path.Join(repo.GetCourseDirectory("course"), "runs", request.RunId, "events.jsonl");
        var panel = new CookPanelState();
        panel.RegisterOutlineTopics(result.Outline!);
        panel.ReplayEventsJsonl(await File.ReadAllLinesAsync(path, Ct));
        var pending = Assert.Single(panel.PendingItems);
        Assert.Equal("needs_review", pending.Reason);
        var (manifest, topics) = await CourseWorkspace.ReadContentAsync(repo, "course");
        var all = topics.SelectMany(t => t.Exercises).ToArray();
        var question = Assert.Single(all, e => !ExerciseEligibility.CanPractice(e));
        Assert.True(ExerciseReview.IsCurrent(question));
        Assert.Equal((question.TopicId, question.Id), (pending.TopicId, pending.ExerciseId));
        Assert.Equal("needs_review", panel.Lanes.Single(l => l.TopicId == question.TopicId).ReviewStatus);
        var exam = ExamPlanner.Plan("exam", manifest, all, 3);
        Assert.DoesNotContain(question.Id, exam.Instance.QuestionIds);
        Assert.Equal(all.Length - 1, exam.Instance.QuestionIds.Count);
        return (question, panel);
    }

    [Theory]
    [InlineData(ReviewAction.Confirm)]
    [InlineData(ReviewAction.Correct)]
    [InlineData(ReviewAction.Delete)]
    [InlineData(ReviewAction.Recheck)]
    public async Task ResolutionRequiresPreviewAndDoubleConfirmationAndCanBeUndone(ReviewAction action)
    {
        using var runtime = Open();
        var (question, _) = await DisputedAsync(runtime);
        var service = runtime.CourseEdits;
        var repo = runtime.CourseRepository;
        var root = repo.GetCourseDirectory("course");
        var path = Path.Join(root, "topics", question.TopicId + ".json");
        var before = await File.ReadAllBytesAsync(path, Ct);
        var request = ExerciseResolution.For(question, action, "77", "新的解题过程");
        var plan = await service.CreateReviewPlanAsync("course", request, "检查题目", Ct);
        Assert.NotNull(plan);
        Assert.Equal("manual", plan.ApprovalMode);
        var item = Assert.Single(plan.Items);
        Assert.Equal(question.Id, item.ExerciseId);
        Assert.NotEmpty(item.DiffLines);
        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
        var approval = new HashSet<string> { item.ItemId };
        var once = await service.ApplyPlanAsync("course", plan.PlanId, approval, preview: plan, cancellationToken: Ct);
        Assert.Equal("awaiting_confirm", Assert.Single(once.Items).Status);
        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
        var applied = await service.ApplyPlanAsync("course", plan.PlanId, approval, true, preview: once, cancellationToken: Ct);
        Assert.Equal("applied", Assert.Single(applied.Items).Status);
        var topic = (await repo.LoadTopicAsync("course", question.TopicId, Ct))!;
        if (action == ReviewAction.Delete)
        {
            Assert.DoesNotContain(topic.Exercises, e => e.Id == question.Id);
            Assert.DoesNotContain(topic.Lessons, l => l.ExerciseIds.Contains(question.Id));
        }
        else
        {
            var current = Assert.Single(topic.Exercises, e => e.Id == question.Id);
            Assert.True(ExerciseEligibility.CanPractice(current));
            Assert.True(ExerciseReview.IsCurrent(current));
            Assert.Equal(question.Prompt, current.Prompt);
            Assert.Equal(question.Refs, current.Refs);
            Assert.Equal(action == ReviewAction.Correct ? "corrected" : "verified", current.Review.Status);
            Assert.Equal(action == ReviewAction.Correct ? "77" : question.Answer?.ToString(), current.Answer?.ToString());
            if (action == ReviewAction.Correct) Assert.Equal("新的解题过程", current.Solution);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => service.CreateReviewPlanAsync("course", request, "重复操作", Ct));
        var reviews = Directory.GetDirectories(Path.Join(root, "runs"), "review-*");
        if (action == ReviewAction.Recheck)
        {
            var directory = Assert.Single(reviews);
            var usagePath = Path.Join(directory, "usage.json");
            var usage = (await AtomicJsonStore.ReadAsync(usagePath, ContractsJsonContext.Default.CookUsageSummaryPayload, Ct)).Value!;
            Assert.Equal("reviewer", Assert.Single(usage.ByRole).Key);
            Assert.True(usage.TotalInputTokens > 0);
            Assert.False(File.Exists(Path.Join(directory, "events.jsonl")));
            Assert.Empty(await repo.ListPendingRunsAsync(Ct));
        }
        else Assert.Empty(reviews);
        var undo = await service.UndoPlanAsync("course", plan.PlanId, cancellationToken: Ct);
        Assert.True(undo.Succeeded, undo.Message);
        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
        Assert.Equal(3, runtime.HistoryReader.ListCommits(root).Count);
    }

    [Fact]
    public async Task OutdatedOrMalformedResolutionDoesNotCreateAnApplicablePlan()
    {
        using var app = Open();
        var (question, _) = await DisputedAsync(app);
        var service = app.CourseEdits;
        var request = ExerciseResolution.For(question, ReviewAction.Correct, "not a number");
        await Assert.ThrowsAsync<InvalidDataException>(() => service.CreateReviewPlanAsync("course", request, "无效答案", Ct));
        var stale = ExerciseResolution.For(question with { Prompt = "题面不同" }, ReviewAction.Delete);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.CreateReviewPlanAsync("course", stale, "过期题目", Ct));
        Assert.Empty(await service.ListPlansAsync("course", Ct));
    }

    [Fact]
    public async Task BlindReviewReceivesPublicGeometryPairKeysAndSamplesWithNoPrivateAnswers()
    {
        using var app = Open();
        var expected = new Dictionary<string, string>();
        var prompts = new Dictionary<string, string>();
        var probe = new Probe(app)
        {
            ReviewAnswer = request =>
            {
                if (!expected.TryGetValue(request.RunKey, out var response)) return null;
                prompts.Add(request.RunKey, request.UserPrompt);
                return new() { ExerciseId = request.RunKey["review:".Length..], Answer = response };
            },
            AfterSubmit = session =>
            {
                if (expected.Count > 0 || session.ExercisesDraft is not { } draft) return;
                var items = draft.Exercises.ToArray();
                items[0] = items[0] with
                {
                    Type = LearnFastDomainConstants.ExerciseTypes.DiagramLabeling, Prompt = "给两个部件命名", Options = null,
                    Primitives = [new("circle", [13, 24, 4], "private_id", "private_label"), new("line", [-5, 0, 3, 1], "part")],
                    LabelTargets = [new("part", "private_key"), new("private_id", "private_key_two")],
                    Answer = JsonElement.Parse("""{"private_id":"private_key_two","part":"private_key"}"""), Solution = "private_explanation"
                };
                items[1] = items[1] with
                {
                    Type = LearnFastDomainConstants.ExerciseTypes.CurvePrediction, Prompt = "预测第三个峰值", Options = null,
                    PredictionSamplePoints = [3, 7, 11], PredictionYRange = new(-1, 3),
                    Answer = JsonElement.Parse("[1.789,1.888,2.189]"), Solution = "private_explanation"
                };
                items[2] = items[2] with
                {
                    Type = LearnFastDomainConstants.ExerciseTypes.Matching, Prompt = "填写配对", Options = null,
                    Answer = JsonElement.Parse("""{"visible_key":"private_value"}"""), Solution = "private_explanation"
                };
                expected.Add("review:" + items[0].Id, "P2:private_key_two,P1:private_key");
                expected.Add("review:" + items[1].Id, "1.789,1.888,2.189");
                expected.Add("review:" + items[2].Id, "visible_key:private_value");
                session.RecordExercisesDraft(draft with { Exercises = items });
            }
        };
        var result = await probe.Runner.RunAsync(await SeedAsync(app), Ct);
        Assert.True(result.EndReason == End.Completed, result.PauseReason);
        Assert.Equal(3, prompts.Count);
        Assert.All(prompts.Values, prompt =>
        {
            Assert.DoesNotContain("private_", prompt);
            Assert.DoesNotContain("1.789", prompt);
        });
        Assert.Contains(prompts.Values, p => p.Contains("P2") && p.Contains("[13,24,4]"));
        Assert.Contains(prompts.Values, p => p.Contains("[3,7,11]") && p.Contains("[-1, 3]"));
        Assert.Contains(prompts.Values, p => p.Contains("visible_key"));
        Assert.DoesNotContain(probe.Requests, k => k.StartsWith("verdict:", StringComparison.Ordinal));
        var (_, topics) = await CourseWorkspace.ReadContentAsync(app.CourseRepository, "course");
        Assert.All(topics.SelectMany(t => t.Exercises), ex => Assert.Equal("verified", ex.Review.Status));
    }

    [Fact]
    public async Task OpenQuestionsUseTheirRubricAndAreNeverSentToTheBlindAnswerRole()
    {
        using var app = Open();
        string? openId = null;
        var probe = new Probe(app)
        {
            AfterSubmit = session =>
            {
                if (openId is not null || session.ExercisesDraft is not { } draft) return;
                var first = draft.Exercises[0];
                openId = first.Id;
                var essay = first with
                {
                    Type = LearnFastDomainConstants.ExerciseTypes.OpenEnded, Answer = null,
                    Prompt = "解释参考角和单位圆的关系。", RubricCriteria = [new("concept", "解释正确", 2)]
                };
                session.RecordExercisesDraft(draft with { Exercises = [essay, .. draft.Exercises.Skip(1)] });
            }
        };
        var result = await probe.Runner.RunAsync(await SeedAsync(app), Ct);
        Assert.Equal(End.Completed, result.EndReason);
        Assert.NotNull(openId);
        Assert.DoesNotContain($"review:{openId}", probe.Requests);
        var (_, topics) = await CourseWorkspace.ReadContentAsync(app.CourseRepository, "course");
        var open = Assert.Single(topics.SelectMany(t => t.Exercises), e => e.Id == openId);
        Assert.True(ExerciseReview.IsCurrent(open));
        Assert.Equal("rubric_validated", open.Review.Status);
        Assert.True(ExerciseEligibility.CanPractice(open));
        Assert.Equal(14, probe.Requests.Count(k => k.StartsWith("review:", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task RecheckStopsAtTheBudgetBoundaryAndDoesNotTouchTheTopic()
    {
        using var app = Open();
        var (question, _) = await DisputedAsync(app);
        var source = (await app.CourseRepository.LoadSourceAsync("course", "seed", Ct))!;
        var probe = new Probe(app);
        var request = new CookPipelineRequest
        {
            CourseId = "course", RunId = "recheck", Sources = [source], CapabilitiesProvider = app.BuildCapabilitySnapshot,
            Budget = new BudgetLedger(ModelPricing.Unknown, maxRunCost: 1)
        };
        var error = await Assert.ThrowsAsync<RecheckStoppedException>(() => probe.Runner.RecheckAsync(request, question, Ct));
        Assert.Equal(End.Paused, error.Reason);
        Assert.Empty(probe.Requests);
        Assert.Empty(await app.CourseEdits.ListPlansAsync("course", Ct));
        var saved = (await app.CourseRepository.LoadTopicAsync("course", question.TopicId, Ct))!;
        Assert.Equal(question.Review, saved.Exercises.Single(e => e.Id == question.Id).Review);
    }

    [Fact]
    public async Task AReadyTopicCannotBeOverwrittenUntilTheRunFinishes()
    {
        using var app = Open();
        var request = await SeedAsync(app);
        var fail = true;
        var first = new Probe(app, (submit, _) =>
        {
            if (!fail || submit != "submit_cards") return null;
            fail = false;
            return End.Timeout;
        });
        var result = await first.Runner.RunAsync(request, Ct);
        var ready = result.Checkpoint!.Record.ReadyTopicIds!.First();
        Assert.True(await app.CourseRepository.HasPendingWritingAsync("course", Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => app.CourseEdits.CreatePlanAsync("course", "保留课文", ready,
            requestedOperation: LearnFastDomainConstants.CourseEditOperations.DeleteExercise, cancellationToken: Ct));
        Assert.Equal(End.Completed, (await first.Runner.RunAsync(request, Ct)).EndReason);
        Assert.False(await app.CourseRepository.HasPendingWritingAsync("course", Ct));
        await app.CourseEdits.CreatePlanAsync("course", "已允许编辑", ready,
            requestedOperation: LearnFastDomainConstants.CourseEditOperations.DeleteExercise, cancellationToken: Ct);
        Assert.Single(await app.CourseEdits.ListPlansAsync("course", Ct));
    }

    [Fact]
    public async Task ReviewEditorCanCorrectPreviewApplyAndUndoAfterRestart()
    {
        ExercisePayload question;
        using (var runtime = Open()) (question, _) = await DisputedAsync(runtime);
        using var app = Open();
        var page = new MainPage { Runtime = app, InitialTab = MainPage.TabCourseEdit };
        await page.OpenCourseAsync("course", MainPage.TabCourseEdit, question.TopicId);
        using var lang = AppStrings.PushScopedCulture("zh-Hans");
        using var ui = new InteractionWindow(1380, 1450);
        ui.Mount(page);
        ui.WaitFor(question.Prompt);
        ui.Click(AppStrings.Get("edit.review_correct"));
        ui.Type(AppStrings.Get("edit.review_answer"), "77");
        ui.Type(AppStrings.Get("edit.review_solution"), "新的解析");
        ui.Click(AppStrings.Get("edit.review_preview"));
        ui.WaitFor(AppStrings.Get("edit.btn_apply"));
        var preview = Assert.Single(page.EditPlans!);
        var proposed = JsonSerializer.Deserialize(Assert.Single(preview.Items).ProposedText!, ContractsJsonContext.Default.TopicFilePayload)!;
        var edited = Assert.Single(proposed.Exercises, e => e.Id == question.Id);
        Assert.Equal("新的解析", edited.Solution);
        Assert.Equal(77, edited.Answer!.Value.GetInt32());
        ui.Click(AppStrings.Get("edit.btn_apply"));
        ui.WaitFor(AppStrings.Get("edit.btn_apply_double"));
        ui.Click(AppStrings.Get("edit.btn_apply_double"));
        ui.WaitFor(AppStrings.Get("edit.btn_undo"));
        Assert.False(ui.Has(AppStrings.Get("edit.review_confirm")));
        ui.Click(AppStrings.Get("edit.btn_undo"));
        ui.WaitFor(AppStrings.Get("edit.review_confirm"));
        Assert.Equal(LearnFastDomainConstants.CourseEditPlanStatuses.Undone, Assert.Single(page.EditPlans!).Status);
    }
}
