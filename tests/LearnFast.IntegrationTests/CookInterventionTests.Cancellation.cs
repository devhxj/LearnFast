using System.Text.Json;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Serialization;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using End = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.IntegrationTests;

public sealed partial class CookInterventionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EndFromPanelOrLibraryKeepsReadyTopicsAndClosesOnlyThisRun(bool monitor)
    {
        using var app = Open();
        var repo = app.CourseRepository;
        string? blocked = null;
        var probe = new Probe(app, (submit, topic) => submit == "submit_lesson" && (blocked ??= topic) == topic ? End.Timeout : null);
        var request = await SeedAsync(app);
        var result = await probe.Runner.RunAsync(request, Ct);
        var snapshot = result.Checkpoint!;
        var run = snapshot.Record;
        var ready = run.ReadyTopicIds![0];
        Assert.Equal(2, result.TopicsReady);
        var directory = repo.GetCourseDirectory(run.CourseId);
        var path = Path.Join(directory, "runs", run.RunId);
        var log = Path.Join(path, "events.jsonl");
        var before = await File.ReadAllLinesAsync(log, Ct);
        var budget = await File.ReadAllBytesAsync(Path.Join(path, "usage.json"), Ct);
        var manifest = await File.ReadAllBytesAsync(Path.Join(directory, "course.json"), Ct);
        var progress = (await repo.LoadProgressAsync(run.CourseId, Ct)) with { LastTopicId = ready, TotalAttempts = 5 };
        await repo.SaveProgressAsync(run.CourseId, progress, Ct);
        Task PrepareEdit() => app.CourseEdits.CreatePlanAsync(run.CourseId, "补一道题", ready, cancellationToken: Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(PrepareEdit);
        var copies = new List<CookStageEventPayload>();
        using var subscription = app.EventBus.Subscribe<CookStageEventPayload>(LearnFastDomainConstants.EventChannels.CookCancelled, copies.Add);
        var source = Path.Join(directory, "sources", "seed", "source.json");
        if (!monitor) File.Move(source, source + ".moved");

        using (var lang = AppStrings.PushScopedCulture("zh-Hans"))
        using (var ui = new InteractionWindow(1440, 1024))
        {
            var page = new MainPage { Runtime = app, InitialTab = MainPage.TabCourses };
            ui.Mount(page);
            var resume = $"{AppStrings.Get("cook.resume")} · {run.ApprovedOutline!.CourseTitle}";
            ui.WaitFor(resume);
            if (monitor)
            {
                ui.Click(resume);
                ui.WaitFor(AppStrings.Get("cook.retry_units"));
            }
            ui.Click(AppStrings.Get("cook.end"));
            Assert.True(ui.Has(AppStrings.Get("cook.end_hint")));
            ui.Click(AppStrings.Get("cook.keep"));
            Assert.False(ui.Has(AppStrings.Get("cook.end_confirm")));
            Assert.Equal(before, File.ReadAllLines(log));
            ui.Click(AppStrings.Get("cook.end"));
            ui.Click(AppStrings.Get("cook.end_confirm"));
            ui.WaitFor(AppStrings.Get("cook.cancelled"));
            Assert.False(ui.Has(AppStrings.Get("cook.end")));
            Assert.False(ui.Has(resume));
            if (monitor)
            {
                Assert.Equal(End.Cancelled, page.CookState!.EndReason);
                Assert.True(page.CookState.CanOpenTopicForEarlyStudy(ready));
                Assert.True(ui.Has(AppStrings.Get("cook.learn_now")));
                Assert.False(ui.Has(AppStrings.Get("cook.retry_units")));
            }
        }
        if (!monitor)
        {
            Assert.False(File.Exists(source));
            File.Move(source + ".moved", source);
        }
        Assert.Empty(await repo.ListPendingRunsAsync(Ct));
        Assert.False(await repo.HasPendingWritingAsync(run.CourseId, Ct));
        var closed = Assert.Single(copies);
        Assert.Equal((run.RunId, End.Cancelled, 2, 3), (closed.RunId, closed.Status, closed.CompletedUnits, closed.TotalUnits));
        var after = await File.ReadAllLinesAsync(log, Ct);
        Assert.Equal(before, after[..^1]);
        var entry = JsonSerializer.Deserialize(after[^1], ContractsJsonContext.Default.CookEventLogEntryPayload)!;
        Assert.Equal(after.Length, entry.Sequence);
        Assert.Equal(closed, JsonSerializer.Deserialize(entry.PayloadJson, ContractsJsonContext.Default.CookStageEventPayload));
        var replay = new CookPanelState();
        replay.ReplayEventsJsonl(after);
        Assert.Equal(End.Cancelled, replay.EndReason);
        Assert.Equal(budget, await File.ReadAllBytesAsync(Path.Join(path, "usage.json"), Ct));
        Assert.Equal(manifest, await File.ReadAllBytesAsync(Path.Join(directory, "course.json"), Ct));
        var course = await CourseWorkspace.OpenAsync(app, run.CourseId, DateTimeOffset.UtcNow);
        Assert.Equal(ready, course.Study!.Topic.TopicId);
        Assert.Equal(5, course.Progress.TotalAttempts);
        Assert.Equal(2, course.Topics.Count);
        await PrepareEdit();
        await Assert.ThrowsAsync<CookRunChangedException>(() => snapshot.CancelAsync(repo, app.EventBus, Ct));
        var replayRunner = new Probe(app);
        await Assert.ThrowsAsync<CookRunChangedException>(() => replayRunner.Runner.RunAsync(request, Ct));
        Assert.Empty(replayRunner.Requests);
        Assert.Equal(after, await File.ReadAllLinesAsync(log, Ct));
        Assert.Single(copies);
    }

    [Fact]
    public async Task EndRejectsFirstReviewAndStaleOutlineThenEndsWithoutReplanning()
    {
        using var app = Open();
        var repo = app.CourseRepository;
        var page = new MainPage { Runtime = app };
        await page.PrepareMaterialsAsync("三角函数", []);
        var review = Assert.Single(await repo.ListPendingSnapshotsAsync(Ct));
        await Assert.ThrowsAsync<CookRunChangedException>(() => review.CancelAsync(repo, app.EventBus, Ct));
        await page.RunCookAsync(false);
        var snapshot = Assert.Single(await repo.ListPendingSnapshotsAsync(Ct));
        Assert.Equal(End.AwaitingOutlineApproval, snapshot.Record.EndReason);
        var run = snapshot.Record;
        var path = Path.Join(repo.GetCourseDirectory(run.CourseId), "runs", run.RunId);
        var log = Path.Join(path, "events.jsonl");
        var before = await File.ReadAllLinesAsync(log, Ct);
        var revision = LearnFast.Core.Cook.OutlineApproval.RevisionOf(run.UnitReuseKeys["plan"], run.ApprovedOutline);
        var newer = await snapshot.SaveOutlineEditsAsync(repo,
            new(revision!, "改过标题", run.ApprovedOutline!.Topics, false, run.ScaleTier), Ct);
        await Assert.ThrowsAsync<CookRunChangedException>(() => snapshot.CancelAsync(repo, app.EventBus, Ct));
        Assert.Equal(before, await File.ReadAllLinesAsync(log, Ct));
        File.Delete(Path.Join(path, "usage.json"));
        var closed = await newer.CancelAsync(repo, app.EventBus, Ct);
        Assert.True(closed.EventRecorded);
        Assert.Equal(End.Cancelled, closed.Record.EndReason);
        Assert.Null(closed.Record.OutlineEdits);
        Assert.False(File.Exists(Path.Join(path, "usage.json")));
        Assert.Equal(before.Length + 1, (await File.ReadAllLinesAsync(log, Ct)).Length);
        Assert.Empty(repo.ListCourseIds());
        Assert.Empty(await repo.ListPendingRunsAsync(Ct));
    }

    [Fact]
    public async Task EndingCannotUseBackupAsProofOfTheSelectedVersion()
    {
        using var app = Open();
        var repo = app.CourseRepository;
        var probe = new Probe(app);
        var result = await probe.Runner.RunAsync((await SeedAsync(app)) with { OutlineApproved = false }, Ct);
        var snapshot = result.Checkpoint!;
        var path = Path.Join(repo.GetCourseDirectory(snapshot.Record.CourseId), "runs", snapshot.Record.RunId, "run.json");
        File.Copy(path, path + ".bak", overwrite: true);
        await File.WriteAllTextAsync(path, "{", Ct);
        await Assert.ThrowsAsync<CookRunChangedException>(() => snapshot.CancelAsync(repo, app.EventBus, Ct));
        Assert.Equal("{", await File.ReadAllTextAsync(path, Ct));
    }

    [Fact]
    public async Task CorruptLogNeverReopensCancelledRunOrOverwritesEventHistory()
    {
        using var app = Open();
        var repo = app.CourseRepository;
        var probe = new Probe(app);
        var result = await probe.Runner.RunAsync((await SeedAsync(app)) with { OutlineApproved = false }, Ct);
        var snapshot = result.Checkpoint!;
        var path = Path.Join(repo.GetCourseDirectory(snapshot.Record.CourseId), "runs", snapshot.Record.RunId, "events.jsonl");
        await File.AppendAllTextAsync(path, "{", Ct);
        var before = await File.ReadAllBytesAsync(path, Ct);
        var cancelled = await snapshot.CancelAsync(repo, app.EventBus, Ct);
        Assert.False(cancelled.EventRecorded);
        Assert.Equal(before, await File.ReadAllBytesAsync(path, Ct));
        Assert.Empty(await repo.ListPendingRunsAsync(Ct));
        Assert.Single(probe.Requests);
    }
}
