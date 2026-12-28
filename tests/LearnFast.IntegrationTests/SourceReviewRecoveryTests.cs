using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Calendar;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.IntegrationTests;

/// <summary>新课从读完资料到首次规划之间可关窗。恢复、继续规划和放弃都使用真实文件和组合根。</summary>
public sealed class SourceReviewRecoveryTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("lf-review-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static ContractsJsonContext Json => ContractsJsonContext.Default;
    private DesktopAppRuntime Open(Action<Action>? dispatch = null) =>
        new(Path.Combine(_dir.FullName, "cfg"), Path.Combine(_dir.FullName, "data"),
            new InMemoryMasterKeyProvider(), uiDispatcher: dispatch, useFakeAi: true);

    public void Dispose() => CookPipelineG7Tests.DeleteDirectoryForce(_dir);

    private async Task<string> WriteSubtitlesAsync(string name = "课堂笔记")
    {
        var file = Path.Combine(_dir.FullName, name + ".srt");
        await File.WriteAllTextAsync(file, """
            1
            00:00:00,000 --> 00:00:02,000
            参考角由终边与横轴确定。

            2
            00:00:40,000 --> 00:00:44,000
            钝角的参考角是它的补角。
            """, Ct);
        return file;
    }

    private static string RunDirectory(FileSystemCourseRepository repository, CookRunRecordPayload run) =>
        Path.Combine(repository.GetCourseDirectory(run.CourseId), "runs", run.RunId);

    [Fact]
    public async Task SourceRoundTripKeepsTheOutlineAndTheLastPageAndOnlyReplansAfterAnEdit()
    {
        CookRunRecordPayload run;
        byte[] events;
        string eventPath;
        using (var runtime = Open())
        {
            var page = new MainPage { Runtime = runtime };
            await page.PrepareMaterialsAsync(null, [await WriteSubtitlesAsync()]);
            page.IngestState!.ConfirmAllEligiblePages();
            await page.RunCookAsync(false);
            run = Assert.Single(await runtime.CourseRepository.ListPendingRunsAsync(Ct));
            eventPath = Path.Join(RunDirectory(runtime.CourseRepository, run), "events.jsonl");
            events = await File.ReadAllBytesAsync(eventPath, Ct);
            CheckAndEdit(runtime, run);
        }
        using (var runtime = Open())
        {
            var saved = Assert.Single(await runtime.CourseRepository.ListPendingRunsAsync(Ct));
            Assert.Null(saved.SourceReview);
            Assert.Null(saved.ReviewFileHashes);
            Assert.Equal(2, saved.SourceEdits!.PageNumber);
            var page = new MainPage { Runtime = runtime };
            await page.RestoreCookAsync(run);
            Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
            Assert.Equal("待核对的角", page.OutlineEditor!.Draft.CourseTitle);
            Assert.Equal(2, page.IngestState!.SelectedPageNumber);
            Assert.Contains("补充的例子", page.IngestState.EditorText, StringComparison.Ordinal);
            Assert.Equal(Status.PendingCheck, page.IngestState.SelectedPage!.Status);
            Assert.Equal(events, await File.ReadAllBytesAsync(eventPath, Ct));
            page.IngestState.ConfirmAllEligiblePages();
            await page.RunCookAsync(false);
            var next = Assert.Single(await runtime.CourseRepository.ListPendingRunsAsync(Ct));
            Assert.Null(next.SourceEdits);
            Assert.Equal(EndReasons.AwaitingOutlineApproval, next.EndReason);
            Assert.False(next.OutlineApproved);
        }

        static void CheckAndEdit(DesktopAppRuntime runtime, CookRunRecordPayload run)
        {
            using var language = AppStrings.PushScopedCulture("zh-Hans");
            using var ui = new InteractionWindow(1360, 960);
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabCourses };
            ui.Mount(page);
            var resume = $"{AppStrings.Get("cook.resume")} · {run.ApprovedOutline!.CourseTitle}";
            ui.WaitFor(resume);
            ui.Click(resume);
            ui.WaitFor(AppStrings.Get("outline.review_sources"));
            var editor = page.OutlineEditor!;
            editor.RenameCourse("待核对的角");
            ui.Click(AppStrings.Get("outline.review_sources"));
            ui.WaitFor(AppStrings.Get("ingest.return_outline"));
            var state = page.IngestState!;
            var source = Assert.Single(state.Sources);
            state.ConfirmAllEligiblePages();
            ui.Click(SourceLabel.Location(SourceEvidence.Locate(source, source.Pages[1])));
            ui.Click(AppStrings.Get("ingest.return_outline"));
            Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
            Assert.Same(editor, page.OutlineEditor);
            ui.Click(AppStrings.Get("outline.review_sources"));
            ui.Type(AppStrings.Get("ingest.full_text"), "补充的例子");
            ui.WaitFor(AppStrings.Get("ingest.replan_notice"));
            Assert.True(ui.Has(AppStrings.Get("outline.replan")));
            Assert.False(ui.Has(AppStrings.Get("ingest.return_outline")));
            ui.Capture("return-to-sources-zh-Hans");
        }
    }

    [Fact]
    public async Task ReopeningAfterAnotherWindowSavedReplacesOnlyTheStaleSession()
    {
        using var runtime = Open();
        var repo = runtime.CourseRepository;
        var first = new MainPage { Runtime = runtime };
        await first.PrepareMaterialsAsync(null, [], pasted: "原稿");
        var run = Assert.Single(await repo.ListPendingRunsAsync(Ct));
        var second = new MainPage { Runtime = runtime };
        await second.RestoreCookAsync(run);
        var id = Assert.Single(run.SourceIds);
        first.IngestState!.ReplaceText(id, 1, "先保存的内容");
        await first.RestoreCookAsync(run);
        second.IngestState!.ReplaceText(id, 1, "旧版本的内容");
        await second.RestoreCookAsync(run);
        Assert.Equal("先保存的内容", second.IngestState!.SelectedPage!.Text);
        var current = Assert.Single(await repo.ListPendingRunsAsync(Ct));
        await repo.SaveSourceAsync(current.CourseId, second.IngestState.SelectedSource! with { Title = "另一个程序的修改" }, Ct);
        await Assert.ThrowsAsync<CookRunChangedException>(() => SourceReviewStore.DiscardAsync(repo, current, Ct));
        Assert.Equal("另一个程序的修改", (await repo.LoadSourceAsync(current.CourseId, id, Ct))!.Title);
    }

    [Fact]
    public async Task OriginalRemovedBeforeApprovalRevokesOnlyItsOwnPagesAndKeepsTheOutlineInput()
    {
        using var runtime = Open();
        var repo = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync(null, [await WriteSubtitlesAsync()], pasted: "独立的讲义");
        page.IngestState!.ConfirmAllEligiblePages();
        await page.RunCookAsync(false);
        var run = Assert.Single(await repo.ListPendingRunsAsync(Ct));
        var id = run.SourceIds[1];
        var raw = Assert.Single(Directory.GetFiles(Path.Join(repo.GetCourseDirectory(run.CourseId), "sources", id, "raw")));
        var events = Path.Join(RunDirectory(repo, run), "events.jsonl");
        var prior = await File.ReadAllBytesAsync(events, Ct);
        page.OutlineEditor!.RenameCourse("待核实的原文");
        File.Move(raw, raw + ".moved");
        await page.RunCookAsync(true);
        Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
        Assert.True(page.IngestState.SelectedSource!.OriginalUnavailable);
        Assert.Equal(1, page.IngestState.ConfirmedPageCount);
        Assert.Equal(prior, await File.ReadAllBytesAsync(events, Ct));
        var fresh = new MainPage { Runtime = runtime };
        await fresh.RestoreCookAsync(run);
        Assert.Equal(MainPage.TabIngestReview, fresh.ActiveTabId);
        Assert.Equal("待核实的原文", fresh.OutlineEditor!.Draft.CourseTitle);
        await fresh.RestoreCookAsync(run);
        File.Move(raw + ".moved", raw);
        var loaded = (await repo.LoadSourceAsync(run.CourseId, id, Ct))!;
        Assert.All(loaded.Pages, p => Assert.Equal(Status.PendingCheck, p.Status));
        Assert.Empty(repo.ListCourseIds());
        Assert.NotNull(Assert.Single(await repo.ListPendingRunsAsync(Ct)).SourceEdits);
    }

    [Fact]
    public async Task MissingSecondManifestBlocksTheWholeBatchAndCanBeRetriedWithoutReenteringText()
    {
        using var runtime = Open();
        var repository = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync(null, [await WriteSubtitlesAsync()], pasted: "课前笔记");
        var draft = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        var dir = Path.Combine(repository.GetCourseDirectory(draft.CourseId), "sources");
        var last = Path.Combine(dir, draft.SourceIds[1], "source.json");
        var state = page.IngestState!;
        foreach (var id in draft.SourceIds) state.ReplaceText(id, 1, "新内容 " + id);
        state.ConfirmAllEligiblePages();
        File.Move(last, last + ".bak");
        await Assert.ThrowsAsync<InvalidOperationException>(() => page.RunCookAsync(false));
        Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
        Assert.Equal("课前笔记", (await repository.LoadSourceAsync(draft.CourseId, draft.SourceIds[0], Ct))!.Pages[0].Text);
        Assert.False(File.Exists(last));
        Assert.Equal(draft.SourceReview, Assert.Single(await repository.ListPendingRunsAsync(Ct)).SourceReview);
        File.Move(last + ".bak", last);
        await page.RunCookAsync(false);
        Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
        foreach (var id in draft.SourceIds)
            Assert.Equal("新内容 " + id, (await repository.LoadSourceAsync(draft.CourseId, id, Ct))!.Pages[0].Text);
    }

    [Fact]
    public async Task InterruptedStartCanResumeWithoutReplayingTheReviewSave()
    {
        using var runtime = Open();
        var repository = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync("平面几何", []);
        var draft = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        // 让第一条事件无法写入。迁移到 running 已经成功，旧的保存队列不再有权覆盖该记录。
        var events = Path.Combine(RunDirectory(repository, draft), "events.jsonl");
        Directory.CreateDirectory(events);
        await Assert.ThrowsAnyAsync<UnauthorizedAccessException>(() => page.RunCookAsync(false));
        var interrupted = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        Assert.Equal(EndReasons.Running, interrupted.EndReason);
        Assert.Null(interrupted.SourceReview);
        Assert.Null(page.OutlineEditor);
        Assert.True(page.CookState!.CanResume);
        Directory.Delete(events);
        await page.RunCookAsync(false);
        Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
        Assert.Equal(draft.RunId, page.CookState.RunId);
        Assert.Equal(EndReasons.AwaitingOutlineApproval, Assert.Single(await repository.ListPendingRunsAsync(Ct)).EndReason);
    }

    [Fact]
    public async Task PlanningTakesOwnershipBeforePublishingTheFirstEventAndRefusesAStaleRequest()
    {
        using var runtime = Open();
        var repository = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync("平面三角形的内角和", []);
        var draft = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        var sources = page.IngestState!.Sources;
        var runner = runtime.CreateCookOrchestrator(sources);
        var request = new CookPipelineRequest
        {
            CourseId = draft.CourseId, RunId = draft.RunId, Sources = sources,
            CapabilitiesProvider = runtime.BuildCapabilitySnapshot, ExpectedSourceReview = draft.SourceReview
        };
        var next = await SourceReviewStore.SaveAsync(repository, draft, sources, sources[0].SourceId, 1, Ct);
        await Assert.ThrowsAsync<CookRunChangedException>(() => runner.RunAsync(request, Ct));
        var dir = RunDirectory(repository, draft);
        Assert.False(File.Exists(Path.Combine(dir, "events.jsonl")));
        CookRunRecordPayload? whenStarted = null;
        using var started = runtime.EventBus.Subscribe<CookStageEventPayload>(LearnFastDomainConstants.EventChannels.CookStarted, _ =>
            whenStarted = JsonSerializer.Deserialize(File.ReadAllBytes(Path.Combine(dir, "run.json")), Json.CookRunRecordPayload));
        var result = await runner.RunAsync(request with { ExpectedSourceReview = next.Record.SourceReview }, Ct);
        Assert.Equal(EndReasons.AwaitingOutlineApproval, result.EndReason);
        Assert.NotNull(whenStarted);
        Assert.Equal(EndReasons.Running, whenStarted.EndReason);
        Assert.Null(whenStarted.SourceReview);
        Assert.Equal(draft.RunId, whenStarted.RunId);
        Assert.False(whenStarted.OutlineApproved);
        await Assert.ThrowsAsync<CookRunChangedException>(() => runner.RunAsync(request, Ct));
    }

    [Fact]
    public async Task CloseWaitsForConsecutivePageChangesAndKeepsTheLatestCorrection()
    {
        using var runtime = Open();
        var repository = runtime.CourseRepository;
        var prepare = new MainPage { Runtime = runtime };
        await prepare.PrepareMaterialsAsync(null, [await WriteSubtitlesAsync()]);
        var run = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        ChangeRepeatedly(runtime);
        var current = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        Assert.Equal(2, current.SourceReview!.PageNumber);
        Assert.Equal(4, current.SourceReview.Revision);
        var saved = (await repository.LoadSourceAsync(run.CourseId, run.SourceIds[0], Ct))!;
        Assert.Equal(["改动 3", "改动 4"], saved.Pages.Select(p => p.Text));

        static void ChangeRepeatedly(DesktopAppRuntime runtime)
        {
            using var language = AppStrings.PushScopedCulture("zh-Hans");
            using var ui = new InteractionWindow(1280, 920);
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabCourses };
            ui.Mount(page);
            ui.WaitFor(AppStrings.Get("ingest.resume"));
            ui.Click(AppStrings.Get("ingest.resume"));
            ui.WaitFor(AppStrings.Get("ingest.full_text"));
            var review = page.IngestState!;
            for (var i = 1; i <= 4; i++)
            {
                var number = review.SelectedPageNumber = i % 2 == 0 ? 2 : 1;
                review.ReplaceText(review.SelectedSourceId!, number, $"改动 {i}");
                if (i == 4) break;
                page.NavigateTo(MainPage.TabCourses);
                page.NavigateTo(MainPage.TabIngestReview);
            }
        }
    }

    [Fact]
    public async Task ChangesInMultipleOriginalsKeepAllCorrectionsAndInvalidateOnlyThoseSources()
    {
        var files = new[] { await WriteSubtitlesAsync("第一讲"), await WriteSubtitlesAsync("第二讲"), await WriteSubtitlesAsync("第三讲") };
        using var runtime = Open();
        var repository = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync(null, files);
        var draft = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        var root = repository.GetCourseDirectory(draft.CourseId);
        var state = page.IngestState!;
        var ids = draft.SourceIds;
        var removed = new List<string>();
        foreach (var id in ids)
        {
            state.ReplaceText(id, 2, "校对 " + id);
            if (id == ids[^1]) continue;
            var stored = Assert.Single(Directory.GetFiles(Path.Combine(root, "sources", id, "raw")));
            removed.Add(stored);
            File.Delete(stored);
        }
        state.ConfirmAllEligiblePages();
        await page.RunCookAsync(false);
        Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
        Assert.Null(page.OutlineEditor);
        Assert.True(state.Sources[0].OriginalUnavailable);
        Assert.True(state.Sources[1].OriginalUnavailable);
        Assert.False(state.Sources[2].OriginalUnavailable);
        Assert.Equal(2, state.ConfirmedPageCount);
        Assert.False(File.Exists(Path.Combine(RunDirectory(repository, draft), "events.jsonl")));
        for (var i = 0; i < removed.Count; i++) File.Copy(files[i], removed[i]);
        foreach (var id in ids)
        {
            var source = (await repository.LoadSourceAsync(draft.CourseId, id, Ct))!;
            Assert.False(source.OriginalUnavailable);
            Assert.Equal("校对 " + id, source.Pages[1].Text);
            Assert.All(source.Pages, p => Assert.Equal(id == ids[^1] ? Status.Confirmed : Status.PendingCheck, p.Status));
        }
        // 更换原件后用户仍可以明确选择保留正文，并重新确认。前一次保存的失效记录不应影响这次操作。
        foreach (var id in ids.Take(2)) state.DetachUnavailableOriginal(id);
        state.ConfirmAllEligiblePages();
        await page.RunCookAsync(false);
        Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
        Assert.Equal(6, state.ConfirmedPageCount);
    }

    [Theory]
    [InlineData("unknown")]
    [InlineData("higher-source")]
    [InlineData("backup-source")]
    [InlineData("higher-run")]
    [InlineData("course")]
    [InlineData("backup")]
    [InlineData("duplicate")]
    [InlineData("unrelated-run")]
    public async Task DiscardPreservesDirectoriesWithUncertainOwnership(string condition)
    {
        using var runtime = Open();
        var repository = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync(null, [await WriteSubtitlesAsync()]);
        var draft = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        var id = Assert.Single(draft.SourceIds);
        var root = repository.GetCourseDirectory(draft.CourseId);
        var run = Path.Combine(RunDirectory(repository, draft), "run.json");
        var source = Path.Combine(root, "sources", id, "source.json");
        var original = Assert.Single(page.IngestState!.Sources);
        var future = LearnFastDomainConstants.CurrentCourseSchemaVersion + 1;
        switch (condition)
        {
            case "unknown":
                await File.WriteAllTextAsync(Path.Combine(root, "sources", id, "raw", "personal.txt"), "笔记", Ct);
                break;
            case "higher-source":
                await File.WriteAllBytesAsync(source, JsonSerializer.SerializeToUtf8Bytes(original with { SchemaVersion = future }, Json.SourceManifestPayload), Ct);
                break;
            case "backup-source":
                File.Copy(source, source + ".bak");
                await File.WriteAllTextAsync(source, "{", Ct);
                break;
            case "higher-run":
                await File.WriteAllBytesAsync(run, JsonSerializer.SerializeToUtf8Bytes(draft with { SchemaVersion = future }, Json.CookRunRecordPayload), Ct);
                break;
            case "course":
                await File.WriteAllTextAsync(Path.Combine(root, "course.json"), "{}", Ct);
                break;
            case "backup":
                File.Copy(run, run + ".bak");
                await File.WriteAllTextAsync(run, "{", Ct);
                break;
            case "duplicate":
                await File.WriteAllBytesAsync(run, JsonSerializer.SerializeToUtf8Bytes(draft with { SourceIds = [id, id] }, Json.CookRunRecordPayload), Ct);
                break;
            case "unrelated-run":
                var staging = Directory.CreateDirectory(Path.Combine(root, "runs", "tmp-ingest"));
                await File.WriteAllTextAsync(Path.Combine(staging.FullName, "progress"), "other", Ct);
                break;
        }
        var before = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToDictionary(path => path, File.ReadAllBytes);
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => SourceReviewStore.DiscardAsync(repository, draft, Ct));
        if (condition is not ("unknown" or "unrelated-run"))
        {
            if (condition is not ("higher-source" or "backup-source")) Assert.Empty(await repository.ListPendingRunsAsync(Ct));
            await Assert.ThrowsAnyAsync<InvalidOperationException>(() => SourceReviewStore.SaveAsync(repository, draft, [original], id, 2, Ct));
        }
        Assert.Equal(before.Count, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length);
        foreach (var pair in before) Assert.Equal(pair.Value, await File.ReadAllBytesAsync(pair.Key, Ct));
    }

    [Fact]
    public async Task DiscardStillRecognizesDetachedCopiesAfterTheBackupRotatesAndRejectsReplacements()
    {
        using var runtime = Open();
        var repository = runtime.CourseRepository;
        using var draft = new MaterialDraft(repository);
        var file = await WriteSubtitlesAsync();
        var source = Assert.Single(await runtime.Materials.ReadAsync(draft.Id, [file], 1, cancellationToken: Ct));
        var id = source.SourceId;
        var root = repository.GetCourseDirectory(draft.Id);
        var folder = Path.Combine(root, "sources", id);
        var raw = Assert.Single(Directory.GetFiles(Path.Combine(folder, "raw")));
        var crop = Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "crops")).FullName, "diagram.png");
        BgrImageEncoder.SaveBgr24AsPng(new byte[12], 2, 2, 6, crop);
        var image = await File.ReadAllBytesAsync(crop, Ct);
        var page = source.Pages[0] with { FigureRegions = [new("fig", [.1, .1, .6, .6], "crops/diagram.png")] };
        source = source with { Pages = [page, source.Pages[1]] };
        await repository.SaveSourceAsync(draft.Id, source, Ct);
        var run = await draft.PrepareReviewAsync([source], LearnFastDomainConstants.CourseScales.Compact, null, Ct);
        draft.KeepAsNewCourse();
        var review = new IngestReviewState([source]);
        review.MarkOriginalUnavailable(id);
        review.DetachUnavailableOriginal(id);
        review.RemoveRegion(id, 1, ReviewRegionKind.Figure, "fig");
        for (var i = 0; i < 3; i++)
        {
            review.ReplaceText(id, 1, $"校对 {i}");
            run = (await SourceReviewStore.SaveAsync(repository, run, review.Sources, id, 1, Ct)).Record;
        }
        var current = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        var prior = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(Path.Combine(folder, "source.json.bak"), Ct), Json.SourceManifestPayload)!;
        Assert.Null(prior.Original);
        Assert.Empty(prior.Pages[0].FigureRegions);
        await File.WriteAllTextAsync(crop, "新放入的文件", Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SourceReviewStore.DiscardAsync(repository, current, Ct));
        Assert.Equal("新放入的文件", await File.ReadAllTextAsync(crop, Ct));
        await File.WriteAllBytesAsync(crop, image, Ct);
        await File.WriteAllTextAsync(raw, "其他字幕", Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => SourceReviewStore.DiscardAsync(repository, current, Ct));
        Assert.Equal("其他字幕", await File.ReadAllTextAsync(raw, Ct));
        File.Copy(file, raw, overwrite: true);
        await SourceReviewStore.DiscardAsync(repository, current, Ct);
        Assert.False(Directory.Exists(root));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task ForeignLinkAndASecondDraftAreNeverRemovedWithTheFirstDraft()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var runtime = Open();
        var repository = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync(null, [], pasted: "第一份");
        var first = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        await page.PrepareMaterialsAsync(null, [], pasted: "另一份");
        var second = Assert.Single(await repository.ListPendingRunsAsync(Ct), r => r.CourseId != first.CourseId);
        var root = repository.GetCourseDirectory(first.CourseId);
        var alias = Path.Combine(root, "sources", first.SourceIds[0], "link");
        Directory.CreateSymbolicLink(alias, repository.GetCourseDirectory(second.CourseId));
        await Assert.ThrowsAsync<InvalidOperationException>(() => SourceReviewStore.DiscardAsync(repository, first, Ct));
        Directory.Delete(alias);
        await SourceReviewStore.DiscardAsync(repository, first, Ct);
        Assert.False(Directory.Exists(root));
        Assert.Equal(second.CourseId, Assert.Single(await repository.ListPendingRunsAsync(Ct)).CourseId);
        Assert.Equal("另一份", (await repository.LoadSourceAsync(second.CourseId, second.SourceIds[0], Ct))!.Pages[0].Text);
    }

    [Fact]
    public async Task CancelBeforeUiAcceptanceAndLateRestoreCannotPublishOrReopenTheDraft()
    {
        var callbacks = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var runtime = Open(callbacks.Enqueue);
        var repository = runtime.CourseRepository;
        var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabNewCourse };
        await page.PrepareMaterialsAsync(null, [], pasted: "尚未交给界面");
        Assert.Empty(await repository.ListPendingRunsAsync(Ct));
        page.CancelMaterialRead();
        Assert.Empty(Directory.EnumerateDirectories(repository.CoursesDirectory));
        while (callbacks.TryDequeue(out var callback)) callback();
        Assert.Null(page.IngestState);
        Assert.Empty(Directory.EnumerateDirectories(repository.CoursesDirectory));

        using var isolated = Open();
        var other = new MainPage { Runtime = isolated };
        await other.PrepareMaterialsAsync(null, [], pasted: "已经交给界面");
        var saved = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        page.NavigateTo(MainPage.TabCourses);
        await page.RestoreCookAsync(saved);
        Assert.False(callbacks.IsEmpty);
        page.NavigateTo(MainPage.TabSettings);
        page.NavigateTo(MainPage.TabCourses);
        while (callbacks.TryDequeue(out var callback)) callback();
        Assert.Equal(MainPage.TabCourses, page.ActiveTabId);
        Assert.Null(page.IngestState);
        Assert.Null(page.CookState);
    }

    [Fact]
    public async Task RevisionRejectsOldEditsAndDiscardEvenWhenTheCursorHasNotMoved()
    {
        using var runtime = Open();
        var repository = runtime.CourseRepository;
        var first = new MainPage { Runtime = runtime };
        await first.PrepareMaterialsAsync(null, [], pasted: "原文");
        var draft = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        var id = Assert.Single(draft.SourceIds);
        var edit = first.IngestState!;
        var old = Assert.Single(edit.Sources);
        edit.ReplaceText(id, 1, "新校对");
        var save = await SourceReviewStore.SaveAsync(repository, draft, edit.Sources, id, 1, Ct);
        Assert.Empty(save.ChangedOriginals);
        await Assert.ThrowsAsync<CookRunChangedException>(() => SourceReviewStore.SaveAsync(repository, draft, [old], id, 1, Ct));
        await Assert.ThrowsAsync<CookRunChangedException>(() => SourceReviewStore.DiscardAsync(repository, draft, Ct));
        Assert.Equal("新校对", (await repository.LoadSourceAsync(draft.CourseId, id, Ct))!.Pages[0].Text);
        await SourceReviewStore.DiscardAsync(repository, save.Record, Ct);
        Assert.Empty(await repository.ListPendingRunsAsync(Ct));
        await Assert.ThrowsAsync<CookRunChangedException>(() => SourceReviewStore.SaveAsync(repository, save.Record, [old], id, 1, Ct));
        Assert.Empty(Directory.EnumerateDirectories(repository.CoursesDirectory));
    }

    [Theory]
    [InlineData("zh-Hans", true)]
    [InlineData("en", false)]
    [InlineData("ja", true)]
    [InlineData("ko", false)]
    public async Task DiscardRequiresConfirmationAndLeavesExternalFilesInPlace(string culture, bool fileBased)
    {
        var file = await WriteSubtitlesAsync();
        var before = await File.ReadAllBytesAsync(file, Ct);
        using var runtime = Open();
        var page = new MainPage { Runtime = runtime };
        await page.PrepareMaterialsAsync(null, fileBased ? [file] : [], pasted: fileBased ? null : "课堂补充");
        var repository = runtime.CourseRepository;
        var draft = Assert.Single(await repository.ListPendingRunsAsync(Ct));
        var root = repository.GetCourseDirectory(draft.CourseId);
        VerifyDiscard(runtime, root, culture);
        Assert.False(Directory.Exists(root));
        Assert.Empty(Directory.GetDirectories(repository.CoursesDirectory));
        Assert.Empty(await repository.ListPendingRunsAsync(Ct));
        Assert.Equal(before, await File.ReadAllBytesAsync(file, Ct));

        static void VerifyDiscard(DesktopAppRuntime runtime, string root, string culture)
        {
            using var language = AppStrings.PushScopedCulture(culture);
            using var ui = new InteractionWindow(1280, 900);
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabCourses, InitialLanguage = culture };
            ui.Mount(page);
            ui.WaitFor(AppStrings.Get("ingest.resume"));
            ui.Click(AppStrings.Get("ingest.resume"));
            ui.WaitFor(AppStrings.Get("ingest.full_text"));
            ui.Type(AppStrings.Get("ingest.full_text"), "附注");
            page.NavigateTo(MainPage.TabCourses);
            ui.Frame();
            ui.Click(AppStrings.Get("ingest.discard_draft"));
            Assert.True(Directory.Exists(root));
            Assert.True(ui.Has(AppStrings.Get("ingest.discard_hint")));
            ui.Capture($"source-review-discard-{culture}");
            ui.Click(AppStrings.Get("cook.cancel"));
            Assert.True(ui.Has(AppStrings.Get("ingest.resume")));
            Assert.True(Directory.Exists(root));
            ui.Click(AppStrings.Get("ingest.discard_draft"));
            ui.Click(AppStrings.Get("ingest.discard_confirm"));
            var resume = AppStrings.Get("ingest.resume");
            // Frame 在呈现之后还会派发后台回调。状态可能在这一帧末尾清空，下一帧才移除旧按钮。
            var limit = Environment.TickCount64 + 10000;
            while ((page.IngestState is not null || ui.Has(resume)) && Environment.TickCount64 < limit)
            {
                TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
                Thread.Yield();
                ui.Frame();
            }
            Assert.Null(page.IngestState);
            Assert.Null(page.CookState);
            Assert.False(ui.Has(resume));
        }
    }

    [Fact]
    public async Task ClosingImmediatelyKeepsEditsAndOriginalPageWithoutStartingThePlanner()
    {
        var file = await WriteSubtitlesAsync();
        var exam = DateOnly.FromDateTime(DateTime.Today).AddDays(7);
        CookRunRecordPayload draft;
        string second;
        using (var runtime = Open())
        {
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabNewCourse };
            await page.PrepareMaterialsAsync(null, [file], StudyDate.Write(exam), pasted: "补充阅读");
            var state = Assert.IsType<IngestReviewState>(page.IngestState);
            Assert.Equal(2, state.Sources.Count);
            Assert.Equal(2, state.Sources[1].Pages.Count);
            second = state.Sources[1].SourceId;
            Assert.False(state.CanEnterPlanning());
            await page.RunCookAsync(false);
            Assert.Empty(runtime.CourseRepository.ListCourseIds());
            draft = Assert.Single(await runtime.CourseRepository.ListPendingRunsAsync(Ct));
            Assert.Equal(EndReasons.AwaitingSourceReview, draft.EndReason);
            Assert.Equal(page.CookState!.RunId, draft.RunId);
            Assert.Equal(exam, draft.ExamDate);
            Assert.Null(draft.ApprovedOutline);
            Assert.Equal(["run.json"], Directory.GetFiles(RunDirectory(runtime.CourseRepository, draft)).Select(Path.GetFileName));
        }

        File.Delete(file);
        using (var runtime = Open()) EditAndClose(runtime);
        using (var runtime = Open())
        {
            var repository = runtime.CourseRepository;
            var saved = Assert.Single(await repository.ListPendingRunsAsync(Ct));
            Assert.Equal(draft.RunId, saved.RunId);
            Assert.Equal(exam, saved.ExamDate);
            Assert.Equal(second, saved.SourceReview!.SourceId);
            Assert.Equal(2, saved.SourceReview.PageNumber);
            Assert.True(saved.SourceReview.Revision > 0);
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabCourses };
            // 列表中保存前的条目也应加载当前版本。
            await page.RestoreCookAsync(draft);
            var review = Assert.IsType<IngestReviewState>(page.IngestState);
            Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
            Assert.Equal(second, review.SelectedSourceId);
            Assert.Equal(2, review.SelectedPageNumber);
            Assert.Equal([2, 1], review.SelectedSource!.Pages.Select(p => p.PageNumber));
            Assert.Contains("校对完成", review.EditorText, StringComparison.Ordinal);
            Assert.Equal(Status.PendingCheck, review.SelectedPage!.Status);
            Assert.Equal(Status.Excluded, review.SelectedSource.Pages[1].Status);
            Assert.Single(review.Sources[0].Pages, page => page.Status == Status.Confirmed);
            Assert.False(review.SelectedSource.OriginalUnavailable);
            var dir = RunDirectory(repository, saved);
            Assert.False(File.Exists(Path.Combine(dir, "events.jsonl")));
            Assert.False(File.Exists(Path.Combine(dir, "usage.json")));
            review.ConfirmAllEligiblePages();
            await page.RunCookAsync(false);
            Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
            var plan = Assert.Single(await repository.ListPendingRunsAsync(Ct));
            Assert.Equal(draft.RunId, plan.RunId);
            Assert.Equal(EndReasons.AwaitingOutlineApproval, plan.EndReason);
            Assert.Null(plan.SourceReview);
            Assert.Null(plan.ReviewAttachments);
            Assert.False(plan.OutlineApproved);
            Assert.Equal(exam, plan.ExamDate);
            var first = JsonSerializer.Deserialize(File.ReadLines(Path.Combine(dir, "events.jsonl")).First(), Json.CookEventLogEntryPayload);
            Assert.Equal("started", first!.Kind);
            Assert.Equal(1, first.Sequence);
            await Assert.ThrowsAsync<CookRunChangedException>(() => SourceReviewStore.DiscardAsync(repository, saved, Ct));
            await Assert.ThrowsAsync<CookRunChangedException>(() => SourceReviewStore.SaveAsync(repository, saved, [], second, 1, Ct));
            Assert.Equal(plan.EndReason, Assert.Single(await repository.ListPendingRunsAsync(Ct)).EndReason);
        }

        static void EditAndClose(DesktopAppRuntime runtime)
        {
            using var language = AppStrings.PushScopedCulture("zh-Hans");
            using var ui = new InteractionWindow(1360, 960);
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabCourses, SoftwareMode = true };
            ui.Mount(page);
            ui.WaitFor(AppStrings.Get("ingest.resume"));
            ui.Capture("source-review-draft-zh-Hans");
            ui.Click(AppStrings.Get("ingest.resume"));
            ui.WaitFor(AppStrings.Get("ingest.full_text"));
            var state = Assert.IsType<IngestReviewState>(page.IngestState);
            ui.Click(AppStrings.Get("ingest.confirm_page"));
            var file = state.Sources[1];
            ui.Click(SourceLabel.Location(SourceEvidence.Locate(file, file.Pages[0])));
            ui.Click(AppStrings.Get("ingest.exclude"));
            ui.Click(SourceLabel.Location(SourceEvidence.Locate(file, file.Pages[1])));
            ui.Click(AppStrings.Get("ingest.move_up"));
            ui.Type(AppStrings.Get("ingest.full_text"), "校对完成");
            Assert.Contains("校对完成", state.EditorText, StringComparison.Ordinal);
            // 不等定时保存，销毁窗口必须排空最后一次修改。
        }
    }

    [Theory]
    [InlineData(1360, 960, 183)]
    [InlineData(420, 920, 200)]
    public void RestoredSelectionIsVisibleInTheVirtualListAndDoesNotPullTheUserBack(int width, int height, int number)
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        using var ui = new InteractionWindow(width, height);
        var state = new IngestReviewState([new()
        {
            SourceId = "notes", Title = "资料", SourceKind = LearnFastDomainConstants.SourceKinds.Pdf, RawSha256 = "hash",
            Pages = Enumerable.Range(1, 200).Select(n => new SourcePagePayload
            {
                PageNumber = n, Text = $"练习 {n}", Lines = [new($"练习 {n}", [.1, .2, .65, .2], n % 3 == 0 ? .6 : 1)]
            }).ToArray()
        }]) { SelectedPageNumber = number };
        state.MovePageOrder("notes", number, -1);
        var page = new MainPage { InitialTab = MainPage.TabIngestReview, IngestState = state,
            Viewport = ui.Layout.Viewport, SoftwareMode = true };
        ui.Mount(page);
        ui.Frame();
        ui.Frame();
        var label = AppStrings.Format("ingest.page_item", number);
        var rect = ui.Bounds(label);
        var list = InteractionWindow.VerticalScrollContainer(ui.Host.Root.Accessibility.FindFirstByName(label)!.Element);
        var bounds = list.GetBoundingClientRect();
        Assert.InRange(rect.Center.Y, bounds.Top, bounds.Bottom);
        ui.Click(label);
        Assert.Equal(number, state.SelectedPageNumber);
        list.ScrollController.JumpTo(0, 0);
        ui.Frame();
        ui.Frame();
        Assert.True(ui.Has(AppStrings.Format("ingest.page_item", 1)));
        Assert.False(ui.Has(label));
        Assert.Equal(number, state.SelectedPageNumber);
    }
}
