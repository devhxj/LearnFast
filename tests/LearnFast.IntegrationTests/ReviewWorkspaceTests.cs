using System.Text;
using System.Text.Json;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Scheduling;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class ReviewWorkspaceTests
{
    private const string Course = BuiltinSampleCourseFactory.SampleCourseId;
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ClosingImmediatelyAfterRapidReviewAndUndoFinishesQueuedWritesInOrder()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-review-close-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "config"), dir.FullName,
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            await BuiltinSampleCourseFactory.SaveIntoRepositoryAsync(runtime.CourseRepository, Ct);
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabReview };
            await page.OpenCourseAsync(Course, MainPage.TabReview);
            var review = Assert.IsType<ReviewSessionState>(page.ReviewState);
            var first = review.CurrentState;
            using (var window = new InteractionWindow(1024, 800))
            {
                window.Mount(page);
                for (var i = 0; i < 4; i++)
                {
                    Assert.True(page.HandleShortcut(" ", false));
                    Assert.True(page.HandleShortcut("3", false));
                    Assert.True(page.HandleShortcut("z", false));
                }
            }

            // 直接读取文件，不能通过再次打开课程或等待仓储锁顺带等到写入结束。
            var folder = runtime.CourseRepository.GetCourseDirectory(Course);
            var logs = File.ReadAllLines(Path.Join(folder, "reviews.jsonl"));
            Assert.Equal(8, logs.Length);
            for (var i = 0; i < logs.Length; i++)
                Assert.Equal(i % 2 == 1, JsonSerializer.Deserialize(logs[i], ContractsJsonContext.Default.ReviewLogEntryPayload)!.IsUndo);
            var saved = JsonSerializer.Deserialize(File.ReadAllBytes(Path.Join(folder, "reviews.json")),
                ContractsJsonContext.Default.ReviewsSnapshotPayload);
            Assert.Equal(first, saved!.Cards[first!.CardId]);
            Assert.Empty((await runtime.CourseRepository.LoadProgressAsync(Course, Ct)).TopicMastery);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task LateAutomaticRestoreNeverReplacesExplicitCourseSelection()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-selection-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "config"), dir.FullName,
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            await BuiltinSampleCourseFactory.SaveIntoRepositoryAsync(runtime.CourseRepository, Ct);
            await runtime.CourseRepository.SaveManifestAsync(new() { Id = "other", Title = "Other" }, cancellationToken: Ct);
            var page = new MainPage { Runtime = runtime };
            var selected = page.OpenCourseAsync(Course, MainPage.TabReview);
            await page.OpenCourseAsync("other", null);
            await selected;
            Assert.Equal(Course, page.ActiveCourseId);
            Assert.Equal(MainPage.TabReview, page.ActiveTabId);
            await page.OpenCourseAsync("other", MainPage.TabReview);
            Assert.Equal("other", page.ActiveCourseId);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task DueMinuteReopenAndUndoPersistExactSnapshotAndTransferNoPracticeAttempts()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-review-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "config"), dir.FullName,
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            await BuiltinSampleCourseFactory.SaveIntoRepositoryAsync(runtime.CourseRepository, Ct);
            var course = await CourseWorkspace.OpenAsync(runtime, Course, Now);
            var state = course.Review;
            state.SetDailyLimit(1, Now);
            await course.SaveReviewAsync();
            var file = Path.Combine(runtime.CourseRepository.GetCourseDirectory(Course), "reviews.json");
            var original = await File.ReadAllBytesAsync(file, Ct);
            var topic = state.CurrentCard!.TopicId;
            await course.SaveReviewAsync(state.RateCurrent(1, Now));
            Assert.Equal(1, course.Progress.TopicMastery[topic].FlashcardEvidenceCount);
            Assert.Equal(0, course.Progress.TotalAttempts);
            var reopened = await CourseWorkspace.OpenAsync(runtime, Course, Now.AddSeconds(59));
            Assert.Null(reopened.Review.CurrentCard);
            Assert.Equal(1, reopened.Review.StudiedToday);
            Assert.True(reopened.Review.Advance(Now.AddMinutes(1)));
            Assert.Equal("learning", reopened.Review.CurrentState!.State);
            Assert.Equal(1, reopened.Review.RemainingCount);
            state.Advance(Now.AddMinutes(1));
            await course.SaveReviewAsync(state.UndoLast(Now.AddMinutes(1)));
            Assert.Equal(original, await File.ReadAllBytesAsync(file, Ct));
            Assert.Empty((await runtime.CourseRepository.LoadProgressAsync(Course, Ct)).TopicMastery);
            Assert.Equal(1, state.RemainingCount);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task PersonalFitReadsAcrossBuffersAndAppliesOnlyToFutureReviewsEvenAfterReopen()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-decay-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "config"), dir.FullName,
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var repo = runtime.CourseRepository;
            await BuiltinSampleCourseFactory.SaveIntoRepositoryAsync(repo, Ct);
            var course = await CourseWorkspace.OpenAsync(runtime, Course, Now);
            var original = course.Review.CurrentState! with
            {
                State = "review", Stability = 2, Difficulty = 5, DueUtc = Now, LastReviewUtc = Now.AddDays(-30)
            };
            var input = course.Review.Snapshot;
            input.Cards[original.CardId] = original;
            await repo.SaveReviewsAsync(Course, input, cancellationToken: Ct);
            var log = Path.Combine(repo.GetCourseDirectory(Course), "reviews.jsonl");
            var scheduler = new Fsrs6Scheduler();
            var entry = scheduler.Review(original, 3, Now, "done").Log;
            var lines = Enumerable.Range(0, 180).Select(i => JsonSerializer.Serialize(entry with { EntryId = $"条目{i}" },
                ContractsJsonContext.Default.ReviewLogEntryPayload));
            await File.WriteAllTextAsync(log, string.Join("\r\n", lines), Encoding.UTF8, Ct);
            var fit = await course.FitReviewsAsync();
            Assert.True(fit.Succeeded);
            Assert.False(fit.UsedDefaultWeights);
            Assert.Equal(180, fit.SampleCount);
            course = await CourseWorkspace.OpenAsync(runtime, Course, Now);
            course.Review.SetPersonalDecay(fit.FittedWeights[20], Now);
            await course.SaveReviewAsync();
            course = await CourseWorkspace.OpenAsync(runtime, Course, Now);
            Assert.Equal(fit.FittedWeights[20], course.Review.PersonalDecay);
            Assert.Equal(original, course.Review.CurrentState);
            var expected = Fsrs6Scheduler.ForPersonalDecay(fit.FittedWeights[20]).Review(original, 3, Now, "pers").Next;
            Assert.NotEqual(entry.After.Stability, expected.Stability);
            Assert.Equal(expected, course.Review.RateCurrent(3, Now)!.After);
            course.Review.UndoLast(Now);
            course.Review.SetPersonalDecay(null, Now);
            await course.SaveReviewAsync();
            course = await CourseWorkspace.OpenAsync(runtime, Course, Now);
            Assert.Null(course.Review.PersonalDecay);
            Assert.Equal(entry.After, course.Review.RateCurrent(3, Now)!.After);
            await File.WriteAllTextAsync(log, new string(' ', 65537), Ct);
            await Assert.ThrowsAsync<InvalidDataException>(() => course.FitReviewsAsync());
            await File.WriteAllTextAsync(log, "null\n", Ct);
            await Assert.ThrowsAsync<InvalidDataException>(() => course.FitReviewsAsync());
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void HeadlessHidesEachBlankAndCitationBeforeRevealingAnswerAndResetsWhenUndone()
    {
        using var culture = AppStrings.PushScopedCulture("en");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1180, 1100) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var topic = Assert.Single(topics, t => t.Cards.Any(c => c.Cloze is not null));
        var card = Assert.Single(topic.Cards);
        var state = new ReviewSessionState(new Dictionary<string, CardPayload> { [card.Id] = card },
            new() { Cards = new() { [card.Id] = new() { CardId = card.Id } } }, new Fsrs6Scheduler());
        state.LoadDailyQueue(Now, CourseWorkspace.LocalDate(Now));
        var page = new MainPage { InitialTab = MainPage.TabReview, ReviewState = state,
            StudyState = new StudyPageState(manifest, topic, topic.Lessons[0]) };
        host.Mount(page);
        host.RunFrame();
        var citation = manifest.Citations[card.Refs[0]];
        var sourceLabel = SourceLabel.Format(citation.SourceId, citation.Locator);
        for (var i = 0; i <= 2; i++)
        {
            Assert.NotNull(host.Root.Accessibility.FindFirstByName(FlashcardContent.Sentence(card, i)));
            Assert.Null(host.Root.Accessibility.FindFirstByName(sourceLabel));
            Assert.Null(host.Root.Accessibility.FindFirstByName(card.BackMedia!.Latex!));
            Assert.False(page.HandleShortcut("4", false));
            Assert.True(page.HandleShortcut(" ", false));
            host.RunFrame();
        }
        Assert.True(state.ShowingBack);
        Assert.NotNull(host.Root.Accessibility.FindFirstByName(sourceLabel));
        Assert.NotNull(host.Root.Accessibility.FindFirstByName(card.BackMedia!.Latex!));
        Assert.True(page.HandleShortcut("4", false));
        Assert.True(page.HandleShortcut("z", false));
        host.RunFrame();
        Assert.False(state.ShowingBack);
        Assert.Equal(0, state.Revealed);
        Assert.Null(state.ActiveCitationId);
    }

    [Fact]
    public void HeadlessEditsLimitAndFreeCountAndDoesNotBlindRate()
    {
        using var culture = AppStrings.PushScopedCulture("en");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1180, 1100) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var cards = Enumerable.Range(1, 3).Select(i => new CardPayload { Id = $"n{i}", Front = $"Q{i}", Back = $"A{i}", TopicId = "t" })
            .ToDictionary(c => c.Id);
        var state = new ReviewSessionState(cards, new() { Cards = cards.Keys.ToDictionary(k => k, k => new FsrsCardStatePayload { CardId = k }) },
            new Fsrs6Scheduler());
        state.LoadDailyQueue(Now, CourseWorkspace.LocalDate(Now));
        var page = new MainPage { InitialTab = MainPage.TabReview, ReviewState = state };
        host.Mount(page);
        Frame();
        Assert.False(page.HandleShortcut("3", false));
        Assert.Equal(3, state.RemainingCount);
        Change("review.limit", "0");
        Click("review.set_limit");
        Assert.Equal(0, state.DailyLimit);
        Assert.Null(state.CurrentCard);
        Change("review.free_count", "2");
        Click("review.free_mode");
        Assert.True(state.IsFree);
        Assert.Equal(2, state.RemainingCount);
        Click("review.back_daily");
        Assert.False(state.IsFree);
        Assert.Null(state.CurrentCard);

        void Change(string key, string value)
        {
            var input = Assert.Single(host.Root.Accessibility.FindByName(AppStrings.Get(key)).Select(node => node.Element).OfType<InputElement>());
            input.Focus();
            input.SelectAll();
            window.SendText(value);
            Frame();
            Assert.Equal(value, input.Value);
        }

        void Frame()
        {
            platform.RunFrame();
            host.RunFrame();
        }

        void Click(string key)
        {
            var box = host.Root.Accessibility.FindFirstByName(AppStrings.Get(key))!.Element.GetBoundingClientRect();
            var point = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(20)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(40)));
            Frame();
        }
    }
}
