using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Enhancers;
using LearnFast.Infrastructure.Packaging;
using LearnFast.Infrastructure.Persistence;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>从显式授权、候选图到课包与显示。测试只连接进程内的 HTTP 桩，不能触发真实计费。</summary>
public sealed class CourseArtworkTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Service(byte[] bytes) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests.Add(await request.Content!.ReadAsStringAsync(token));
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{"data":[{"b64_json":"{{Convert.ToBase64String(bytes)}}"}]}""")
            };
        }
    }

    private static EnhancersConfigPayload Config(bool consent = true) => new()
    {
        ImageGeneration = new()
        {
            Enabled = true, OnlineConsent = consent, Model = "watercolor", ApiKey = "test", Endpoint = "https://example.com"
        }
    };

    private static byte[] Png(int width = 48, int height = 36)
    {
        using var stream = new MemoryStream();
        var pixels = new byte[width * height * 4];
        pixels.AsSpan().Fill(255);
        for (var i = 0; i < pixels.Length; i += 4) pixels[i] = 80;
        ImageCodecs.Encode(pixels, width, height, PixelFormat.Rgba32, ImageFormat.Png, stream, stride: width * 4, cancellationToken: Ct);
        stream.Write("private trailer"u8);
        return stream.ToArray();
    }

    private static async Task<CourseArtwork?> GenerateAsync(byte[] data)
    {
        using var http = new HttpClient(new Service(data));
        using var client = new EnhancerClients(() => Config(), http);
        return await client.GenerateArtworkAsync("a green leaf", Ct);
    }

    [Fact]
    public async Task VisualControlsFollowSavedConsentIndependentlyOfSpeechAndRetrieval()
    {
        var folder = Directory.CreateTempSubdirectory("lf-visual-caps-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Join(folder.FullName, "config"), folder.FullName,
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var enabled = Config().ImageGeneration;
            await runtime.SaveEnhancersConfigAsync(Config(false) with { Vision = enabled }, Ct);
            Verify(vision: true, images: false);
            await runtime.SaveEnhancersConfigAsync(Config(), Ct);
            Verify(vision: false, images: true);
            await runtime.UpdateEnhancerAsync("image_gen", card => card with { OnlineConsent = false }, Ct);
            Verify(vision: false, images: false);

            void Verify(bool vision, bool images)
            {
                var controls = runtime.BuildVisualCapabilities();
                Assert.Equal(vision, controls.VisionAvailable);
                Assert.Equal(images, controls.ImageGenerationAvailable);
                foreach (var task in new[] { runtime.BuildCapabilitySnapshot(), runtime.BuildTutorCapabilities() })
                {
                    Assert.Equal(controls.VisionAvailable, task.VisionAvailable);
                    Assert.Equal(controls.ImageGenerationAvailable, task.ImageGenerationAvailable);
                    Assert.True(task.LocalOcrAvailable);
                }
                using var ui = new InteractionWindow(1280, 960);
                ui.Mount(new MainPage { Runtime = runtime, InitialTab = MainPage.TabShare });
                Assert.Equal(images, ui.Has(AppStrings.Get("share.image_save")));
            }
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public async Task ConsentAndExplicitDescriptionAreRequiredBeforeGeneratingAScaledMetadataFreePreview()
    {
        var service = new Service(Png(1024, 640));
        using var http = new HttpClient(service);
        var config = Config(false);
        using var client = new EnhancerClients(() => config, http);
        Assert.Null(await client.GenerateArtworkAsync("leaf", Ct));
        config = Config();
        Assert.Null(await client.GenerateArtworkAsync("  ", Ct));
        Assert.Empty(service.Requests);
        var result = Assert.IsType<CourseArtwork>(await client.GenerateArtworkAsync("  一片绿叶 ", Ct));
        using var request = JsonDocument.Parse(Assert.Single(service.Requests));
        Assert.Equal(["model", "prompt", "response_format", "size"], request.RootElement.EnumerateObject().Select(p => p.Name));
        Assert.Equal("一片绿叶", request.RootElement.GetProperty("prompt").GetString());
        Assert.True(CourseValidator.IsCoverDigest(result.Sha256));
        Assert.Equal($"sha256:{Convert.ToHexStringLower(SHA256.HashData(result.Png.Span))}", result.Sha256);
        Assert.Equal(-1, result.Png.Span.IndexOf("private trailer"u8));
        Assert.Equal(512, result.Preview.Width);
        Assert.Equal(320, result.Preview.Height);
        Assert.Equal(512 * 320 * 4, result.Preview.Rgba.Length);
        Assert.Equal(80, result.Preview.Rgba[0]);
        using var original = ImageCodecs.Decode(result.Png.Span, PixelFormat.Rgba32, cancellationToken: Ct);
        Assert.Equal(1024, original.Width);
    }

    [Fact]
    public async Task InvalidOrOversizedArtworkCannotBeAdopted()
    {
        Assert.Null(await GenerateAsync([0, 1, 2]));
        Assert.Null(await GenerateAsync(Png()[..36]));
        Assert.Null(await GenerateAsync(Png(2049, 8)));
        Assert.Null(await GenerateAsync("<svg/>"u8.ToArray()));
        Assert.False(CourseValidator.IsCoverDigest($"sha256:{new string('A', 64)}"));
        Assert.False(CourseValidator.IsCoverDigest($"sha256:../{new string('c', 61)}"));
        Assert.False(CourseValidator.IsCoverDigest($"sha256:{new string('a', 63)}"));
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public async Task EditorKeepsPreviousChoiceAndIgnoresLateCompletions(string locale)
    {
        var image = Assert.IsType<CourseArtwork>(await GenerateAsync(Png()));
        using var culture = AppStrings.PushScopedCulture(locale);
        var draft = new CourseCoverDraft();
        using var ui = new InteractionWindow(375, 780);
        var layout = ui.Layout;
        var revision = 0;
        CancellationTokenSource? pending = null;
        CourseCoverEditor View() => new()
        {
            Draft = draft, Layout = layout, Palette = ThemePalette.WarmPaper, Revision = ++revision,
            OnGenerate = item => pending = item.Begin()
        };
        ui.Mount(View());
        ui.Click(AppStrings.Get("cover.generate"));
        Assert.Null(pending);
        ui.Type(AppStrings.Get("share.image_prompt"), "a green leaf");
        Assert.Equal("a green leaf", draft.Description);
        ui.Click(AppStrings.Get("cover.generate"));
        using var first = Assert.IsType<CancellationTokenSource>(pending);
        ui.Mount(View());
        ui.Click(AppStrings.Get("cover.cancel"));
        Assert.True(first.IsCancellationRequested);
        ui.Click(AppStrings.Get("cover.generate"));
        using var second = Assert.IsType<CancellationTokenSource>(pending);
        draft.Complete(first, image);
        Assert.Null(draft.Preview);
        Assert.True(draft.Generating);
        draft.Complete(second, image);
        ui.Mount(View());
        Assert.True(ui.Has(AppStrings.Get("cover.preview")));
        Assert.Null(draft.Selected);
        ui.Click(AppStrings.Get("cover.apply"));
        Assert.Same(image, draft.Selected);
        Assert.Null(draft.Preview);
        Assert.True(ui.Has(AppStrings.Get("cover.selected")));
        ui.Type(AppStrings.Get("share.image_prompt"), "another leaf");
        ui.Click(AppStrings.Get("cover.generate"));
        using var third = Assert.IsType<CancellationTokenSource>(pending);
        draft.Complete(third, null);
        ui.Mount(View());
        Assert.True(ui.Has(AppStrings.Get("cover.failed")));
        Assert.Same(image, draft.Selected);
        ui.Click(AppStrings.Get("cover.builtin"));
        Assert.Null(draft.Selected);
        Assert.False(draft.Failed);
    }

    [Fact]
    public async Task ApprovalPublishesOnlyTheChosenImageAndCorruptionOnlyBlocksSharing()
    {
        var directory = Directory.CreateTempSubdirectory("lf-artwork-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(directory.FullName, "config"), directory.FullName,
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var repository = runtime.CourseRepository;
            var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabNewCourse };
            await page.PrepareMaterialsAsync("三角函数的正弦和余弦。", []);
            page.IngestState!.ConfirmAllEligiblePages();
            await page.RunCookAsync(false);
            var pending = Assert.Single(await repository.ListPendingRunsAsync(Ct));
            var folder = repository.GetCourseDirectory(pending.CourseId);
            var image = Assert.IsType<CourseArtwork>(await GenerateAsync(Png()));
            var draft = page.OutlineEditor!.Cover;
            draft.Description = "do not save this prompt";
            using var request = draft.Begin()!;
            draft.Complete(request, image);
            await page.RunCookAsync(false);
            Assert.Empty(Directory.EnumerateFiles(folder, "lf-cover-*", SearchOption.AllDirectories));
            draft = page.OutlineEditor!.Cover;
            draft.Description = "a second prompt";
            using var final = draft.Begin()!;
            draft.Complete(final, image);
            draft.SelectPreview();
            Assert.Empty(Directory.EnumerateFiles(folder, "lf-cover-*", SearchOption.AllDirectories));
            await page.RunCookAsync(true);
            var id = Assert.Single(repository.ListCourseIds());
            var asset = Assert.Single(Directory.EnumerateFiles(folder, "lf-cover-*", SearchOption.AllDirectories));
            Assert.Equal(image.Png.ToArray(), await File.ReadAllBytesAsync(asset, Ct));
            var record = await File.ReadAllTextAsync(Path.Join(folder, "runs", pending.RunId, "run.json"), Ct);
            Assert.DoesNotContain("a second prompt", record, StringComparison.Ordinal);
            Assert.Equal(image.Sha256, JsonSerializer.Deserialize(record, ContractsJsonContext.Default.CookRunRecordPayload)!.CoverSha256);
            var workspace = await CourseWorkspace.OpenAsync(runtime, id, DateTimeOffset.UtcNow);
            Assert.Equal(image.Sha256, workspace.Manifest.CoverSha256);
            Assert.Equal(image.Preview.Rgba, workspace.Cover!.Rgba);
            VerifyTodayAndReview(workspace);
            var old = $"lf-cover-{new string('c', 64)}.png";
            await File.WriteAllBytesAsync(Path.Join(folder, "assets", old), Png(), Ct);
            var pack = Path.Join(directory.FullName, "result.lfpack");
            var archive = new LfpackArchiveService(repository);
            await archive.ExportAsync(id, pack, new LfpackExportOptions(false, false), cancellationToken: Ct);
            using (var zip = ZipFile.OpenRead(pack))
            {
                Assert.Null(zip.GetEntry($"assets/{old}"));
                Assert.NotNull(zip.GetEntry($"assets/{Path.GetFileName(asset)}"));
            }
            var copy = await archive.ImportAsync(pack, "copy", cancellationToken: Ct);
            Assert.Equal(image.Sha256, copy.CoverSha256);
            var reopened = await CourseWorkspace.OpenAsync(runtime, copy.Id, DateTimeOffset.UtcNow);
            Assert.Equal(image.Preview.Rgba, reopened.Cover!.Rgba);
            await File.WriteAllBytesAsync(asset, Png(65, 43), Ct);
            var damaged = await CourseWorkspace.OpenAsync(runtime, id, DateTimeOffset.UtcNow);
            Assert.NotNull(damaged.Study);
            Assert.Null(damaged.Cover);
            await Assert.ThrowsAsync<InvalidDataException>(() => archive.ExportAsync(id, pack, cancellationToken: Ct));
        }
        // 生成和导入都会留下 Git 快照，清理测试课时须一同处理只读对象文件。
        finally { CookPipelineG7Tests.DeleteDirectoryForce(directory); }
    }

    private static void VerifyTodayAndReview(CourseWorkspace course)
    {
        using var ui = new InteractionWindow(1350, 1180);
        var study = Assert.IsType<StudyPageState>(course.Study);
        var p = ThemePalette.WarmPaper;
        string? tab = null;
        ui.Mount(new TodayPlanView
        {
            Plan = new("2026-12-28", 30, 0, []) { Study = new(900, 3, null) }, Study = study, Cover = course.Cover, Palette = p,
            Layout = ui.Layout, OnNavigate = target => tab = target
        });
        Assert.True(ui.Has(study.Manifest.Title));
        Assert.True(ui.Has("50%"));
        Assert.True(ui.Has(AppStrings.Get("today.no_due")));
        Assert.False(ui.Has(AppStrings.Get("today.open_sample")));
        Assert.True(ui.Has(AppStrings.Format("study.step_progress", study.Lesson.Title, study.CurrentStepIndex + 1, study.Lesson.Steps.Count)));
        Assert.False(ui.Has(AppStrings.Get("courses.sample_ready")));
        Assert.True(ui.Has(AppStrings.Get("cover.title")));
        ui.Click(AppStrings.Get("today.continue_cta"));
        Assert.Equal(MainPage.TabStudy, tab);
        ui.Mount(new ReviewView { State = course.Review, Cover = course.Cover, Palette = p, Layout = ui.Layout });
        Assert.True(ui.Has(AppStrings.Get("cover.title")));
    }

    [Fact]
    public void DecorativeBackgroundDoesNotReplaceTheFilmOrInterruptNavigation()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var lesson = topics[0].Lessons[0];
        var film = lesson.Steps[2].Single(b => b.Type == "film");
        var study = new StudyPageState(manifest, topics[0], lesson);
        var player = study.Playback(film);
        using var ui = new InteractionWindow(375, 660);
        ui.Mount(new WatercolorFilmView
        {
            Playback = player, Layout = ui.Layout, Palette = ThemePalette.WarmPaper, Cover = new PagePreviewPixels(2, 2, new byte[16])
        });
        Assert.True(ui.Has(AppStrings.Get("cover.title")));
        ui.Click(AppStrings.Get("study.film_next_scene"));
        Assert.Equal(1, player.Index);
        Assert.True(ui.Has(film.Scenes![1].Caption));
    }
}
