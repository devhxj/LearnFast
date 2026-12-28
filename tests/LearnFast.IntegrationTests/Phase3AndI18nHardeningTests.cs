using System.Text.RegularExpressions;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.Phase3;
using LearnFast.Infrastructure.Lms;
using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed partial class Phase3AndI18nHardeningTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void UiViewsContainZeroHardcodedCjkStringLiterals()
    {
        var repoRoot = FindRepoRoot();
        var uiDirs = new[]
        {
            Path.Combine(repoRoot, "src", "LearnFast.UI", "UI"),
            Path.Combine(repoRoot, "src", "LearnFast.App", "UI")
        }.Where(Directory.Exists).ToList();
        Assert.NotEmpty(uiDirs);
        var hits = new List<string>();

        foreach (var uiDir in uiDirs)
        foreach (var file in Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains($"{Path.DirectorySeparatorChar}Localization{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i].TrimStart();
                if (line.StartsWith("//", StringComparison.Ordinal) || line.StartsWith("*", StringComparison.Ordinal))
                {
                    continue;
                }

                if (CjkLiteralRegex().IsMatch(line))
                {
                    hits.Add($"{Path.GetFileName(file)}:{i + 1}: {line}");
                }
            }
        }

        Assert.True(hits.Count == 0, "发现 UI 视图中仍存在未外移的硬编码中文：\n" + string.Join("\n", hits));
    }

    [Fact]
    public async Task LmsReadOnlySyncService_EnforcesAuthTimeoutAntiBotAndExternalUntrustedTag()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-m31-lms-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var sync = new LmsReadOnlySyncService(repo);
            const string origin = "https://lms.example.edu";

            LmsCourseFileItemPayload[] files =
            [
                new("f1", "Week 1 Slides", "https://lms.example.edu/courses/1/files/week1.pdf", "text/plain", "Lecture notes"),
                new("f2", "Submit HW", "https://lms.example.edu/courses/1/assignments/submit", "text/plain", "bad")
            ];

            // 1. 授权超时默认拒绝
            var expired = await sync.SyncFilesAsync("c1", LearnFastDomainConstants.LmsPlatforms.Canvas, origin, BaseNow.AddMinutes(-5), BaseNow, files, cancellationToken: ct);
            Assert.False(expired.Succeeded);
            Assert.Equal("auth_expired_denied", expired.StatusCode);

            // 2. 遇反爬/验证码拦截墙立即停止
            var blocked = await sync.SyncFilesAsync("c1", LearnFastDomainConstants.LmsPlatforms.Moodle, origin, BaseNow, BaseNow.AddSeconds(10), files, detectedAntiBotWall: true, cancellationToken: ct);
            Assert.False(blocked.Succeeded);
            Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockAntiBotOrAuth, blocked.StatusCode);

            // 3. 合法只读同步落盘为 lms_file + external_untrusted + pending_check
            var ok = await sync.SyncFilesAsync("c1", LearnFastDomainConstants.LmsPlatforms.Canvas, origin, BaseNow, BaseNow.AddSeconds(10), files, cancellationToken: ct);
            Assert.True(ok.Succeeded);
            Assert.Equal(1, ok.SyncedSourceCount);
            Assert.Equal(1, ok.BlockedActionCount);

            var saved = await repo.LoadSourceAsync("c1", ok.SyncedSourceIds[0], ct);
            Assert.NotNull(saved);
            Assert.Equal(LearnFastDomainConstants.SourceKinds.LmsFile, saved!.SourceKind);
            Assert.Equal(LearnFastDomainConstants.TrustLevels.ExternalUntrusted, saved.TrustLevel);
            Assert.All(saved.Pages, p => Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.PendingCheck, p.Status));
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("ja", "pine_ink")]
    [InlineData("ko", "warm_paper")]
    [InlineData("en", "warm_paper")]
    public void HeadlessRendersPhase3WorkspaceAcrossCjkEnLocales(string locale, string themeMode)
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast Phase 3", Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        host.Mount(new MainPage
        {
            SoftwareMode = true,
            InitialTab = MainPage.TabPhase3,
            InitialThemeMode = themeMode,
            InitialLanguage = locale,
            CalendarEvents = [new CalendarEventPayload("ev1", "c1", "exam", "2027-01-10", "Calculus", 1)],
            FsrsFitResult = new FsrsFitResultPayload(true, 40, 30, 0.55, 0.49, false, [.. Enumerable.Repeat(0.2, 21)], "ok")
        });
        host.RunFrame();

        var snapshot = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snapshot);
        Assert.Equal(1024, snapshot.Width);
        Assert.Equal(680, snapshot.Height);
        var px = snapshot.GetPixel(1000, 650);
        Assert.True(themeMode == "pine_ink" ? px.R < 0.35f && px.G < 0.35f : px.R > 0.75f && px.G > 0.70f);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LearnFast.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? Directory.GetCurrentDirectory();
    }

    [GeneratedRegex(@"[\u4e00-\u9fff]")]
    private static partial Regex CjkLiteralRegex();
}
