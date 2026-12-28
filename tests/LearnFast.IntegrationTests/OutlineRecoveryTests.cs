using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.IntegrationTests;

/// <summary>大纲编辑按运行和版本隔离。编辑记录只能回到编辑器，不能成为批准或课程证据。</summary>
public sealed class OutlineRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("lf-outline-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private DesktopAppRuntime Open() => new(Path.Combine(_dir.FullName, "cfg"), Path.Combine(_dir.FullName, "data"),
        new InMemoryMasterKeyProvider(), useFakeAi: true);
    public void Dispose() => CookPipelineG7Tests.DeleteDirectoryForce(_dir);

    private static async Task<CookRunRecordPayload> PlanAsync(DesktopAppRuntime runtime)
    {
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync("平面三角形的内角和", [], "2027-05-12");
        await page.RunCookAsync(false);
        Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
        return Assert.Single(await runtime.CourseRepository.ListPendingRunsAsync(Ct));
    }

    [Fact]
    public async Task ReturningToSourcesAndClosingRestoresBothEditsWithNoImplicitReplanning()
    {
        using var runtime = Open();
        var repo = runtime.CourseRepository;
        var run = await PlanAsync(runtime);
        var id = Assert.Single(run.SourceIds);
        var events = Path.Combine(repo.GetCourseDirectory(run.CourseId), "runs", run.RunId, "events.jsonl");
        var before = await File.ReadAllBytesAsync(events, Ct);
        var page = new MainPage { Runtime = runtime };
        await page.RestoreCookAsync(run);
        page.OutlineEditor!.RenameCourse("编辑中的课程名");
        page.NavigateTo(MainPage.TabIngestReview);
        page.IngestState!.ReplaceText(id, 1, "校对后保留的资料");
        await page.RestoreCookAsync(run);
        Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
        Assert.Equal("校对后保留的资料", page.IngestState.SelectedSource!.Pages[0].Text);
        Assert.Equal("编辑中的课程名", page.OutlineEditor!.Draft.CourseTitle);
        Assert.False(page.IngestState.CanEnterPlanning());
        Assert.Equal(before, await File.ReadAllBytesAsync(events, Ct));
        page.IngestState.ConfirmAllEligiblePages();
        await page.RestoreCookAsync(run);
        Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
        Assert.True(page.IngestState!.CanEnterPlanning());
        await page.RunCookAsync(true);
        Assert.Empty(repo.ListCourseIds());
        Assert.Equal(before, await File.ReadAllBytesAsync(events, Ct));
        await page.RunCookAsync(false);
        Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
        Assert.False(Assert.Single(await repo.ListPendingRunsAsync(Ct)).OutlineApproved);
        await page.RunCookAsync(true);
        Assert.Equal(EndReasons.Completed, page.CookState!.EndReason);
        Assert.Equal("校对后保留的资料", (await repo.LoadSourceAsync(run.CourseId, id, Ct))!.Pages[0].Text);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task StaleReviewCannotOverwriteAnIndependentSourceChange(bool planned, bool reopened)
    {
        using var runtime = Open();
        var repo = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync("公开课", []);
        if (planned) await page.RunCookAsync(false);
        var run = Assert.Single(await repo.ListPendingRunsAsync(Ct));
        if (reopened)
        {
            page = new MainPage { Runtime = runtime };
            await page.RestoreCookAsync(run);
        }
        var id = Assert.Single(run.SourceIds);
        var source = (await repo.LoadSourceAsync(run.CourseId, id, Ct))!;
        await repo.SaveSourceAsync(run.CourseId, source with { Title = "外部保留的资料标题" }, Ct);
        var path = Path.Join(repo.GetCourseDirectory(run.CourseId), "sources", id, "source.json");
        var actual = await File.ReadAllBytesAsync(path, Ct);
        if (!planned)
        {
            page.IngestState!.ReplaceText(id, 1, "较早打开的窗口");
            page.IngestState.ConfirmAllEligiblePages();
        }
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => page.RunCookAsync(planned));
        Assert.Equal(actual, await File.ReadAllBytesAsync(path, Ct));
        Assert.Empty(repo.ListCourseIds());
        await page.RestoreCookAsync(run);
        Assert.Equal("外部保留的资料标题", page.IngestState!.SelectedSource!.Title);
    }

    [Fact]
    public async Task ClosingImmediatelyKeepsUnfinishedTitleAndEditsButRequiresFreshApproval()
    {
        CookRunRecordPayload run;
        string directory;
        byte[] events, usage;
        using (var runtime = Open())
        {
            run = await PlanAsync(runtime);
            directory = Path.Join(runtime.CourseRepository.GetCourseDirectory(run.CourseId), "runs", run.RunId);
            events = await File.ReadAllBytesAsync(Path.Join(directory, "events.jsonl"), Ct);
            usage = await File.ReadAllBytesAsync(Path.Join(directory, "usage.json"), Ct);
            EditInWindow(runtime, run);
        }
        using (var runtime = Open())
        {
            var repo = runtime.CourseRepository;
            var saved = Assert.Single(await repo.ListPendingRunsAsync(Ct));
            Assert.Equal(EndReasons.AwaitingOutlineApproval, saved.EndReason);
            Assert.False(saved.OutlineApproved);
            Assert.Equal(run.ApprovedOutline!.CourseTitle, saved.ApprovedOutline!.CourseTitle);
            var page = new MainPage { Runtime = runtime };
            await page.RestoreCookAsync(run);
            var editor = page.OutlineEditor!;
            var draft = editor.Draft;
            Assert.Equal("三角形复习笔记", draft.CourseTitle);
            Assert.Equal("第一节 角的关系", draft.Topics[0].Title);
            Assert.Equal(7, draft.Topics[0].Weight);
            Assert.DoesNotContain(draft.Topics, t => t.Id == run.ApprovedOutline.Topics[1].Id);
            Assert.Equal("", draft.Topics[^1].Title);
            Assert.True(editor.HasChanges);
            Assert.Equal("invalid_topic_title", editor.FirstIssue?.Code);
            await page.RunCookAsync(true);
            Assert.Empty(repo.ListCourseIds());
            Assert.Equal(events, await File.ReadAllBytesAsync(Path.Join(directory, "events.jsonl"), Ct));
            Assert.Equal(usage, await File.ReadAllBytesAsync(Path.Join(directory, "usage.json"), Ct));
            Assert.DoesNotContain("PRIVATE_COVER", await File.ReadAllTextAsync(Path.Join(directory, "run.json"), Ct));
            editor.RenameTopic(draft.Topics[^1].Id, "最后一节 补充练习");
            await page.RunCookAsync(true);
            Assert.Equal(EndReasons.Completed, page.CookState!.EndReason);
            var manifest = (await repo.LoadManifestAsync(run.CourseId, Ct))!;
            Assert.Equal("三角形复习笔记", manifest.Title);
            Assert.Equal("2027-05-12", manifest.ExamDate);
            Assert.Equal(editor.Draft.Topics.Select(t => t.Title), manifest.Topics.Select(t => t.Title));
            Assert.Equal(7, manifest.Topics[0].Weight);
            Assert.Empty(await repo.ListPendingRunsAsync(Ct));
            using var stored = JsonDocument.Parse(await File.ReadAllBytesAsync(Path.Join(directory, "run.json"), Ct));
            Assert.False(stored.RootElement.TryGetProperty("outline_edits", out var edits) && edits.ValueKind != JsonValueKind.Null);
        }
    }

    private static void EditInWindow(DesktopAppRuntime runtime, CookRunRecordPayload run)
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        using var ui = new InteractionWindow(1340, 1000);
        var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabCourses };
        ui.Mount(page);
        var resume = $"{AppStrings.Get("cook.resume")} · {run.ApprovedOutline!.CourseTitle}";
        ui.WaitFor(resume);
        ui.Click(resume);
        ui.WaitFor(AppStrings.Get("outline.add"));
        var editor = page.OutlineEditor!;
        editor.RenameCourse("尚未完成");
        page.NavigateTo(MainPage.TabCourses);
        page.NavigateTo(MainPage.TabOutline);
        editor.RenameCourse("三角形复习笔记");
        editor.RenameTopic(editor.Draft.Topics[0].Id, "第一节 角的关系");
        editor.AdjustWeight(editor.Draft.Topics[0].Id, 7 - editor.Draft.Topics[0].Weight);
        editor.RemoveTopic(editor.Draft.Topics[1].Id);
        editor.Cover.Description = "PRIVATE_COVER";
        ui.Click(AppStrings.Get("outline.add"));
        Assert.Equal("", editor.Draft.Topics[^1].Title);
    }

    [Fact]
    public async Task NewReadingFlushesOldOutlineAndResetRemovesOnlyThatDraft()
    {
        using var runtime = Open();
        var run = await PlanAsync(runtime);
        var page = new MainPage { Runtime = runtime };
        await page.RestoreCookAsync(run);
        page.OutlineEditor!.RenameCourse("我的手稿");
        await page.PrepareMaterialsAsync("另一门课", []);
        Assert.Null(page.OutlineEditor);
        Assert.Equal(2, (await runtime.CourseRepository.ListPendingRunsAsync(Ct)).Count);
        await page.RestoreCookAsync(run);
        Assert.Equal("我的手稿", page.OutlineEditor!.Draft.CourseTitle);
        page.OutlineEditor.Reset();
        await page.RestoreCookAsync(run);
        Assert.False(page.OutlineEditor!.HasChanges);
        Assert.Equal(run.ApprovedOutline!.CourseTitle, page.OutlineEditor.Draft.CourseTitle);
        Assert.Equal(2, (await runtime.CourseRepository.ListPendingRunsAsync(Ct)).Count);
    }

    [Fact]
    public async Task OlderEditorCannotOverwriteOrApproveTheNewerDraft()
    {
        using var runtime = Open();
        var run = await PlanAsync(runtime);
        var older = new MainPage { Runtime = runtime };
        var other = new MainPage { Runtime = runtime };
        await older.RestoreCookAsync(run);
        await other.RestoreCookAsync(run);
        other.OutlineEditor!.RenameCourse("最新修改");
        await other.RestoreCookAsync(run);
        older.OutlineEditor!.RenameCourse("过时的修改");
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => older.RunCookAsync(true));
        var restored = new MainPage { Runtime = runtime };
        await restored.RestoreCookAsync(run);
        Assert.Equal("最新修改", restored.OutlineEditor!.Draft.CourseTitle);
        Assert.Empty(runtime.CourseRepository.ListCourseIds());
        await older.RestoreCookAsync(run);
        Assert.Equal("最新修改", older.OutlineEditor!.Draft.CourseTitle);
        Assert.Equal(MainPage.TabOutline, older.ActiveTabId);
    }

    [Fact]
    public async Task SelectingAnotherScaleDoesNotReplaceTheDraftBeforeReplanning()
    {
        using var runtime = Open();
        var run = await PlanAsync(runtime);
        var page = new MainPage { Runtime = runtime };
        await page.RestoreCookAsync(run);
        page.OutlineEditor!.RenameCourse("校对版");
        page.OutlineEditor.SelectScale(CourseScaleProfile.Standard.Tier);
        await page.RestoreCookAsync(run);
        Assert.Equal("校对版", page.OutlineEditor!.Draft.CourseTitle);
        Assert.Equal(CourseScaleProfile.Standard.Tier, page.OutlineEditor.SelectedScale);
        Assert.Equal(CourseScaleProfile.Compact, page.OutlineEditor.Scale);
        await page.RunCookAsync(true);
        Assert.Empty(runtime.CourseRepository.ListCourseIds());
        await page.RunCookAsync(false);
        Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
        Assert.Equal(CourseScaleProfile.Standard, page.OutlineEditor.Scale);
        Assert.True(CourseScaleProfile.Standard.Topics.Contains(page.OutlineEditor.Draft.Topics.Count));
        Assert.False(page.OutlineEditor.HasChanges);
        var saved = Assert.Single(await runtime.CourseRepository.ListPendingRunsAsync(Ct));
        Assert.False(saved.OutlineApproved);
        Assert.Null(saved.OutlineEdits);
    }

    [Theory]
    [InlineData("revision")]
    [InlineData("reference")]
    [InlineData("topic")]
    [InlineData("scale")]
    public async Task InvalidSavedEditsCannotReplacePlanningEvidence(string changed)
    {
        using var runtime = Open();
        var run = await PlanAsync(runtime);
        var repo = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime };
        await page.RestoreCookAsync(run);
        var edits = page.OutlineEditor!.Approve();
        var topic = edits.Topics[0] with { PrereqTopicIds = [] };
        if (changed == "reference") topic = topic with { SourceRefs = ["foreign-id"] };
        if (changed == "topic") topic = topic with { Id = "../other" };
        var file = Path.Join(repo.GetCourseDirectory(run.CourseId), "runs", run.RunId, "run.json");
        var invalid = run with
        {
            OutlineEdits = new(changed == "revision" ? "different" : edits.Revision, "无效版本", [topic],
                false, changed == "scale" ? "unknown" : run.ScaleTier)
        };
        await AtomicJsonStore.WriteAsync(file, invalid, ContractsJsonContext.Default.CookRunRecordPayload, 1, 1, cancellationToken: Ct);
        await page.RestoreCookAsync(run);
        Assert.False(page.OutlineEditor!.HasChanges);
        Assert.Equal(run.ApprovedOutline!.CourseTitle, page.OutlineEditor.Draft.CourseTitle);
        Assert.Equal(edits.Topics.Count, page.OutlineEditor.Draft.Topics.Count);
        Assert.Empty(repo.ListCourseIds());
    }

    [Fact]
    public async Task ReplanningBlockedByBudgetKeepsSourceBookmarkAndTheOriginalOutlineDraft()
    {
        using var runtime = Open();
        var run = await PlanAsync(runtime);
        var page = new MainPage { Runtime = runtime };
        await page.RestoreCookAsync(run);
        page.OutlineEditor!.RenameCourse("尚未重排");
        var review = page.IngestState!;
        review.ReplaceText(Assert.Single(run.SourceIds), 1, "三角形外角和");
        review.ConfirmAllEligiblePages();
        await page.RestoreCookAsync(run);
        var snapshot = (await runtime.CourseRepository.LoadPendingSnapshotAsync(run.CourseId, run.RunId, Ct))!;
        Assert.NotNull(snapshot.Record.SourceEdits);
        var sources = page.IngestState!.Sources;
        var result = await runtime.CreateCookOrchestrator(sources).RunAsync(new()
        {
            CourseId = run.CourseId, RunId = run.RunId, Sources = sources, ExpectedRunHash = snapshot.ContentHash,
            Budget = new BudgetLedger(ModelPricing.Unknown, maxRunTokens: 0), CapabilitiesProvider = runtime.BuildCapabilitySnapshot
        }, Ct);
        Assert.Equal(EndReasons.Paused, result.EndReason);
        Assert.Equal(0, result.ExecutedUnits);
        Assert.Equal(snapshot.Record.SourceEdits, result.Checkpoint!.Record.SourceEdits);
        var fresh = new MainPage { Runtime = runtime };
        await fresh.RestoreCookAsync(run);
        Assert.Equal(MainPage.TabIngestReview, fresh.ActiveTabId);
        Assert.Equal("尚未重排", fresh.OutlineEditor!.Draft.CourseTitle);
        Assert.Equal("三角形外角和", fresh.IngestState!.SelectedPage!.Text);
        await fresh.RunCookAsync(true);
        Assert.Empty(runtime.CourseRepository.ListCourseIds());
    }

    [Fact]
    public async Task FailedReplanningAndRepeatedChecksKeepTheLastUnapprovedEdits()
    {
        using var runtime = Open();
        var run = await PlanAsync(runtime);
        var page = new MainPage { Runtime = runtime };
        await page.RestoreCookAsync(run);
        page.OutlineEditor!.RenameCourse("保留标题");
        await page.RunCookAsync(false);
        Assert.Equal("保留标题", page.OutlineEditor!.Draft.CourseTitle);
        page.OutlineEditor.SelectScale(CourseScaleProfile.Standard.Tier);
        await page.RestoreCookAsync(run);
        var snapshot = await runtime.CourseRepository.LoadPendingSnapshotAsync(run.CourseId, run.RunId, Ct);
        var sources = page.IngestState!.Sources;
        var result = await runtime.CreateCookOrchestrator(sources).RunAsync(new()
        {
            CourseId = run.CourseId, RunId = run.RunId, Sources = sources, ExpectedRunHash = snapshot!.ContentHash,
            ScaleTier = CourseScaleProfile.Standard.Tier, Budget = new BudgetLedger(ModelPricing.Unknown, maxRunTokens: 0),
            CapabilitiesProvider = runtime.BuildCapabilitySnapshot
        }, Ct);
        Assert.Equal(EndReasons.Paused, result.EndReason);
        Assert.Equal(0, result.ExecutedUnits);
        var fresh = new MainPage { Runtime = runtime };
        await fresh.RestoreCookAsync(run);
        Assert.Equal("保留标题", fresh.OutlineEditor!.Draft.CourseTitle);
        Assert.Equal(CourseScaleProfile.Compact, fresh.OutlineEditor.Scale);
        Assert.Equal(CourseScaleProfile.Standard.Tier, fresh.OutlineEditor.SelectedScale);
    }

    [Fact]
    public async Task EvenAnUneditedStaleApprovalCannotReopenAFinalizedCourse()
    {
        using var runtime = Open();
        var run = await PlanAsync(runtime);
        var first = new MainPage { Runtime = runtime };
        var old = new MainPage { Runtime = runtime };
        await old.RestoreCookAsync(run);
        await first.RestoreCookAsync(run);
        first.OutlineEditor!.RenameCourse("用户已定稿");
        await first.RunCookAsync(true);
        var repo = runtime.CourseRepository;
        var file = Path.Join(repo.GetCourseDirectory(run.CourseId), "runs", run.RunId, "events.jsonl");
        var before = await File.ReadAllBytesAsync(file, Ct);
        await Assert.ThrowsAsync<CookRunChangedException>(() => old.RunCookAsync(true));
        Assert.Equal(before, await File.ReadAllBytesAsync(file, Ct));
        Assert.Equal("用户已定稿", (await repo.LoadManifestAsync(run.CourseId, Ct))!.Title);
        Assert.Empty(await repo.ListPendingRunsAsync(Ct));
    }
}
