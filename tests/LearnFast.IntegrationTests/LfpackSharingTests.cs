using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Infrastructure.Packaging;
using LearnFast.Infrastructure.Persistence;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>分享的两个独立授权、清单可达性、原件绑定、旧包兼容与失败回滚。</summary>
public sealed class LfpackSharingTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("lf-share-");
    private string Pack => Path.Combine(_directory.FullName, "course.lfpack");
    private FileSystemCourseRepository Repo => new(_directory.FullName);
    private static ContractsJsonContext Json => ContractsJsonContext.Default;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task ExportsCannotReplaceAnyCourseOrApplicationSettingsEvenThroughDirectoryLinks()
    {
        var repo = Repo;
        var config = Path.Combine(_directory.FullName, "settings");
        var store = new ExportFileStore(repo, config);
        var service = new LfpackArchiveService(repo, exports: store);
        await repo.SaveManifestAsync(new() { Id = "c", Title = "Preserve" }, cancellationToken: Ct);
        var original = Path.Combine(repo.GetCourseDirectory("c"), "course.json");
        var bytes = await File.ReadAllBytesAsync(original, Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExportAsync("c", original, cancellationToken: Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteTextAsync(
            Path.Combine(repo.GetCourseDirectory("other"), "topics/test.json"), "bad", Ct));
        Assert.False(Directory.Exists(repo.GetCourseDirectory("other")));
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteTextAsync(Path.Combine(config, "app_settings.json"), "bad", Ct));
        if (OperatingSystem.IsLinux())
        {
            var link = Path.Combine(_directory.FullName, "shortcut");
            Directory.CreateSymbolicLink(link, "Courses");
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteTextAsync(Path.Combine(link, "c/course.json"), "bad", Ct));
            var alias = Path.Combine(_directory.FullName, "course.lnk");
            File.CreateSymbolicLink(alias, original);
            await Assert.ThrowsAsync<InvalidOperationException>(() => store.WriteTextAsync(alias, "bad", Ct));
        }
        Assert.Equal(bytes, await File.ReadAllBytesAsync(original, Ct));
        var normal = Path.Combine(_directory.FullName, "Courses-export", "cards.csv");
        await store.WriteTextAsync(normal, "original", Ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.WriteTextAsync(normal, "cancelled", new CancellationToken(true)));
        Assert.Equal("original", await File.ReadAllTextAsync(normal, Ct));
        await store.WriteTextAsync(normal, "new", Ct);
        Assert.Equal("new", await File.ReadAllTextAsync(normal, Ct));
        Assert.Empty(_directory.GetFiles("*.tmp", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData("reviews.jsonl", "null")]
    [InlineData("reviews.jsonl", "long")]
    [InlineData("reviews.json", """{"cards":null}""")]
    [InlineData("sources/s/source.json", """{"source_id":"s","title":"book","source_kind":"pdf","raw_sha256":"file","pages":[null]}""")]
    [InlineData("assets/mismatch.jpg", "png")]
    public async Task InvalidNestedDataIsRejectedBeforePublishing(string file, string content)
    {
        var files = MinimalFiles();
        var png = CreatePng();
        files[file] = content switch
        {
            "long" => new byte[65537], "png" => png, _ => System.Text.Encoding.UTF8.GetBytes(content)
        };
        WriteArchive(files, pack => pack with { IncludesProgress = true, IncludesSources = true });
        await Assert.ThrowsAsync<InvalidDataException>(() => new LfpackArchiveService(Repo).ImportAsync(Pack, "copy", cancellationToken: Ct));
        Assert.DoesNotContain(_directory.GetDirectories("*", SearchOption.AllDirectories),
            d => d.Name == "copy" || d.Name.StartsWith(".staging-", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CorrectImageEncodingSurvivesExportAndReopen()
    {
        var repo = Repo;
        await repo.SaveManifestAsync(new() { Id = "c", Title = "图" }, cancellationToken: Ct);
        var folder = Directory.CreateDirectory(Path.Combine(repo.GetCourseDirectory("c"), "assets"));
        var service = new LfpackArchiveService(repo);
        var png = CreatePng();
        await File.WriteAllBytesAsync(Path.Combine(folder.FullName, "figure.png"), png, Ct);
        await service.ExportAsync("c", Pack, cancellationToken: Ct);
        await service.ImportAsync(Pack, "copy", cancellationToken: Ct);
        Assert.Equal(png, await File.ReadAllBytesAsync(Path.Combine(repo.GetCourseDirectory("copy"), "assets/figure.png"), Ct));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task RoundTripOnlySelectedDataAndRebindExam(bool sources, bool progress)
    {
        var repo = Repo;
        var root = repo.GetCourseDirectory("c");
        await repo.SaveManifestAsync(new() { Id = "c", Title = "课程", Citations = new()
        {
            ["e"] = new() { SourceId = "s", Locator = new() { Kind = "page", Page = 1 }, Quote = "摘录" }
        } }, cancellationToken: Ct);
        var source = await PrepareOriginalAsync();
        await repo.SaveSourceAsync("c", source, Ct);
        await repo.SaveProgressAsync("c", new() { TotalAttempts = 17 }, Ct);
        var card = new FsrsCardStatePayload { CardId = "card" };
        await repo.SaveReviewsAsync("c", new() { Cards = new() { ["card"] = card } },
            new() { EntryId = "log", CardId = "card", Rating = 2, Before = card, After = card }, Ct);
        await repo.SaveExamAsync("c", new() { CourseId = "c", ExamId = "current", QuestionIds = ["q"],
            DraftAnswers = new() { ["q"] = "private answer" } }, Ct);

        foreach (var item in new[] { "sources/s/raw/unused.mp4", "sources/s/raw/staging.tmp.pdf", "sources/s/pages/old.png",
            "sources/s/source.json.bak", "sources/s/private.txt", "topics/removed.json", "assets/config.json", "assets/weights.onnx",
            "edits/secret.json", "tutor/other.json", "exams/current.json.bak" })
        {
            var path = Path.Combine(root, item);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, "do not share", Ct);
        }
        await File.WriteAllTextAsync(Path.Combine(root, "assets/a.svg"), """<svg xmlns="http://www.w3.org/2000/svg"><circle r="2"/></svg>""", Ct);
        var service = new LfpackArchiveService(repo);
        var pack = await service.ExportAsync("c", Pack, new LfpackExportOptions(sources, progress), cancellationToken: Ct);
        var expected = new List<string> { "course.json", "assets/a.svg" };
        if (sources) expected.AddRange(["sources/s/source.json", $"sources/s/raw/{source.Original!.Sha256[7..]}.png", "sources/s/pages/one.png"]);
        if (progress) expected.AddRange(["progress.json", "reviews.json", "reviews.jsonl", "exams/current.json"]);
        Assert.Equal(expected.Order(), pack.Entries.Select(e => e.RelativePath).Order());
        using (var zip = ZipFile.OpenRead(Pack))
            Assert.Equal(expected.Append(LfpackArchiveService.ManifestEntryName).Order(), zip.Entries.Select(e => e.FullName).Order());
        var restored = await service.ImportAsync(Pack, "copy", cancellationToken: Ct);
        Assert.Equal("摘录", restored.Citations["e"].Quote);
        var loaded = await repo.LoadSourceAsync("copy", "s", Ct);
        Assert.Equal(sources, loaded is not null);
        if (sources)
        {
            Assert.False(loaded!.OriginalUnavailable);
            Assert.Equal(LearnFastDomainConstants.TrustLevels.ExternalUntrusted, loaded.TrustLevel);
            Assert.Equal(source.Original, loaded.Original);
        }
        Assert.Equal(progress ? 17 : 0, (await repo.LoadProgressAsync("copy", Ct)).TotalAttempts);
        var exam = await repo.LoadExamAsync("copy", "current", Ct);
        Assert.Equal(progress, exam is not null);
        if (progress)
        {
            Assert.Equal("copy", exam!.CourseId);
            Assert.Equal("private answer", exam.DraftAnswers["q"]);
        }
        Assert.Empty(Directory.GetFiles(repo.GetCourseDirectory("copy"), "*.bak", SearchOption.AllDirectories));
    }

    private static byte[] CreatePng()
    {
        using var png = new MemoryStream();
        ImageCodecs.Encode(new byte[12], 2, 2, PixelFormat.Bgr24, ImageFormat.Png, png, stride: 6, cancellationToken: Ct);
        return png.ToArray();
    }

    private async Task<SourceManifestPayload> PrepareOriginalAsync()
    {
        var folder = Path.Combine(Repo.GetCourseDirectory("c"), "sources/s");
        Directory.CreateDirectory(Path.Combine(folder, "pages"));
        Directory.CreateDirectory(Path.Combine(folder, "raw"));
        var bytes = CreatePng();
        var hash = Hash(bytes);
        await File.WriteAllBytesAsync(Path.Combine(folder, $"raw/{hash[7..]}.png"), bytes, Ct);
        await File.WriteAllBytesAsync(Path.Combine(folder, "pages/one.png"), bytes, Ct);
        return new() { SourceId = "s", Title = "资料", SourceKind = LearnFastDomainConstants.SourceKinds.Image, RawSha256 = hash,
            Original = new("png", hash), Pages = [new() { PageNumber = 1, ImagePath = "pages/one.png", Text = "摘录和未公开的信息" }] };
    }

    [Fact]
    public async Task StaleOriginalOrExceededLimitDoesNotReplaceExistingExportAndCanBeOmitted()
    {
        var repo = Repo;
        await repo.SaveManifestAsync(new() { Id = "c", Title = "Test" }, cancellationToken: Ct);
        var source = await PrepareOriginalAsync();
        await repo.SaveSourceAsync("c", source, Ct);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(repo.GetCourseDirectory("c"), "sources/s/raw")));
        await File.WriteAllTextAsync(file, "corrupt", Ct);
        await File.WriteAllTextAsync(Pack, "previous", Ct);
        var service = new LfpackArchiveService(repo);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExportAsync("c", Pack, cancellationToken: Ct));
        Assert.Equal("previous", await File.ReadAllTextAsync(Pack, Ct));
        using (var large = File.OpenWrite(file)) large.SetLength(LfpackArchiveService.DefaultMaxSingleEntryBytes + 1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ExportAsync("c", Pack, cancellationToken: Ct));
        Assert.Equal("previous", await File.ReadAllTextAsync(Pack, Ct));
        Assert.Empty(_directory.GetFiles("*.tmp"));
        await service.ExportAsync("c", Pack, new LfpackExportOptions(), cancellationToken: Ct);
        await service.ImportAsync(Pack, "compact", cancellationToken: Ct);
        await repo.SaveSourceAsync("c", source with { Original = null }, Ct);
        var export = await service.ExportAsync("c", Pack, cancellationToken: Ct);
        Assert.DoesNotContain(export.Entries, item => item.RelativePath.Contains("/raw/", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("topics/orphan.json")]
    [InlineData("sources/s/pages/unreferenced.png")]
    [InlineData("sources/s/raw/unreferenced.srt")]
    [InlineData("assets/config.json")]
    [InlineData("exams/current.json")]
    [InlineData("sources/s/../../topic.json")]
    [InlineData("assets/nested/run.txt")]
    public async Task DeclaringAnUnrelatedFileDoesNotAuthorizeIt(string path)
    {
        var files = MinimalFiles();
        files[path] = "{}"u8.ToArray();
        WriteArchive(files);
        await RejectAsync();
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("wrong")]
    [InlineData("hidden")]
    [InlineData("format")]
    [InlineData("null-list")]
    [InlineData("null-entry")]
    public async Task RejectUnusableReferencesAndMalformedDeclarationsBeforePublish(string kind)
    {
        var files = MinimalFiles();
        var hash = Hash("1"u8.ToArray());
        files["sources/s/source.json"] = JsonSerializer.SerializeToUtf8Bytes(new SourceManifestPayload
        {
            SourceId = "s", Title = "file", RawSha256 = hash, Original = new("srt", hash),
            SourceKind = LearnFastDomainConstants.SourceKinds.Subtitle
        }, Json.SourceManifestPayload);
        if (kind != "missing") files[$"sources/s/raw/{hash[7..]}.srt"] = kind == "wrong" ? "2"u8.ToArray() : "1"u8.ToArray();
        WriteArchive(files, manifest => kind switch
        {
            "hidden" => manifest with { IncludesSources = false },
            "format" => manifest with { FormatVersion = 2 },
            "null-list" => manifest with { Entries = null! },
            "null-entry" => manifest with { Entries = [null!, .. manifest.Entries.Skip(1)] },
            _ => manifest
        });
        await RejectAsync();
    }

    [Fact]
    public async Task TotalIncludesTheManifestAndBoundIsInclusive()
    {
        var files = MinimalFiles();
        WriteArchive(files);
        long size;
        using (var zip = ZipFile.OpenRead(Pack)) size = zip.Entries.Sum(e => e.Length);
        var service = new LfpackArchiveService(Repo);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ImportAsync(Pack, "copy", maxTotalBytes: size - 1, cancellationToken: Ct));
        Assert.False(Directory.Exists(Repo.GetCourseDirectory("copy")));
        await service.ImportAsync(Pack, "copy", maxTotalBytes: size, cancellationToken: Ct);
    }

    private async Task RejectAsync()
    {
        var service = new LfpackArchiveService(Repo);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ImportAsync(Pack, "copy", cancellationToken: Ct));
        Assert.DoesNotContain(_directory.GetDirectories("*", SearchOption.AllDirectories),
            d => d.Name == "copy" || d.Name.StartsWith(".staging-", StringComparison.Ordinal));
    }

    private static Dictionary<string, byte[]> MinimalFiles() => new()
    {
        ["course.json"] = JsonSerializer.SerializeToUtf8Bytes(new CourseManifestPayload { Id = "c", Title = "T" }, Json.CourseManifestPayload)
    };

    private static string Hash(byte[] bytes) => $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}";

    private void WriteArchive(Dictionary<string, byte[]> files, Func<LfpackManifestPayload, LfpackManifestPayload>? change = null)
    {
        var metadata = new LfpackManifestPayload
        {
            CourseId = "c", Title = "T",
            Entries = files.Select(kv => new LfpackEntryPayload(kv.Key, kv.Value.Length, Hash(kv.Value))).ToList()
        };
        using var zip = ZipFile.Open(Pack, ZipArchiveMode.Create);
        using (var entry = zip.CreateEntry(LfpackArchiveService.ManifestEntryName).Open())
            JsonSerializer.Serialize(entry, change?.Invoke(metadata) ?? metadata, Json.LfpackManifestPayload);
        foreach (var (path, bytes) in files)
        {
            using var entry = zip.CreateEntry(path).Open();
            entry.Write(bytes);
        }
    }

    [Fact]
    public void DesktopSharingStartsPrivateAndEachButtonChangesOnlyItsOwnOption()
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1200, 1080) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var exports = new List<LfpackExportOptions>();
        host.Mount(new EnhancersAndShareView
        {
            Config = new(), Palette = ThemePalette.WarmPaper, OnExportLfpack = exports.Add
        });
        host.RunFrame();
        var ms = 0;
        void Click(string key)
        {
            var element = host.Root.Accessibility.FindFirstByName(AppStrings.Get(key));
            Assert.NotNull(element);
            var rect = element.Element.GetBoundingClientRect();
            var point = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            ms += 500;
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(ms)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(ms + 20)));
            platform.RunFrame();
            host.RunFrame();
        }
        Click("share.export_lfpack");
        Click("share.sources_off");
        Click("share.export_lfpack");
        Click("share.include_progress_off");
        Click("share.export_lfpack");
        Click("share.sources_on");
        Click("share.export_lfpack");
        Assert.Equal(new LfpackExportOptions[] { new(), new(true, false), new(true, true), new(false, true) }, exports);
    }
}
