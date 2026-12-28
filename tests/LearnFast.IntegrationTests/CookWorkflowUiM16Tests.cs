using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.Agent.Runners;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Cook;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using Xunit;
using Channels = LearnFast.Contracts.LearnFastDomainConstants.EventChannels;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;
using Stages = LearnFast.Contracts.LearnFastDomainConstants.CookStages;

namespace LearnFast.IntegrationTests;

public sealed class CookWorkflowUiM16Tests
{
    [Fact]
    public void IngestReviewStateEnforcesConfirmGateEditsAndLowConfidenceFlagging()
    {
        var source = new SourceManifestPayload
        {
            SourceId = "s01",
            Title = "白板笔记",
            SourceKind = LearnFastDomainConstants.SourceKinds.Image,
            RawSha256 = "sha256:raw1",
            Pages =
            [
                new SourcePagePayload
                {
                    PageNumber = 1,
                    Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck,
                    Lines =
                    [
                        new OcrLinePayload("清晰标题", [0.1, 0.1, 0.5, 0.08], Confidence: 0.96),
                        new OcrLinePayload("模糊手写", [0.1, 0.25, 0.4, 0.08], Confidence: 0.62)
                    ],
                    FormulaRegions = [new FormulaRegionPayload("f1", [0.1, 0.4, 0.5, 0.12])],
                    FigureRegions = [new FigureRegionPayload("fig1", [0.1, 0.6, 0.4, 0.2])]
                },
                new SourcePagePayload
                {
                    PageNumber = 2,
                    Status = LearnFastDomainConstants.SourcePageStatuses.Excluded,
                    Text = "空白废页"
                }
            ]
        };

        var state = new IngestReviewState([source]);
        Assert.False(state.CanEnterPlanning());
        Assert.False(IngestReviewState.IsLowConfidenceLine(source.Pages[0].Lines[0]));
        Assert.True(IngestReviewState.IsLowConfidenceLine(source.Pages[0].Lines[1]));

        state.UpdateLineText("s01", 1, 1, "参考角为 30°");
        state.UpdateFormulaLatex("s01", 1, "f1", @"\theta_r = 180^\circ - \theta");
        state.UpdateFigureCaption("s01", 1, "fig1", "单位圆投影示意图");
        Assert.True(state.SelectedPage!.Lines[1].EditedByUser);
        Assert.Equal(@"\theta_r = 180^\circ - \theta", state.SelectedPage.FormulaRegions[0].Latex);
        Assert.Equal("单位圆投影示意图", state.SelectedPage.FigureRegions[0].Caption);

        state.MovePageOrder("s01", 1, +1);
        Assert.Equal(2, state.SelectedSource!.Pages[0].PageNumber);
        state.MovePageOrder("s01", 1, -1);

        // 仅确认第 1 页即可通过规划门禁，第 2 页保持排除状态不被强行确认。
        state.ConfirmAllEligiblePages();
        Assert.True(state.CanEnterPlanning());
        Assert.Equal(1, state.ConfirmedPageCount);
        Assert.Equal("sha256:raw1", state.SelectedSource.ConfirmedRawSha256);
        Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.Excluded, state.SelectedSource.Pages[1].Status);

        // 未配置单价时预估费用必须为未知（null），不得显示 0。
        var estUnknown = OutlineEstimateCalculator.Estimate(null, "standard");
        Assert.False(estUnknown.PriceKnown);
        Assert.Null(estUnknown.EstimatedCost);
        var estKnown = OutlineEstimateCalculator.Estimate(null, "deep", inputPricePerMillion: 2.0m, outputPricePerMillion: 8.0m);
        Assert.True(estKnown.PriceKnown);
        Assert.True(estKnown.EstimatedCost > 0m);
    }

    [Fact]
    public async Task CookPanelReplaysDelayedRealRunEventsWithoutDropsOrOutOfOrderAndUnlocksEarlyStudy()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-m16-replay-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var bus = new InProcessEventBus();
            var livePanel = new CookPanelState();
            var earlyReadyObservedBeforeCompletion = false;

            var stages = new List<string>();
            void Advance(CookStageEventPayload e)
            {
                stages.Add(e.Stage);
                livePanel.ApplyStageEvent(e);
            }
            using var s1 = bus.Subscribe<CookStageEventPayload>(Channels.CookStarted, Advance);
            using var stage = bus.Subscribe<CookStageEventPayload>(Channels.CookStage, Advance);
            using var s2 = bus.Subscribe<CookProgressEventPayload>(LearnFastDomainConstants.EventChannels.CookProgress, e =>
            {
                livePanel.ApplyProgressEvent(e);
                if (e.TopicStatus == LearnFastDomainConstants.TopicStatuses.Ready && livePanel.CurrentStage != "completed")
                {
                    earlyReadyObservedBeforeCompletion = true;
                }
            });
            using var s3 = bus.Subscribe<CookStageEventPayload>(LearnFastDomainConstants.EventChannels.CookCompleted, e => livePanel.ApplyStageEvent(e));

            var source = new SourceManifestPayload
            {
                SourceId = "s01", Title = "讲义", SourceKind = LearnFastDomainConstants.SourceKinds.TopicSeed,
                RawSha256 = "sha256:1", ConfirmedRawSha256 = "sha256:1",
                Pages = [new SourcePagePayload { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "参考角定义为终边与 x 轴所夹锐角。" }]
            };
            var retrieval = new HybridRetrievalService(repo, new DisabledEmbeddingClient(), new EmbeddingRequestOptions(), new RerankService(new RerankConfigPayload { Mode = "disabled" }));
            var fake = new ScriptedCookFakeChatClient(chunkDelay: TimeSpan.FromMilliseconds(5));
            var orch = new CookOrchestrator(repo, retrieval, new CookPipelineRoleRunner(() => fake, new CourseValidator(new GradingEngine())), new GradingEngine(), eventSink: bus);

            var result = await orch.RunAsync(new CookPipelineRequest
            {
                CourseId = "c_m16",
                RunId = "run-m16",
                Sources = [source],
                CapabilitiesProvider = () => new CapabilityProfile { SupportsTools = true },
                OutlineApproved = true
            }, TestContext.Current.CancellationToken);

            Assert.Equal(LearnFastDomainConstants.RunEndReasons.Completed, result.EndReason);
            Assert.True(earlyReadyObservedBeforeCompletion);
            Assert.True(livePanel.CanOpenTopicForEarlyStudy("t01"));
            Assert.True(livePanel.IsTerminal);
            Assert.Equal(Stages.Completed, livePanel.CurrentStage);
            Assert.Equal([Stages.Plan, Stages.Write, Stages.Review, Stages.Assemble, Stages.FinalizeCourse], stages.Distinct());

            // 将真实落盘的 events.jsonl 故意倒序 + 重复注入回放器，验证零丢帧且严格单调递增有序。
            var eventsPath = Path.Combine(repo.GetCourseDirectory("c_m16"), "runs", "run-m16", "events.jsonl");
            var lines = await File.ReadAllLinesAsync(eventsPath, TestContext.Current.CancellationToken);
            Assert.NotEmpty(lines);
            var shuffledAndDuplicated = lines.Reverse().Concat(lines.Take(3)).ToList();

            var replayPanel = new CookPanelState();
            replayPanel.RegisterOutlineTopics(result.Outline!);
            var applied = replayPanel.ReplayEventsJsonl(shuffledAndDuplicated);
            Assert.Equal(lines.Length, applied);
            Assert.Equal(CourseScaleProfile.Compact.Topics.Min, replayPanel.ReadyTopicCount);
            Assert.Equal(EndReasons.Completed, replayPanel.EndReason);
            Assert.False(replayPanel.CanResume);
            Assert.All(replayPanel.Lanes, lane =>
            {
                Assert.Equal("completed", lane.LessonStatus);
                Assert.Equal("completed", lane.ExerciseStatus);
                Assert.Equal("completed", lane.CardStatus);
            });
            for (var i = 1; i < replayPanel.AppliedGlobalSequences.Count; i++)
            {
                Assert.True(replayPanel.AppliedGlobalSequences[i] > replayPanel.AppliedGlobalSequences[i - 1]);
            }
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    [InlineData(false, 1)]
    [InlineData(false, 0)]
    public async Task CookStopPreservesOnlyCommittedWorkAndExplicitCancellationClosesRun(bool pause, int stopOnUnit)
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-stop-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "cfg"), Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var repo = runtime.CourseRepository;
            var course = $"c-{Guid.NewGuid():N}";
            var source = await runtime.Ingest.CreateTopicSeedAsync(course, "seed", "参考角", "三角函数的参考角是锐角。", cancellationToken: ct);
            var runner = runtime.CreateCookOrchestrator([source]);
            var request = new CookPipelineRequest
            {
                CourseId = course, RunId = "run", Sources = [source], CapabilitiesProvider = runtime.BuildCapabilitySnapshot,
                MaxWriteConcurrency = 1, PauseOnCancellation = () => pause
            };
            var planned = await runner.RunAsync(request, ct);
            Assert.Equal(EndReasons.AwaitingOutlineApproval, planned.EndReason);
            var topicId = planned.Outline!.Topics[0].Id;
            OutlineApproval Adjust(CookPipelineResult plan, int weight) => new(plan.OutlineRevision!, plan.Outline!.CourseTitle,
                plan.Outline.Topics.Select(t => t.Id == topicId ? t with { Weight = weight } : t).ToArray());
            var approved = request with { Approval = Adjust(planned, 9) };
            var runDir = Path.Combine(repo.GetCourseDirectory(course), "runs", "run");
            var usagePath = Path.Combine(runDir, "usage.json");
            var events = Path.Combine(runDir, "events.jsonl");
            var before = (await AtomicJsonStore.ReadAsync(usagePath, ContractsJsonContext.Default.CookUsageSummaryPayload, ct)).Value!;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var count = 0;
            using var observe = runtime.EventBus.Subscribe<CookProgressEventPayload>(Channels.CookProgress, e =>
            {
                if (e.UnitStatus == "running" && ++count == stopOnUnit) stop.Cancel();
            });
            if (stopOnUnit == 0) stop.Cancel();
            var result = await runner.RunAsync(approved, stop.Token);
            Assert.Equal(pause ? EndReasons.Paused : EndReasons.Cancelled, result.EndReason);
            var saved = (await AtomicJsonStore.ReadAsync(Path.Combine(runDir, "run.json"), ContractsJsonContext.Default.CookRunRecordPayload, ct)).Value!;
            var usage = (await AtomicJsonStore.ReadAsync(usagePath, ContractsJsonContext.Default.CookUsageSummaryPayload, ct)).Value!;
            Assert.Equal(result.EndReason, saved.EndReason);
            Assert.Equal(before.ByRole["planner"], usage.ByRole["planner"]);
            Assert.Equal(Math.Max(1, stopOnUnit), saved.UnitStatuses.Count);
            if (stopOnUnit > 0)
            {
                Assert.True(saved.OutlineApproved);
                Assert.Equal(9, saved.ApprovedOutline!.Topics[0].Weight);
            }
            if (stopOnUnit == 2) Assert.True(usage.TotalInputTokens > before.TotalInputTokens);
            else Assert.Equal(before.TotalInputTokens, usage.TotalInputTokens);
            var panel = new CookPanelState();
            panel.ReplayEventsJsonl(File.ReadLines(events));
            Assert.Equal(result.EndReason, panel.EndReason);
            Assert.Equal(pause, panel.CanResume);
            Assert.DoesNotContain(panel.Lanes, l => l.LessonStatus == "running" || l.CardStatus == "running" || l.ExerciseStatus == "running");
            if (!pause)
            {
                Assert.Empty(await repo.ListPendingRunsAsync(ct));
                return;
            }

            Assert.Equal(9, Assert.Single(await repo.ListPendingRunsAsync(ct)).ApprovedOutline!.Topics[0].Weight);
            var finished = await runner.RunAsync(request, ct);
            Assert.Equal(EndReasons.Completed, finished.EndReason);
            Assert.Equal(stopOnUnit, finished.ReusedUnitsSkipped);
            Assert.Equal(9, (await repo.LoadManifestAsync(course, ct))!.Topics[0].Weight);
            Assert.Empty(await repo.ListPendingRunsAsync(ct));
            panel.ReplayEventsJsonl(File.ReadLines(events));
            Assert.Equal(EndReasons.Completed, panel.EndReason);
            var topicCount = CourseScaleProfile.Compact.Topics.Min;
            Assert.Equal(topicCount, panel.ReadyTopicCount);
            var finalUsage = (await AtomicJsonStore.ReadAsync(usagePath, ContractsJsonContext.Default.CookUsageSummaryPayload, ct)).Value!;
            Assert.Equal(1, finalUsage.ByRole["planner"].Calls);
            Assert.Equal(topicCount, finalUsage.ByRole["lesson_writer"].Calls);
            // 已有批准的大纲仅修改一处权重时，未改主题的三个写作单元仍可复用。
            var revised = await runner.RunAsync(request with { Approval = Adjust(finished, 7) }, ct);
            Assert.Equal(EndReasons.Completed, revised.EndReason);
            Assert.Equal(1 + 3 * (topicCount - 1), revised.ReusedUnitsSkipped);
            Assert.Equal(7, (await repo.LoadManifestAsync(course, ct))!.Topics[0].Weight);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Theory]
    [InlineData(null, "cook.pause", true)]
    [InlineData(EndReasons.Paused, "cook.resume", false)]
    [InlineData(EndReasons.AwaitingOutlineApproval, "outline.title", false)]
    [InlineData(EndReasons.Completed, "cook.finished", false)]
    [InlineData(EndReasons.Cancelled, "cook.cancelled", false)]
    public void CookControlsReflectRunStateInRenderedTree(string? endReason, string label, bool running)
    {
        using var locale = AppStrings.PushScopedCulture("en");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "Cook", Size = new Size(1024, 680) };
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(platform.CreateWindow(options), backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var panel = new CookPanelState { RunId = "run" };
        panel.Begin(Stages.Write);
        panel.ApplyAgentEvent(new("run", "topic:t01:lesson", 1, "end", "cancelled", EndReason: EndReasons.Cancelled));
        if (endReason != null) panel.Finish(endReason);
        host.Mount(new CookMonitorView { PanelState = panel, Palette = ThemePalette.WarmPaper, OnCancel = () => { } });
        host.RunFrame();
        var names = host.Root.Accessibility.Nodes.Select(n => n.Name).ToList();
        Assert.Contains(AppStrings.Get(label), names);
        Assert.DoesNotContain("cancelled", names);
        if (endReason == EndReasons.Paused) Assert.Contains(AppStrings.Get("status.paused"), names);
        if (endReason == EndReasons.Cancelled) Assert.Contains(AppStrings.Get("status.cancelled"), names);
        if (running) Assert.Contains(AppStrings.Get("status.draft"), names);
        Assert.Equal(running, names.Contains(AppStrings.Get("cook.pause")));
        Assert.Equal(!panel.IsTerminal, names.Contains(AppStrings.Get("cook.end")));
        Assert.DoesNotContain(AppStrings.Get("cook.end_confirm"), names);
        Assert.Equal(endReason == EndReasons.Paused, names.Contains(AppStrings.Get("cook.resume")));
        Assert.Equal(!panel.IsTerminal, names.Contains(AppStrings.Format("cook.concurrency_label", panel.MaxWriteConcurrency)));
    }

    [Theory]
    [InlineData(MainPage.TabIngestReview, "warm_paper")]
    [InlineData(MainPage.TabIngestReview, "pine_ink")]
    [InlineData(MainPage.TabOutline, "warm_paper")]
    [InlineData(MainPage.TabCookPanel, "warm_paper")]
    [InlineData(MainPage.TabCookPanel, "pine_ink")]
    public void HeadlessRendersM16IngestOutlineAndCookViews(string tab, string themeMode)
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast M1.6", Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var ingest = new IngestReviewState(
        [
            new SourceManifestPayload
            {
                SourceId = "s01", Title = "三角讲义.pdf", SourceKind = "pdf", RawSha256 = "sha256:x",
                Pages =
                [
                    new SourcePagePayload
                    {
                        PageNumber = 1,
                        Lines = [new OcrLinePayload("低置信度公式行", [0.1, 0.15, 0.6, 0.1], 0.65)],
                        FormulaRegions = [new FormulaRegionPayload("f1", [0.1, 0.35, 0.5, 0.15], @"\theta_r=180^\circ-\theta")],
                        FigureRegions = [new FigureRegionPayload("g1", [0.1, 0.6, 0.4, 0.25], Caption: "单位圆")]
                    }
                ]
            }
        ]);

        var outline = new CookOutlinePayload
        {
            CourseTitle = "三角函数",
            Topics =
            [
                new CookOutlineTopicPayload { Id = "t01", Title = "参考角", Weight = 3, EstimatedMinutes = 20 },
                new CookOutlineTopicPayload { Id = "t02", Title = "单位圆", Weight = 4, EstimatedMinutes = 25 }
            ]
        };

        var cook = new CookPanelState { RunId = "r1" };
        cook.Begin("write");
        cook.RegisterOutlineTopics(outline);
        cook.ApplyProgressEvent(new CookProgressEventPayload("r1", 1, "assemble", "topic", "t01", "t01", "completed", LearnFastDomainConstants.TopicStatuses.Ready));

        host.Mount(new MainPage
        {
            SoftwareMode = true,
            InitialTab = tab,
            InitialThemeMode = themeMode,
            IngestState = ingest,
            InitialOutline = outline,
            CookState = cook
        });
        host.RunFrame();

        var snap = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snap);
        Assert.Equal(1024, snap.Width);
        Assert.Equal(680, snap.Height);

        var px = snap.GetPixel(1000, 650);
        if (themeMode == "pine_ink")
        {
            Assert.True(px.R < 0.35f && px.G < 0.35f);
        }
        else
        {
            Assert.True(px.R > 0.75f && px.G > 0.70f);
        }
    }

    private sealed class DisabledEmbeddingClient : IEmbeddingClient
    {
        public bool IsAvailable(EmbeddingRequestOptions options) => false;
        public Task<EmbeddingBatchResult?> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingRequestOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmbeddingBatchResult?>(null);
    }
}
