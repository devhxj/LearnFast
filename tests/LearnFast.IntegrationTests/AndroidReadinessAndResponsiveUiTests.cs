using System.Text;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Grading;
using LearnFast.Core.Layout;
using LearnFast.Core.Scheduling;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Editing;
using LearnFast.Infrastructure.History;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>
/// 验证跨平台 Android 适配基础设施（无 LibGit2Sharp 快照历史、进程内受控读取器）以及手机/平板/桌面多形态无头渲染。
/// </summary>
public sealed class AndroidReadinessAndResponsiveUiTests
{
    [Fact]
    public async Task FileSnapshotCourseHistoryService_SupportsCommitsDiffsIgnoreRulesAndCourseEditUndo()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-android-history-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var history = new FileSnapshotCourseHistoryService();
            var grading = new GradingEngine();

            await BuiltinSampleCourseFactory.SaveIntoRepositoryAsync(repo, ct);
            var courseDir = repo.GetCourseDirectory(BuiltinSampleCourseFactory.SampleCourseId);

            // 写入应被忽略的运行产物与敏感文件，确认不会进入快照历史。
            Directory.CreateDirectory(Path.Combine(courseDir, "runs"));
            await File.WriteAllTextAsync(Path.Combine(courseDir, "runs", "temp.log"), "ignore me", ct);
            await File.WriteAllTextAsync(Path.Combine(courseDir, "secret.enc"), "ciphertext", ct);

            var sha1 = history.CommitCourseSnapshot(courseDir, "Initial sample snapshot");
            Assert.NotNull(sha1);
            Assert.True(history.HasRepository(courseDir));

            // 无内容变动不重复生成新提交。
            var sha1Dup = history.CommitCourseSnapshot(courseDir, "No-op snapshot");
            Assert.Equal(sha1, sha1Dup);

            // 结合增量改课与三方合并撤销全链路（无任何 LibGit2Sharp 调用）。
            var editService = new CourseEditService(repo, grading, history);
            var plan = await editService.CreatePlanAsync(
                BuiltinSampleCourseFactory.SampleCourseId,
                "再加一道练习",
                requestedOperation: LearnFastDomainConstants.CourseEditOperations.AddExercise,
                cancellationToken: ct);
            var applied = await editService.ApplyPlanAsync(
                BuiltinSampleCourseFactory.SampleCourseId,
                plan.PlanId,
                plan.Items.Select(i => i.ItemId).ToHashSet(StringComparer.Ordinal),
                cancellationToken: ct);
            Assert.Equal(LearnFastDomainConstants.CourseEditPlanStatuses.Completed, applied.Status);

            var commits = history.ListCommits(courseDir);
            Assert.True(commits.Count >= 2);
            var latestDiff = history.GetCommitDiff(courseDir, commits[0].Sha);
            Assert.NotNull(latestDiff);
            Assert.Contains(latestDiff!.DiffLines, l => l.StartsWith('+'));
            Assert.DoesNotContain(latestDiff.DiffLines, l => l.Contains("secret.enc", StringComparison.OrdinalIgnoreCase));

            var undo = await editService.UndoPlanAsync(BuiltinSampleCourseFactory.SampleCourseId, plan.PlanId, cancellationToken: ct);
            Assert.True(undo.Succeeded);
            Assert.NotNull(undo.UndoCommitSha);
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task InProcessIngestJobRunner_IngestsSubtitleWithoutSpawningSubprocess()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-android-ingest-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            await repo.SaveManifestAsync(new CourseManifestPayload { Id = "c-mob", Title = "Mobile Course" }, cancellationToken: ct);

            var srtPath = Path.Combine(dir.FullName, "lecture.srt");
            await File.WriteAllTextAsync(
                srtPath,
                "1\n00:00:01,000 --> 00:00:04,500\nUnit circle radius is one.\n\n2\n00:00:05,000 --> 00:00:09,000\nSine equals y coordinate.\n",
                new UTF8Encoding(false),
                ct);

            var ingest = new FileSystemIngestService(repo, new InProcessIngestJobRunner(), enableOcr: false, renderPdfImages: false);
            var manifest = await ingest.IngestSourceAsync("c-mob", "src-srt", srtPath, "Lecture 1", cancellationToken: ct);

            Assert.Equal(LearnFastDomainConstants.SourceKinds.Subtitle, manifest.SourceKind);
            Assert.NotEmpty(manifest.Pages);
            Assert.All(manifest.Pages, p => Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.PendingCheck, p.Status));
            Assert.Contains(manifest.Pages, p => p.Text.Contains("Unit circle", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("phone_portrait", 390, 844, true, MainPage.TabStudy, "warm_paper")]
    [InlineData("phone_portrait_review", 390, 844, true, MainPage.TabReview, "pine_ink")]
    [InlineData("phone_portrait_ingest", 390, 844, true, MainPage.TabIngestReview, "warm_paper")]
    [InlineData("phone_portrait_stats", 390, 844, true, MainPage.TabStats, "pine_ink")]
    [InlineData("tablet_portrait", 768, 1024, true, MainPage.TabStudy, "warm_paper")]
    [InlineData("tablet_landscape", 1280, 800, true, MainPage.TabStudy, "pine_ink")]
    [InlineData("desktop", 1024, 680, false, MainPage.TabStudy, "warm_paper")]
    public void HeadlessRendersResponsiveShellAcrossPhoneTabletAndDesktop(
        string profileName,
        int width,
        int height,
        bool isTouch,
        string tab,
        string themeMode)
    {
        var viewport = new ViewportMetrics(
            width,
            height,
            DensityScale: isTouch ? 2.0 : 1.0,
            SafeArea: isTouch ? new SafeAreaInsets(Top: 36, Bottom: 24) : SafeAreaInsets.Zero,
            IsTouchPrimary: isTouch,
            HasHardwareKeyboard: !isTouch);

        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var topic = topics[0];
        var studyState = new StudyPageState(manifest, topic, topic.Lessons[0]) { ActiveCitationId = manifest.Citations.Keys.First() };
        var reviewState = new ReviewSessionState(
            topic.Cards.ToDictionary(c => c.Id, StringComparer.Ordinal),
            new ReviewsSnapshotPayload { Cards = topic.Cards.ToDictionary(c => c.Id, c => new FsrsCardStatePayload { CardId = c.Id, DueUtc = DateTimeOffset.UtcNow }) },
            new Fsrs6Scheduler());
        var ingestState = new IngestReviewState([
            new SourceManifestPayload
            {
                SourceId = "s1",
                Title = "Handout.pdf",
                SourceKind = LearnFastDomainConstants.SourceKinds.Pdf,
                RawSha256 = "abc",
                Pages = [new SourcePagePayload { PageNumber = 1, Text = "Unit circle", Lines = [new OcrLinePayload("Unit circle", [0.1, 0.1, 0.5, 0.08], 0.92)] }]
            }
        ]);

        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = $"LearnFast {profileName}", Size = new Size(width, height) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var page = new MainPage
        {
            SoftwareMode = true,
            Viewport = viewport,
            InitialTab = tab,
            InitialThemeMode = themeMode,
            StudyState = studyState,
            ReviewState = reviewState,
            IngestState = ingestState,
            StatsSnapshot = new LearningStatsPayload(3600, 5, 0.86, 2, 4, [], [])
        };

        host.Mount(page);
        host.RunFrame();

        var snapshot = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snapshot);
        Assert.Equal(width, snapshot.Width);
        Assert.Equal(height, snapshot.Height);

        if (width < 600)
        {
            Assert.Equal(NavigationChromeKind.BottomBar, page.CurrentLayout.NavigationChrome);
        }
        else if (isTouch)
        {
            Assert.Equal(NavigationChromeKind.NavigationRail, page.CurrentLayout.NavigationChrome);
        }
        else
        {
            Assert.Equal(NavigationChromeKind.TopBar, page.CurrentLayout.NavigationChrome);
        }
    }

    [Fact]
    public void MainPage_UpdateViewport_DynamicallySwitchesFromPhoneToTabletAndStripsTouchShortcutHints()
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "Rotate Test", Size = new Size(390, 844) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var page = new MainPage
        {
            SoftwareMode = true,
            Viewport = ViewportMetrics.AndroidPhonePortrait,
            InitialTab = MainPage.TabToday
        };
        host.Mount(page);
        host.RunFrame();
        Assert.Equal(NavigationChromeKind.BottomBar, page.CurrentLayout.NavigationChrome);
        Assert.Equal("Review", ResponsiveLayoutStyle.AdaptLabelForInputMode(page.CurrentLayout, "Review (Space)"));
        Assert.Equal("Again", ResponsiveLayoutStyle.AdaptLabelForInputMode(page.CurrentLayout, "Again (1)"));

        // 模拟平板展开 / 旋转到横屏平板
        page.UpdateViewport(ViewportMetrics.AndroidTabletLandscape);
        host.RunFrame();
        Assert.Equal(NavigationChromeKind.NavigationRail, page.CurrentLayout.NavigationChrome);
        Assert.True(page.CurrentLayout.UseTwoColumnStudySidebar);

        // 桌面端保留快捷键后缀
        page.UpdateViewport(ViewportMetrics.DesktopDefault);
        host.RunFrame();
        Assert.Equal(NavigationChromeKind.TopBar, page.CurrentLayout.NavigationChrome);
        Assert.Equal("Again (1)", ResponsiveLayoutStyle.AdaptLabelForInputMode(page.CurrentLayout, "Again (1)"));
    }

    [Fact]
    public async Task MobileBackNavigationAndLifecycleCoordinator_PreserveExamDraftsPauseCookAndCleanMemory()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-android-lifecycle-");
        try
        {
            var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
            var topic = topics[0];
            using var runtime = new LearnFast.App.Composition.DesktopAppRuntime(
                configDirectory: Path.Combine(dir.FullName, "cfg"),
                dataDirectory: Path.Combine(dir.FullName, "data"),
                masterKeyProvider: new InMemoryMasterKeyProvider());
            await BuiltinSampleCourseFactory.SaveIntoRepositoryAsync(runtime.CourseRepository, ct);

            var studyState = new StudyPageState(manifest, topic, topic.Lessons[0])
            {
                ActiveCitationId = manifest.Citations.Keys.First()
            };
            var examInstance = new ExamInstancePayload
            {
                ExamId = "ex-bg-1",
                CourseId = manifest.Id,
                Seed = 7,
                Status = "in_progress",
                RemainingSeconds = 1120,
                QuestionIds = [topic.Exercises[0].Id],
                DraftAnswers = new() { [topic.Exercises[0].Id] = "0" }
            };
            var examState = new ExamSessionState(examInstance, topic.Exercises.ToDictionary(e => e.Id, StringComparer.Ordinal));
            var cookState = new CookPanelState();
            cookState.Begin("write");

            var page = new MainPage
            {
                SoftwareMode = true,
                Runtime = runtime,
                Viewport = ViewportMetrics.AndroidPhonePortrait,
                InitialTab = MainPage.TabToday,
                StudyState = studyState,
                ExamState = examState,
                CookState = cookState
            };

            // 1. 模拟 Android 连续导航 + 返回键优先级：关闭引用抽屉 → 退出学习页 → 退出课程页 → 回到今日根页 → 交还系统
            page.NavigateTo(MainPage.TabCourses);
            page.NavigateTo(MainPage.TabStudy);
            Assert.Equal(MainPage.TabStudy, page.ActiveTabId);
            Assert.NotNull(studyState.ActiveCitationId);

            Assert.True(page.HandleBackNavigation()); // 先关引用面板
            Assert.Null(studyState.ActiveCitationId);
            Assert.Equal(MainPage.TabStudy, page.ActiveTabId);

            Assert.True(page.HandleBackNavigation()); // 退回 Courses
            Assert.Equal(MainPage.TabCourses, page.ActiveTabId);

            Assert.True(page.HandleBackNavigation()); // 退回 Today 根页
            Assert.Equal(MainPage.TabToday, page.ActiveTabId);

            Assert.False(page.HandleBackNavigation()); // 已在根页，返回 false 交由系统处理

            // 2. 模拟 Android OnPause/OnStop 切后台与 OnTrimMemory 低内存
            var cacheCleared = false;
            runtime.Lifecycle.RegisterLowMemoryCacheCleaner(() => cacheCleared = true);
            var now = new DateTimeOffset(2026, 12, 25, 13, 0, 0, TimeSpan.Zero);

            await runtime.Lifecycle.OnBackgroundingAsync(now, ct);
            Assert.True(cookState.IsPaused);
            var persistedExam = await runtime.CourseRepository.LoadExamAsync(manifest.Id, "ex-bg-1", ct);
            Assert.NotNull(persistedExam);
            Assert.Equal(1120, persistedExam!.RemainingSeconds);
            Assert.Equal("0", persistedExam.DraftAnswers[topic.Exercises[0].Id]);

            var cleaned = runtime.Lifecycle.OnLowMemory();
            // 含组合根内置注册的水彩 SVG 缓存清理器 + 测试额外注册的清理器。
            Assert.True(cleaned >= 2);
            Assert.True(cacheCleared);

            runtime.Lifecycle.OnResuming(now.AddMinutes(5));
            Assert.Equal(now.AddMinutes(5), runtime.Lifecycle.LastResumedUtc);
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }
}
