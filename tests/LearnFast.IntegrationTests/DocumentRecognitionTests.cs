using System.Diagnostics;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Ingest;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Persistence;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using Sdcb.SimdPaddleOCR;
using Xunit;
using Modes = LearnFast.Contracts.LearnFastDomainConstants.OcrModes;

namespace LearnFast.IntegrationTests;

/// <summary>真实本地文档模型与自制印刷例页，覆盖方向、布局、表格及用户选择的展平链路。</summary>
[Collection("G5")]
public sealed class DocumentRecognitionTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public void NarrowSettingsSeparatelyChooseModelBackendAndGeometry(string language)
    {
        using var scope = AppStrings.PushScopedCulture(language);
        using var window = new InteractionWindow(420, 850);
        var engines = new List<OcrEngineProfile>();
        var modes = new List<string>();
        window.Mount(new OcrSettingsView
        {
            Settings = new(), Palette = ThemePalette.WarmPaper, Layout = window.Layout,
            OnEngine = engines.Add, OnMode = modes.Add
        });
        window.Click(AppStrings.Get("ocr.medium"));
        window.Click(AppStrings.Get("ocr.cpu"));
        window.Click(AppStrings.Get("ingest.mode_photo"));
        Assert.Equal([new(OcrEngineProfile.Medium), new(OcrEngineProfile.Small, false)], engines);
        Assert.Equal([Modes.Photo], modes);
        window.Capture("ocr-settings-" + language);
    }

    [Fact]
    public async Task SharedWorkerChangesModelBetweenImagesAndRegionsAndRestoresTheSavedSettings()
    {
        var dir = Directory.CreateTempSubdirectory();
        var ct = TestContext.Current.CancellationToken;
        var file = Path.Combine(dir.FullName, "table.png");
        DesktopAppRuntime Open() => new(Path.Join(dir.FullName, "config"), Path.Join(dir.FullName, "data"),
            new InMemoryMasterKeyProvider(), useFakeAi: true);
        try
        {
            await File.WriteAllBytesAsync(file, RenderTable(), ct);
            using (var runtime = Open())
            {
                Assert.Equal(new OcrEngineProfile(), runtime.Settings.OcrEngine);
                foreach (var option in new[]
                {
                    new OcrEngineProfile(OcrEngineProfile.Tiny, false), new OcrEngineProfile(OcrEngineProfile.Medium),
                    new OcrEngineProfile(OcrEngineProfile.Small, false)
                })
                {
                    await runtime.SaveOcrEngineAsync(option);
                    var timer = Stopwatch.StartNew();
                    var source = await runtime.Ingest.IngestSourceAsync("geometry", option.Model, file, cancellationToken: ct);
                    var page = Assert.Single(source.Pages);
                    output.WriteLine($"{option} {timer.ElapsedMilliseconds} ms including model load. Lines {page.Lines.Count}");
                    Assert.NotNull(page.Recognition);
                    Assert.False(page.Recognition.UsedFallback);
                    Assert.Equal(option, page.Recognition.Engine);
                    Assert.Contains("circle", page.Text, StringComparison.OrdinalIgnoreCase);
                    var region = await runtime.Ingest.ReOcrRegionAsync("geometry", option.Model, 1, [0, 0, 1, 0.25], ct);
                    Assert.Contains(region, line => line.Text.Contains("circle", StringComparison.OrdinalIgnoreCase));
                    Assert.All(region, line => Assert.InRange(line.Box[1], 0, 0.25));
                }
                await runtime.SaveOcrModeAsync(Modes.Document);
            }
            using var restored = Open();
            Assert.Equal(Modes.Document, restored.Settings.OcrMode);
            Assert.Equal(new OcrEngineProfile(OcrEngineProfile.Small, false), restored.Settings.OcrEngine);
            Assert.Equal(new OcrEngineProfile(OcrEngineProfile.Small, false), OcrEngineProfile.Resolve(new("future", false)));
            var previous = await restored.CourseRepository.LoadSourceAsync("geometry", OcrEngineProfile.Tiny, ct);
            Assert.Equal(OcrEngineProfile.Tiny, previous!.Pages[0].Recognition!.Engine!.Model);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task RotatedDocumentUsesOneCoordinateSpaceForBoxesAndTheSavedPage()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var ct = TestContext.Current.CancellationToken;
            var bytes = RenderTable();
            using var decoded = ImageCodecs.Decode(bytes, PixelFormat.Bgr24, cancellationToken: ct);
            var rotated = new byte[decoded.Width * decoded.Height * 3];
            PaddleOcrDocumentRotation.Rotate(decoded.Pixels, decoded.Width, decoded.Height, decoded.Stride,
                ImagePixelFormat.Bgr24, 270, rotated);
            using var queue = new OcrEngineQueue();
            var path = Path.Combine(directory.FullName, "document.png");
            var timer = Stopwatch.StartNew();
            var page = await queue.ReadDocumentAsync(rotated, decoded.Height, decoded.Width, decoded.Height * 3,
                7, Modes.Document, path, cancellationToken: ct);
            output.WriteLine($"Document {timer.ElapsedMilliseconds} ms including cold load. {page.Recognition}");
            output.WriteLine(page.Text);
            Assert.NotNull(page.Recognition);
            Assert.False(page.Recognition.UsedFallback);
            Assert.Equal(90, page.Recognition.OrientationDegrees);
            Assert.True(page.Recognition.RotationApplied);
            Assert.False(page.Recognition.Unwarped);
            Assert.True(page.Recognition.LayoutRegions > 0);
            Assert.Equal(1, page.Recognition.Tables);
            var table = Assert.Single(page.Lines, line => line.IsTable);
            Assert.Contains("<td>", table.Text);
            Assert.Contains("24", table.Text);
            Assert.DoesNotContain("circle", table.Text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("__ocr", table.Text);
            Assert.Contains("circle", page.Text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("radius", page.Text, StringComparison.OrdinalIgnoreCase);
            Assert.True(ImageCodecs.TryReadInfo(await File.ReadAllBytesAsync(path, ct), out var info));
            Assert.Equal(decoded.Width, info.Width);
            Assert.Equal(decoded.Height, info.Height);
            Assert.All(page.Lines, line =>
            {
                Assert.Equal(4, line.Box.Length);
                Assert.All(line.Box, v => Assert.InRange(v, 0, 1));
            });
            timer.Restart();
            var photo = await queue.ReadPhotoAsync(bytes, Modes.Photo, Path.Combine(directory.FullName, "flat.png"), ct);
            output.WriteLine($"Photo {timer.ElapsedMilliseconds} ms including UVDoc load. {photo.Recognition}");
            Assert.NotNull(photo.Recognition);
            Assert.True(photo.Recognition.Unwarped);
            Assert.False(photo.Recognition.UsedFallback);
            Assert.NotEmpty(photo.Lines);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task FastModeReadsParallelParagraphsByColumnWithoutExtractingStructure()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var pageImage = RenderPage("ocr-columns", paper =>
            {
                var columns = new Div { Style = "display:flex; flex-direction:row; width:100%; gap:68px;" };
                foreach (var paragraph in new[]
                {
                    "A radius is a line from the center of the circle to a point on the edge. Every radius has the same length. Draw the first line from the center to the top of the circle.",
                    "A diameter connects two opposite points on the edge of a circle. It runs through the center. Its length is twice that of the radius. Mark the second point at the bottom."
                })
                    columns.Children.Add(new Div
                    {
                        Style = "flex:1; min-width:0px;",
                        Children = { new Text(paragraph) { Style = "font-size:23px; line-height:1.5; color:#111111;" } }
                    });
                paper.Children.Add(columns);
            });
            using var queue = new OcrEngineQueue();
            var page = await queue.ReadPhotoAsync(pageImage, Modes.Fast, Path.Join(directory.FullName, "page.png"),
                TestContext.Current.CancellationToken);
            output.WriteLine(page.Text);
            Assert.True(page.Recognition is { LayoutRegions: >= 2, Tables: 0, Unwarped: false, UsedFallback: false });
            Assert.Empty(page.FormulaRegions);
            Assert.Empty(page.FigureRegions);
            Assert.Equal(string.Join('\n', page.Lines.Select(l => l.Text)), page.Text);
            var columns = page.Lines.Select(l => l.Box[0] < .5 ? 0 : 1).ToArray();
            Assert.True(columns.Count(c => c == 0) >= 3);
            Assert.True(columns.Count(c => c == 1) >= 3);
            Assert.Equal(columns.Order(), columns);
        }
        finally { directory.Delete(true); }
    }

    private static byte[] RenderPage(string name, Action<Div> fill)
    {
        var fonts = new FontCollection();
        var font = new[] { Environment.GetEnvironmentVariable("LEARNFAST_TEST_FONT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "arial.ttf"),
            "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc" }.FirstOrDefault(File.Exists);
        Assert.NotNull(font);
        fonts.RegisterFile(font);
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(840, 610) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new DefaultTextEngine(fonts, defaultFontFamilies: fonts.FamilyNames),
            platform.Dispatcher, platform.HeadlessSettings, options);
        var paper = new Div { Style = "display:flex; flex-direction:column; width:100%; height:100%; background-color:#ffffff; padding:38px; gap:22px;" };
        fill(paper);
        host.Mount(paper);
        host.RunFrame();
        var snapshot = host.CaptureSnapshot(1);
        Assert.NotNull(snapshot);
        VisualEvidence.Capture(snapshot, name);
        return File.ReadAllBytes(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, $"../../../../../artifacts/screens/{name}.png")));
    }

    private static byte[] RenderTable() => RenderPage("ocr-tables", paper =>
    {
        paper.Children.Add(new Text("Geometry and the unit circle") { Style = "font-size:32px; font-weight:700; color:#111111;" });
        paper.Children.Add(new Text("The radius is measured from the center to the edge.") { Style = "font-size:24px; color:#111111;" });
        var table = new Div { Style = "display:flex; flex-direction:column; width:100%; border:1px solid #111111;" };
        foreach (var cells in new[] { "Number|Radius|Diameter", "One|12 cm|24 cm", "Two|15 cm|30 cm",
            "Three|18 cm|36 cm", "Four|21 cm|42 cm", "Five|24 cm|48 cm" })
        {
            var row = new Div { Style = "display:flex; flex-direction:row; width:100%;" };
            foreach (var cell in cells.Split('|'))
                row.Children.Add(new Div { Style = "flex:1; border:1px solid #111111; padding:10px;",
                    Children = { new Text(cell) { Style = "color:#111111; font-size:23px;" } } });
            table.Children.Add(row);
        }
        paper.Children.Add(table);
        paper.Children.Add(new Text("The diameter is twice the radius of the same circle.") { Style = "font-size:24px; color:#111111;" });
    });
}
