using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Packaging;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.IntegrationTests;

/// <summary>所有 HTTP 响应由进程内处理器提供。读取、确认、检索、分享和回查走实际课程仓储。</summary>
public sealed class TextMaterialTests : IDisposable
{
    private const string Origin = "https://notes.example/";
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("lf-text-");
    private FileSystemCourseRepository Repo => new(_dir.FullName);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public void Dispose() => CookPipelineG7Tests.DeleteDirectoryForce(_dir);

    [Fact]
    public async Task PasteAndFilesRequireConfirmationAndKeepMarkdownAsData()
    {
        using var runtime = new DesktopAppRuntime(Path.Combine(_dir.FullName, "config"), _dir.FullName,
            new InMemoryMasterKeyProvider(), useFakeAi: true);
        var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabNewCourse };
        var txt = Path.Combine(_dir.FullName, "lecture.TXT");
        var md = Path.Combine(_dir.FullName, "handout.md");
        await File.WriteAllTextAsync(txt, "\uFEFFFirst\r\nSecond", Ct);
        await File.WriteAllTextAsync(md, "![Figure](https://notes.example/figure.png)", Ct);
        await page.PrepareMaterialsAsync(null, [txt, md], pasted: "课堂笔记\n\n补充文字");
        var review = Assert.IsType<IngestReviewState>(page.IngestState);
        Assert.Equal(["课堂笔记\n\n补充文字", "First\nSecond", "![Figure](https://notes.example/figure.png)"],
            review.Sources.Select(s => s.Pages.Single().Text));
        Assert.All(review.Sources, s =>
        {
            Assert.Equal(Kinds.Text, s.SourceKind);
            Assert.Equal(Status.PendingCheck, s.Pages.Single().Status);
        });
        Assert.Null(review.Sources[0].Original);
        Assert.Equal("txt", review.Sources[1].Original!.Extension);
        Assert.Equal("md", review.Sources[2].Original!.Extension);
        Assert.Empty(DocumentChunker.BuildConfirmedChunks(review.Sources).Chunks);
        Assert.False(review.CanEnterPlanning());
        review.ConfirmAllEligiblePages();
        Assert.True(review.CanEnterPlanning());
        Assert.Equal(3, DocumentChunker.BuildConfirmedChunks(review.Sources).Chunks.Count);
    }

    [Fact]
    public async Task RedirectedArticleKeepsItsOriginalParagraphNumbersThroughReviewSearchAndOfflineSharing()
    {
        using var runtime = new DesktopAppRuntime(Path.Combine(_dir.FullName, "config"), _dir.FullName,
            new InMemoryMasterKeyProvider(), useFakeAi: true);
        var repo = runtime.CourseRepository;
        var course = new LearnFast.Contracts.Course.CourseManifestPayload { Id = "c", Title = "Web" };
        await repo.SaveManifestAsync(course, cancellationToken: Ct);
        var handler = new Responses(uri => uri.AbsolutePath == "/" ? Redirect("/chapter#header") : Html("""
            <html><head><title>Site title</title></head><body>
            <header>Index</header><main>
            <nav><a href="https://notes.example/a">navigation</a></nav>
            <h1>Chapters &amp; notes</h1>
            <p>Quadratic <strong title="1 > 0">functions</strong><!-- skip --> &lt; 10</p>
            <script>if (true) { const x = "</main><p>bad"; }</script>
            <style>p { display: block }</style>
            <div hidden>some text</div><div aria-hidden = "TRUE">name</div>
            <p style="color:red; DISPLAY: none !important;">banner</p><span style="visibility:hidden">ignore</span>
            <form>log in</form><iframe src="/private">frame</iframe>
            <table><tr><td>列一</td><td>列二</td></tr></table>
            <p>末段&#x3002;<img src="/image"></p></main><aside>Links</aside></body></html>
            """));
        using var http = new HttpClient(handler);
        var web = new WebMaterialReader(runtime.TextMaterials, http);
        var source = await web.ReadAsync("c", "web", Origin + "#a", Ct);
        Assert.Equal(Origin + "chapter", source.SourceUrl);
        Assert.Equal(Kinds.Web, source.SourceKind);
        Assert.Equal(LearnFastDomainConstants.TrustLevels.ExternalUntrusted, source.TrustLevel);
        Assert.Equal(["Chapters & notes", "Quadratic functions < 10", "列一 列二", "末段。"], source.Pages.Select(p => p.Text));
        Assert.Empty((await runtime.LibrarySearch.SearchAsync([course], "Quadratic", Ct)).Sources);
        var review = new IngestReviewState([source]);
        review.MovePageOrder("web", 2, -1);
        review.ConfirmAllEligiblePages();
        source = review.Sources.Single();
        Assert.Equal(2, source.Pages[0].PageNumber);
        await repo.SaveSourceAsync("c", source, Ct);
        await runtime.IndexSourcesAsync(course, Ct);
        var match = Assert.Single((await runtime.LibrarySearch.SearchAsync([course], "Quadratic", Ct)).Sources);
        Assert.Equal("url", match.Locator.Kind);
        Assert.Equal("p2", match.Locator.Anchor);
        Assert.Equal(2, match.Locator.Segment);
        Assert.Equal(source.SourceUrl, match.Locator.Url);
        var evidence = SourceEvidence.Resolve(source, match.Locator, excerpt: "Quadratic", cancellationToken: Ct)!;
        Assert.NotNull(evidence);
        Assert.Null(SourceEvidence.Resolve(source, match.Locator with { Anchor = "p1" }, cancellationToken: Ct));
        var citation = evidence.Cite("Quadratic functions");
        await repo.SaveManifestAsync(course with { Citations = new() { [evidence.CitationId] = citation } }, cancellationToken: Ct);
        var path = Path.Combine(_dir.FullName, "web.lfpack");
        var service = new LfpackArchiveService(repo);
        await service.ExportAsync("c", path, cancellationToken: Ct);
        var imported = await service.ImportAsync(path, "copy", cancellationToken: Ct);
        var restored = await runtime.Ingest.ResolveCitationAsync(imported.Id, imported.Citations[evidence.CitationId], Ct);
        Assert.Equal("Quadratic functions < 10", restored!.Text);
        Assert.Equal([Origin, Origin + "chapter"], handler.Requests);
    }

    [Theory]
    [InlineData("http://notes.example/")]
    [InlineData("https://user:pw@notes.example/page")]
    [InlineData("https://localhost/")]
    [InlineData("https://[::1]/")]
    [InlineData("https://192.168.0.1/")]
    [InlineData("https://notes.example/read?code=1")]
    [InlineData("file:///tmp/notes")]
    public async Task RejectsDisallowedUserAddressBeforeSendingAnything(string address)
    {
        var handler = new Responses(_ => Html("bad"));
        using var http = new HttpClient(handler);
        var web = new WebMaterialReader(new(Repo), http);
        await Assert.ThrowsAsync<InvalidDataException>(() => web.ReadAsync("c", "web", address, Ct));
        Assert.Empty(handler.Requests);
        Assert.False(Directory.Exists(Repo.GetCourseDirectory("c")));
    }

    [Theory]
    [InlineData("https://other.example/topic", 1)]
    [InlineData("https://notes.example:444/topic", 1)]
    [InlineData("http://notes.example/topic", 1)]
    [InlineData("/topic?q=1", 1)]
    [InlineData("/loop", 6)]
    public async Task RedirectChecksOriginAndCountBeforeFollowing(string location, int count)
    {
        var handler = new Responses(_ => Redirect(location));
        using var http = new HttpClient(handler);
        var web = new WebMaterialReader(new(Repo), http);
        await Assert.ThrowsAsync<InvalidDataException>(() => web.ReadAsync("c", "web", Origin, Ct));
        Assert.Equal(count, handler.Requests.Count);
        Assert.Null(await Repo.LoadSourceAsync("c", "web", Ct));
    }

    [Fact]
    public async Task TextAndHtmlUseStrictDecodingAndBoundedParsing()
    {
        using var client = new HttpClient(new Responses(uri => uri.AbsolutePath switch
        {
            "/plain" => new() { Content = new StringContent("1 < 3\n\nÉlève", Encoding.Latin1, "text/plain") },
            "/utf8" => new() { Content = new ByteArrayContent([255, 254]) { Headers = { ContentType = new("text/plain") } } },
            "/charset" => new() { Content = new StringContent("文字", Encoding.Unicode, "text/html") },
            "/ascii" => new() { Content = new ByteArrayContent([194, 162]) { Headers = { ContentType = MediaTypeHeaderValue.Parse("text/plain; charset=us-ascii") } } },
            "/binary" => new() { Content = new StringContent("garbage", Encoding.UTF8, "image/png") },
            "/size" => Html(new string('a', 4 * 1024 * 1024 + 1)),
            "/long" => Html(new string('b', TextMaterialReader.MaxBytes + 1)),
            "/pages" => Html(string.Concat(Enumerable.Repeat("<p>b", 1001))),
            "/depth" => Html(string.Concat(Enumerable.Repeat("<div>", 129))),
            "/tag" => Html("<div a='" + new string('a', 17000) + "'>a"),
            "/empty" => Html("<script>unclosed"),
            _ => Html("<p>Real 2 < 3<p>more <i>text</i> <script>unclosed")
        }));
        var reader = new WebMaterialReader(new(Repo), client);
        foreach (var suffix in new[] { "utf8", "charset", "ascii", "binary", "size", "long", "pages", "depth", "tag", "empty" })
            await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAsync("c", "bad", Origin + suffix, Ct));
        Assert.Null(await Repo.LoadSourceAsync("c", "bad", Ct));
        var plain = await reader.ReadAsync("c", "plain", Origin + "plain", Ct);
        Assert.Equal(["1 < 3", "Élève"], plain.Pages.Select(p => p.Text));
        var html = await reader.ReadAsync("c", "html", Origin, Ct);
        Assert.Equal(["Real 2 < 3", "more text"], html.Pages.Select(p => p.Text));
    }

    [Fact]
    public async Task CancelledDownloadLeavesNoDraftOrSource()
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var repo = Repo;
        var handler = new Responses(_ => { cts.Cancel(); return Html("data"); });
        using var client = new HttpClient(handler);
        var web = new WebMaterialReader(new(repo), client);
        string draftId;
        using (var draft = new MaterialDraft(repo))
        {
            draftId = draft.Id;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => web.ReadAsync(draftId, "web", Origin, cts.Token));
            Assert.Null(await repo.LoadSourceAsync(draftId, "web", Ct));
        }
        Assert.False(Directory.Exists(repo.GetCourseDirectory(draftId)));
    }

    [Fact]
    public async Task AttachingReviewedMaterialRechecksTargetVersionWithoutLosingDraft()
    {
        var repo = Repo;
        var course = new LearnFast.Contracts.Course.CourseManifestPayload { Id = "c", Title = "Original" };
        await repo.SaveManifestAsync(course, cancellationToken: Ct);
        using var draft = new MaterialDraft(repo);
        var pasted = await new TextMaterialReader(repo).PasteAsync(draft.Id, "s", "Notes", "Text", Ct);
        var review = new IngestReviewState([pasted]);
        review.ConfirmAllEligiblePages();
        var path = Path.Combine(repo.GetCourseDirectory("c"), "course.json");
        await File.WriteAllTextAsync(path, """{"id":"c","title":"Updated","schema_version":999}""", Ct);
        await Assert.ThrowsAsync<SchemaVersionMismatchException>(() => draft.AttachAsync("c", review.Sources.Single(), Ct));
        Assert.NotNull(await repo.LoadSourceAsync(draft.Id, "s", Ct));
        Assert.Null(await repo.LoadSourceAsync("c", "s", Ct));
    }

    private static HttpResponseMessage Redirect(string location) =>
        new(HttpStatusCode.Found) { Headers = { Location = new(location, UriKind.RelativeOrAbsolute) } };
    private static HttpResponseMessage Html(string body) =>
        new() { Content = new StringContent(body, Encoding.UTF8, "text/html") };

    private sealed class Responses(Func<Uri, HttpResponseMessage> reply) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Requests.Add(request.RequestUri!.AbsoluteUri);
            return Task.FromResult(reply(request.RequestUri));
        }
    }
}
