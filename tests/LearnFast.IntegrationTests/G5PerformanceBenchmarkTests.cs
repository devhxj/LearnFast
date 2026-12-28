using System.Diagnostics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.UI;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Styles;
using LearnFast.App.Platform;
using LearnFast.App.State;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Grading;
using LearnFast.Core.Scheduling;
using LearnFast.Core.Watercolor;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>避免其他集成测试并行渲染、解码与建库时抢占微基准的 CPU。</summary>
[CollectionDefinition("G5", DisableParallelization = true)]
public sealed class BenchmarkCollection;

/// <summary>
/// G5 性能微基准基线回归（对应 docs/architecture/06-verification-roadmap-and-acceptance-gates.md）及文件对话框过滤器测试。
/// </summary>
[Collection("G5")]
public sealed class G5PerformanceBenchmarkTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);
    private readonly ITestOutputHelper _output;

    public G5PerformanceBenchmarkTests(ITestOutputHelper output) => _output = output;

    internal static byte[] RenderPrintedLesson()
    {
        var fonts = new AwAUI.Text.FontCollection();
        var font = new[] { Environment.GetEnvironmentVariable("LEARNFAST_TEST_FONT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"),
            "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc" }.FirstOrDefault(File.Exists);
        Assert.NotNull(font);
        fonts.RegisterFile(font);
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new AwAUI.Platform.WindowOptions { Title = "OCR", Size = new AwAUI.Size(600, 320) };
        using var window = Assert.IsType<AwAUI.Headless.HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new AwAUI.Render.SoftwareRenderBackend();
        var host = new AwAUI.UI.UIHost(window, backend,
            new AwAUI.Text.DefaultTextEngine(fonts, defaultFontFamilies: fonts.FamilyNames),
            platform.Dispatcher, platform.HeadlessSettings, options);
        var paper = new AwAUI.UI.Div { Style = "background-color:#ffffff; padding:25px; display:flex; flex-direction:column; gap:25px; width:100%; height:100%;" };
        foreach (var line in new[] { "Unit circle", "The radius is one.", "The center is the origin.", "The diameter is two." })
            paper.Children.Add(new AwAUI.UI.Text(line) { Style = "font-size:26px; color:#111111;" });
        host.Mount(paper);
        host.RunFrame();
        var bitmap = host.CaptureSnapshot(1.0f);
        Assert.NotNull(bitmap);
        VisualEvidence.Capture(bitmap, "ocr-page");
        return File.ReadAllBytes(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts/screens/ocr-page.png")));
    }

    [Fact]
    public async Task PrintedLessonOcrAfterWarmup()
    {
        var ct = TestContext.Current.CancellationToken;
        var bytes = RenderPrintedLesson();
        using var queue = new LearnFast.Infrastructure.Ingest.OcrEngineQueue();
        var warm = await queue.RecognizeImageBytesAsync(bytes, cancellationToken: ct);
        Assert.Contains(warm.Lines, line => line.Text.Contains("circle", StringComparison.OrdinalIgnoreCase));
        var timer = Stopwatch.StartNew();
        for (var i = 0; i < 3; i++)
            Assert.NotEmpty((await queue.RecognizeImageBytesAsync(bytes, cancellationToken: ct)).Lines);
        var avg = timer.Elapsed.TotalMilliseconds / 3;
        Record($"[G5] small_ocr_600x320_ms={avg:F2}, lines={warm.Lines.Count}");
        Assert.True(avg < 250, $"OCR: {avg:F2} ms");
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "page.png");
            Task<SourcePagePayload> ReadPage() => queue.ReadPhotoAsync(bytes, LearnFastDomainConstants.OcrModes.Fast, path, ct);
            var page = await ReadPage();
            Assert.False(page.Recognition!.UsedFallback);
            Assert.Contains("circle", page.Text, StringComparison.OrdinalIgnoreCase);
            timer.Restart();
            for (var i = 0; i < 3; i++)
                Assert.NotEmpty((await ReadPage()).Lines);
            var full = timer.Elapsed.TotalMilliseconds / 3;
            Record($"[G5] fast_page_with_orientation_and_png_600x320_ms={full:F2}, lines={page.Lines.Count}");
            Assert.True(full < 250, $"OCR with page image: {full:F2} ms");
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void MathExpressionSampling_MeetsG5Budget()
    {
        // 预热 JIT
        _ = MathExpressionEngine.AreEquivalent("(x+1)^2", "x^2 + 2*x + 1", ["x"]);

        const int iterations = 200;
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            var cmp = MathExpressionEngine.AreEquivalent("sin(x)^2 + cos(x)^2", "1", ["x"]);
            Assert.Equal(ExpressionCompareStatus.Equivalent, cmp);
        }

        sw.Stop();
        var avgMs = sw.Elapsed.TotalMilliseconds / iterations;
        Record($"[G5] math_expression_avg_ms={avgMs:F3} (budget < 5 ms)");
        Assert.True(avgMs < 5.0, $"数学表达式采样判分平均耗时 {avgMs:F3} ms，超出 G5 预算 5 ms。");
    }

    [Fact]
    public void DailyPlan1000CardsAnd20Topics_MeetsG5Budget()
    {
        var calc = new BetaMasteryCalculator();
        var scheduler = new DailyPlanScheduler(calc);
        var topics = Enumerable.Range(1, 20)
            .Select(i => new TopicSummaryPayload
            {
                Id = $"t{i:00}",
                Title = $"Topic {i}",
                Weight = (i % 5) + 1,
                EstimatedMinutes = 25,
                Status = LearnFastDomainConstants.TopicStatuses.Ready,
                File = $"topics/t{i:00}.json"
            })
            .ToList();
        var manifest = new CourseManifestPayload { Id = "c-bench", Title = "Bench", ExamDate = "2027-01-15", Topics = topics };
        var reviews = new ReviewsSnapshotPayload();
        for (var i = 0; i < 1000; i++)
        {
            reviews.Cards[$"k{i:0000}"] = new FsrsCardStatePayload
            {
                CardId = $"k{i:0000}",
                State = "review",
                Stability = 3.0 + (i % 10),
                DueUtc = BaseUtc.AddHours(-(i % 24)),
                LastReviewUtc = BaseUtc.AddDays(-4)
            };
        }

        var progress = new ProgressPayload();
        _ = scheduler.BuildPlan([new CoursePlanInput(manifest, progress, reviews)], BaseUtc, "2026-12-25", budgetMinutes: 60);

        const int iterations = 20;
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < iterations; i++)
        {
            var plan = scheduler.BuildPlan([new CoursePlanInput(manifest, progress, reviews)], BaseUtc, "2026-12-25", budgetMinutes: 60);
            Assert.True(plan.PlannedMinutes <= 60);
        }

        sw.Stop();
        var avgMs = sw.Elapsed.TotalMilliseconds / iterations;
        Record($"[G5] daily_plan_1000cards_20topics_avg_ms={avgMs:F3} (budget < 10 ms)");
        Assert.True(avgMs < 10.0, $"今日计划编排平均耗时 {avgMs:F3} ms，超出 G5 预算 10 ms。");
    }

    private void Record(string line)
    {
        var path = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts"));
        Directory.CreateDirectory(path);
        File.AppendAllText(Path.Combine(path, "G5.txt"), line + Environment.NewLine);
        _output.WriteLine(line);
    }

    [Fact]
    public void WatercolorCachedSurfaceCompositesActualFrames()
    {
        var (manifest, topics, _, _) = LearnFast.Infrastructure.Cook.BuiltinSampleCourseFactory.Create();
        var lesson = topics[0].Lessons[0];
        var block = lesson.Steps.SelectMany(step => step).Single(b => b.Type == LearnFastDomainConstants.BlockTypes.Film);
        var playback = new StudyPageState(manifest, topics[0], lesson).Playback(block);
        playback.ShowScene(1);
        var start = playback.Frame;
        var count = playback.Evaluate(false).SceneTotalFrames;
        using var backend = new SoftwareRenderBackend();
        using var target = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(300, 218), 1);
        var options = new RenderOptions(Color.Parse(ThemePalette.WarmPaper.Paper));
        var text = new AwAUI.Text.Testing.TestTextEngine();
        int Draw(int index)
        {
            playback.Seek(start + index % count);
            var art = WatercolorIllustrations.FilmFrameArt(ThemePalette.WarmPaper, block, playback.Evaluate(false), 300, 218)!;
            using var dc = new DrawingContext();
            art.Draw!(new DrawingSurfacePaintContext(dc, new Rect(0, 0, 300, 218), text, AwAUI.Css.ComputedStyle.Initial, 1));
            var list = dc.Finish();
            target.Render(list, options);
            return art.PaintVersion;
        }

        var versions = Enumerable.Range(0, count).Select(Draw).ToArray();
        Assert.True(versions.Distinct().Count() > 2);
        var cached = true;
        var clock = Stopwatch.StartNew();
        const int repetitions = 4;
        for (var i = 0; i < repetitions * count; ++i)
            cached &= Draw(i) == versions[i % count];
        var average = clock.Elapsed.TotalMilliseconds / (repetitions * count);
        Record($"[G5] watercolor_cached_surface_300x218_ms={average:F3} frames={count} cache_hits={cached}");
        Assert.True(cached);
        Assert.InRange(average, 0, Math.BitDecrement(4d));
    }

    [Fact]
    public void Watercolor8FpsFrameEvalAndSvgRender_MeetsG5Budget()
    {
        FilmSceneSpec[] scenes =
        [
            new("Scene 1", "unit_circle", "Draw unit circle and ray", "draw"),
            new("Scene 2", "sin_proj", "Project onto sine axis", "pulse"),
            new("Scene 3", "summary", "Hold key identity", "still")
        ];
        _ = WatercolorFilmClock.Evaluate(scenes, 0, "zh-Hans");
        _ = BuiltinWatercolorObjects.RenderUnitCircleSvg("warm_paper");

        const int frames = 120;
        var sw = Stopwatch.StartNew();
        for (var f = 0; f < frames; f++)
        {
            var state = WatercolorFilmClock.Evaluate(scenes, f, "zh-Hans");
            Assert.InRange(state.SceneIndex, 0, 2);
            var svg = BuiltinWatercolorObjects.RenderUnitCircleSvg(f % 2 == 0 ? "warm_paper" : "pine_ink");
            Assert.Contains("<svg", svg, StringComparison.Ordinal);
        }

        sw.Stop();
        var avgMs = sw.Elapsed.TotalMilliseconds / frames;
        Record($"[G5] watercolor_frame_and_svg_avg_ms={avgMs:F3} (budget < 4 ms)");
        Assert.True(avgMs < 4.0, $"水彩动画单帧时钟+封闭原语渲染平均耗时 {avgMs:F3} ms，超出 G5 预算 4 ms。");
    }

    [Fact]
    public async Task Retrieval1000ChunksLexical_MeetsG5Budget()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-g5-ret-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            const string courseId = "c-g5";
            await repo.SaveManifestAsync(new CourseManifestPayload { Id = courseId, Title = "G5" }, cancellationToken: ct);

            var pages = Enumerable.Range(1, 250)
                .Select(p => new SourcePagePayload
                {
                    PageNumber = p,
                    Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed,
                    Text = $"Unit circle trigonometry sine cosine projection theorem page {p}.\n"
                         + $"三角函数参考角象限符号推导第 {p} 页定义与性质。\n"
                         + $"Linear algebra eigenvalue decomposition spectral proof item {p}.\n"
                         + $"微积分洛必达法则极限收敛条件练习题 {p}。"
                })
                .ToList();

            var source = new SourceManifestPayload
            {
                SourceId = "src1",
                Title = "bench.pdf",
                SourceKind = LearnFastDomainConstants.SourceKinds.Pdf,
                RawSha256 = "abc",
                ConfirmedRawSha256 = "abc",
                RawFileName = "bench.pdf",
                Pages = pages
            };
            await repo.SaveSourceAsync(courseId, source, ct);

            using var embed = new HybridEmbeddingClient();
            using var rerank = new RerankService(new LearnFast.Contracts.App.RerankConfigPayload { Mode = "disabled" });
            var retrieval = new HybridRetrievalService(
                repo,
                embed,
                new EmbeddingRequestOptions { ProviderType = "disabled" },
                rerank);

            await retrieval.RebuildCourseIndexAsync(courseId, [source], cancellationToken: ct);
            // 预热
            var warm = await retrieval.SearchAsync(courseId, "参考角", topK: 8, cancellationToken: ct);
            Assert.NotEmpty(warm);

            const int iterations = 10;
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < iterations; i++)
            {
                var hits = await retrieval.SearchAsync(courseId, "unit circle sine", topK: 8, cancellationToken: ct);
                Assert.NotEmpty(hits);
            }

            sw.Stop();
            var avgMs = sw.Elapsed.TotalMilliseconds / iterations;
            Record($"[G5] lexical_retrieval_1000blocks_avg_ms={avgMs:F3} (budget < 60 ms)");
            Assert.True(avgMs < 60.0, $"千段词法检索平均耗时 {avgMs:F3} ms，超出 G5 预算 60 ms。");
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void WindowsPlatformFileDialogService_BuildsDoubleNullTerminatedFilter()
    {
        var filter = WindowsPlatformFileDialogService.BuildOpenFilter([".CSV", "tsv", "csv"]);
        Assert.Equal("Supported Files (*.csv;*.tsv)\0*.csv;*.tsv\0All Files (*.*)\0*.*\0\0", filter);
    }
}
