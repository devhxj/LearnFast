using System.Collections.Concurrent;
using System.Text.Json;
using LearnFast.Agent.Runners;
using LearnFast.App.Composition;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using End = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;
using Topic = LearnFast.Contracts.LearnFastDomainConstants.TopicStatuses;

namespace LearnFast.IntegrationTests;

/// <summary>仅拦截指定单元的模型结果。其余提交、盲审、持久化、审阅和恢复均走产品流程。</summary>
public sealed partial class CookInterventionTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("lf-intervention-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private DesktopAppRuntime Open() => new(Path.Combine(_dir.FullName, "cfg"), Path.Combine(_dir.FullName, "data"),
        new InMemoryMasterKeyProvider(), useFakeAi: true);
    public void Dispose() => CookPipelineG7Tests.DeleteDirectoryForce(_dir);

    private static async Task<CookPipelineRequest> SeedAsync(DesktopAppRuntime runtime, int concurrency = 1)
    {
        var source = await runtime.Ingest.CreateTopicSeedAsync("course", "seed", "三角函数", "参考角为终边与横轴的锐夹角。", cancellationToken: Ct);
        return new()
        {
            CourseId = "course", RunId = "run", Sources = [source], OutlineApproved = true,
            MaxWriteConcurrency = concurrency, CapabilitiesProvider = runtime.BuildCapabilitySnapshot
        };
    }

    private sealed class Probe(DesktopAppRuntime runtime, Func<string, string?, string?>? intercept = null) : ICookDraftExecutor
    {
        public Action<ICookDraftSession>? AfterSubmit { get; init; }
        public Func<CookRoleRequest, CookDraftAnswerPayload?>? ReviewAnswer { get; init; }
        public readonly ConcurrentQueue<string> Requests = new();
        public CookOrchestrator Runner => new(runtime.CourseRepository, runtime.RetrievalService, this, runtime.Grading,
            runtime.GitHistory, runtime.EventBus, runtime.Validator, runtime.Ingest);

        public async Task<AgentRunOutcome> ExecuteRoleAsync(CookRoleRequest request, string submit, ICookDraftSession session,
            CookReadOnlyToolCallbacks callbacks, Action<CookAgentEventPayload>? onEvent, CancellationToken ct)
        {
            Requests.Enqueue(request.RunKey);
            if (submit == "submit_answer" && ReviewAnswer?.Invoke(request) is { } answer)
            {
                session.RecordAnswerDraft(answer);
                return new AgentRunOutcome { RunId = request.RunId, RunKey = request.RunKey, EndReason = End.Completed };
            }
            if (intercept?.Invoke(submit, session.ExpectedTopicId) is { } reason)
                return new AgentRunOutcome
                {
                    RunId = request.RunId, RunKey = request.RunKey, EndReason = reason,
                    ErrorMessage = "PRIVATE_REPLY", InputTokens = 12, OutputTokens = 3
                };
            var outcome = await new CookPipelineRoleRunner(() => new ScriptedCookFakeChatClient(), runtime.Validator)
                .ExecuteRoleAsync(request, submit, session, callbacks, onEvent, ct);
            AfterSubmit?.Invoke(session);
            return outcome;
        }
    }

    [Theory]
    [InlineData("submit_lesson", End.MaxIterations, 1)]
    [InlineData("submit_exercises", End.Timeout, 4)]
    [InlineData("submit_cards", End.MaxIterations, 3)]
    [InlineData("submit_answer", End.Timeout, 1)]
    public async Task UnitLimitKeepsOtherTopicsLearnableAndOnlyRetriesMissingWork(string tool, string reason, int concurrency)
    {
        using var runtime = Open();
        var request = await SeedAsync(runtime, concurrency);
        var repo = runtime.CourseRepository;
        var directory = repo.GetCourseDirectory(request.CourseId);
        var runDirectory = Path.Join(directory, "runs", request.RunId);
        string? blocked = null;
        var first = new Probe(runtime, (submit, topic) => submit == tool && Interlocked.CompareExchange(ref blocked, topic, null) is null ? reason : null);
        var result = await first.Runner.RunAsync(request, Ct);
        Assert.Equal(reason, result.EndReason);
        Assert.Equal(3, result.TotalTopics);
        Assert.Equal(2, result.TopicsReady);
        var saved = Assert.Single(await repo.ListPendingRunsAsync(Ct));
        Assert.True(saved.OutlineApproved);
        var failed = Assert.Single(saved.UnitStatuses, p => p.Value == "failed").Key;
        var issue = Assert.Single(saved.UnitIssues);
        Assert.Equal((blocked, failed, reason), (issue.TopicId, issue.UnitId, issue.Reason));
        Assert.Equal(2, saved.ReadyTopicIds!.Count);
        var manifest = (await repo.LoadManifestAsync(request.CourseId, Ct))!;
        Assert.Equal(blocked, Assert.Single(manifest.Topics, t => t.Status == Topic.NeedsReview).Id);
        Assert.Null(await repo.LoadTopicAsync(request.CourseId, blocked!, Ct));
        Assert.Empty(runtime.HistoryReader.ListCommits(directory));
        foreach (var topic in manifest.Topics.Where(t => t.Status == Topic.Ready))
            Assert.NotEmpty((await repo.LoadTopicAsync(request.CourseId, topic.Id, Ct))!.Lessons);
        Assert.DoesNotContain("PRIVATE_REPLY", await File.ReadAllTextAsync(Path.Join(runDirectory, "run.json"), Ct));

        var retry = new Probe(runtime);
        var finished = await retry.Runner.RunAsync(request, Ct);
        Assert.Equal(End.Completed, finished.EndReason);
        Assert.Equal(3, finished.TopicsReady);
        Assert.Equal(failed, retry.Requests.First());
        if (tool == "submit_exercises")
            Assert.All(retry.Requests.Skip(1), key => Assert.StartsWith("review:", key));
        else Assert.Single(retry.Requests);
        Assert.Single(runtime.HistoryReader.ListCommits(directory));
        Assert.Empty(await repo.ListPendingRunsAsync(Ct));
        var lines = await File.ReadAllLinesAsync(Path.Join(runDirectory, "events.jsonl"), Ct);
        Assert.Equal(Enumerable.Range(1, lines.Length).Select(n => (long)n),
            lines.Select(l => JsonSerializer.Deserialize(l, ContractsJsonContext.Default.CookEventLogEntryPayload)!.Sequence));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RestartShowsProgressAndCanRetryOrAmendTheOutlineBeforePublishing(bool remove)
    {
        string? blocked = null;
        using (var runtime = Open())
        {
            var first = new Probe(runtime, (submit, topic) => submit == "submit_lesson" && (blocked ??= topic) == topic ? End.Timeout : null);
            Assert.Equal(End.Timeout, (await first.Runner.RunAsync(await SeedAsync(runtime), Ct)).EndReason);
        }
        using var app = Open();
        var repo = app.CourseRepository;
        var saved = Assert.Single(await repo.ListPendingRunsAsync(Ct));
        var dir = Path.Join(repo.GetCourseDirectory(saved.CourseId), "runs", saved.RunId);
        var log = Path.Join(dir, "events.jsonl");
        var before = await File.ReadAllTextAsync(log, Ct);
        var summary = (await AtomicJsonStore.ReadAsync(Path.Join(dir, "usage.json"), ContractsJsonContext.Default.CookUsageSummaryPayload, Ct)).Value!;
        using (var lang = AppStrings.PushScopedCulture("zh-Hans"))
        using (var ui = new InteractionWindow(1440, 1024))
        {
            var page = new MainPage { Runtime = app, InitialTab = MainPage.TabCourses };
            ui.Mount(page);
            var resume = $"{AppStrings.Get("cook.resume")} · {saved.ApprovedOutline!.CourseTitle}";
            ui.WaitFor(resume);
            ui.Click(resume);
            ui.WaitFor(AppStrings.Get("cook.retry_units"));
            Assert.Equal(MainPage.TabCookPanel, page.ActiveTabId);
            var panel = page.CookState!;
            Assert.Equal(End.Timeout, panel.EndReason);
            Assert.Equal(2, panel.ReadyTopicCount);
            Assert.Equal(blocked, Assert.Single(panel.PendingItems).TopicId);
            Assert.Equal(summary.TotalInputTokens, panel.TotalInputTokens);
            Assert.Equal(summary.TotalOutputTokens, panel.TotalOutputTokens);
            Assert.True(panel.TotalInputTokens > 0);
            Assert.Null(panel.KnownCostSpent);
            Assert.True(ui.Has(AppStrings.Get("cook.learn_now")));
            Assert.True(ui.Has(AppStrings.Get("cook.lane_cards")));
            Assert.Equal(before, File.ReadAllText(log));
            if (remove)
            {
                ui.Click(AppStrings.Get("cook.remove_from_outline"));
                ui.WaitFor(AppStrings.Get("outline.start_cook"));
                Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
                Assert.DoesNotContain(page.OutlineEditor!.Draft.Topics, t => t.Id == blocked || t.PrereqTopicIds.Contains(blocked!));
                Assert.Equal(before, File.ReadAllText(log));
                ui.Click(AppStrings.Get("outline.start_cook"));
            }
            else ui.Click(AppStrings.Get("cook.retry_units"));
            ui.WaitFor(AppStrings.Get("cook.finished"));
            Assert.Empty(panel.PendingItems);
        }
        Assert.Empty(await repo.ListPendingRunsAsync(Ct));
        var manifest = (await repo.LoadManifestAsync(saved.CourseId, Ct))!;
        Assert.Equal(remove ? 2 : 3, manifest.Topics.Count);
        Assert.All(manifest.Topics, t => Assert.Equal(Topic.Ready, t.Status));
    }

    [Fact]
    public async Task AssemblyFailureInvalidatesOnlyTheOwnerOfTheBrokenLink()
    {
        using var runtime = Open();
        var request = await SeedAsync(runtime);
        var changed = false;
        var probe = new Probe(runtime)
        {
            AfterSubmit = session =>
            {
                if (changed || session.LessonDraft is not { } draft) return;
                changed = true;
                session.RecordLessonDraft(draft with { Lessons = draft.Lessons.Select(l => l with { ExerciseIds = ["absent"] }).ToList() });
            }
        };
        var result = await probe.Runner.RunAsync(request, Ct);
        Assert.Equal(End.Failed, result.EndReason);
        Assert.Equal(2, result.TopicsReady);
        var issue = Assert.Single(result.Checkpoint!.Record.UnitIssues);
        Assert.Equal("lesson", issue.Kind);
        var retry = new Probe(runtime);
        Assert.Equal(End.Completed, (await retry.Runner.RunAsync(request, Ct)).EndReason);
        Assert.Equal(issue.UnitId, Assert.Single(retry.Requests));
    }

    [Fact]
    public async Task PausingBeforeApprovalRetainsLastDraftAndScale()
    {
        using var runtime = Open();
        var request = await SeedAsync(runtime);
        var probe = new Probe(runtime);
        var plan = await probe.Runner.RunAsync(request with { OutlineApproved = false }, Ct);
        var outline = plan.Outline!;
        var draft = await plan.Checkpoint!.SaveOutlineEditsAsync(runtime.CourseRepository,
            new(plan.OutlineRevision!, "未提交的课程名", outline.Topics, false, request.ScaleTier), Ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        stop.Cancel();
        var pause = await probe.Runner.RunAsync(request with
        {
            ExpectedRunHash = draft.ContentHash, PauseOnCancellation = () => true, ScaleTier = "standard"
        }, stop.Token);
        Assert.Equal(End.Paused, pause.EndReason);
        var saved = Assert.Single(await runtime.CourseRepository.ListPendingRunsAsync(Ct));
        Assert.Equal("未提交的课程名", saved.OutlineEdits?.CourseTitle);
        Assert.Equal(request.ScaleTier, saved.ScaleTier);
        Assert.False(saved.OutlineApproved);
        Assert.Single(probe.Requests);
    }

    [Fact]
    public void RemainingBudgetIncludesPriorRunsAndNeverPricesUnknownCallsAsFree()
    {
        var ledger = new BudgetLedger(new(2, 8, 1), 500_000, 0.4m, 1m, 0.25m);
        ledger.RecordCall(100_000, 10_000, 80_000);
        var figures = ledger.ReadTotals();
        Assert.Equal(0.20m, figures.Cost);
        Assert.Equal(390_000, figures.RemainingTokens);
        Assert.Equal(0.20m, figures.RemainingCost);
        Assert.Equal(0.55m, figures.RemainingDailyCost);
        ledger.RecordCall(400_000, 1);
        figures = ledger.ReadTotals();
        Assert.Equal(0, figures.RemainingTokens);
        Assert.Equal(0m, figures.RemainingCost);
        Assert.Equal(0m, figures.RemainingDailyCost);
        var unpriced = new BudgetLedger(ModelPricing.Unknown, null, 1, 2).ReadTotals();
        Assert.Null(unpriced.RemainingCost);
        Assert.Null(unpriced.RemainingDailyCost);
        Assert.Equal(2m, unpriced.DailyLimit);
    }

    [Fact]
    public async Task GlobalStopTakesPrecedenceOverAnEarlierUnitLimit()
    {
        using var runtime = Open();
        var request = await SeedAsync(runtime);
        var count = 0;
        var probe = new Probe(runtime, (submit, _) => submit == "submit_outline" ? null : ++count == 1 ? End.Timeout : End.Failed);
        var result = await probe.Runner.RunAsync(request, Ct);
        Assert.Equal(End.Failed, result.EndReason);
        Assert.Equal(2, count);
        Assert.Equal(2, result.Checkpoint!.Record.UnitIssues.Count);
        Assert.Equal(0, result.TopicsReady);
        Assert.Null(result.PauseReason);
        Assert.Equal(End.Completed, (await new Probe(runtime).Runner.RunAsync(request, Ct)).EndReason);
    }
}
