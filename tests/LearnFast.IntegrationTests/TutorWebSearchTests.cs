using System.Net;
using System.Net.Http.Headers;
using System.Text;
using LearnFast.Agent.Runners;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Grading;
using LearnFast.Core.Tutor;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Tutor;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>搜索的输入、输出和网络访问都独立于课程工具。正常测试仅提供固定的内存响应。</summary>
public sealed class TutorWebSearchTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lf-web-search-");
    public void Dispose() => _root.Delete(true);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly TutorWebSourcePayload Source = new("A study of angles", "Sample", "10.1234/example");

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            return Task.FromResult(response(request));
        }
    }

    [Fact]
    public async Task PublicSearchUsesASeparateQueryAndOnlyAcceptsBoundedBibliographicFields()
    {
        var handler = new Handler(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            Assert.Equal("https://api.crossref.org/works", request.RequestUri!.GetLeftPart(UriPartial.Path));
            Assert.Contains("query.bibliographic=%E8%A7%92%26rows%3D100", request.RequestUri.Query, StringComparison.Ordinal);
            Assert.Contains("&rows=5&select=DOI,title,publisher", request.RequestUri.Query, StringComparison.Ordinal);
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""
                  {"status":"ok","message":{"items":[
                    {"DOI":"10.1234/example","title":["A study of angles"],"publisher":"Sample","URL":"ignored"},
                    {"DOI":"10.1234/EXAMPLE","title":["duplicate"]},
                    {"DOI":"file:///local","title":["invalid"]},null,
                    {"DOI":"10.1234/other","title":[]}
                  ]}}
                  """, Encoding.UTF8, "application/json")
            };
        });
        using var http = new HttpClient(handler);
        var client = new CrossrefWebSearch(http);
        Assert.Equal(Source, Assert.Single(await client.SearchAsync("角&rows=100", Ct)));
        await Assert.ThrowsAsync<ArgumentException>(() => client.SearchAsync(new string('a', TutorWebSources.MaxQueryLength + 1), Ct));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task RejectsRedirectsAndLargeResponsesWithoutFurtherRequests()
    {
        var attempt = 0;
        var handler = new Handler(_ => ++attempt == 1 ?
            new(HttpStatusCode.Found) { Headers = { Location = new Uri("https://example.org/") } } :
            new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[1024 * 1024])
                { Headers = { ContentType = new MediaTypeHeaderValue("application/json") } } });
        using var http = new HttpClient(handler);
        var client = new CrossrefWebSearch(http);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.SearchAsync("test", Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.SearchAsync("test", Ct));
        Assert.Equal(2, handler.Calls);
    }

    private sealed class Search : ITutorWebSearch
    {
        public string? Query { get; private set; }
        public CancellationToken Token { get; private set; }
        public bool Wait { get; set; }
        public async Task<IReadOnlyList<TutorWebSourcePayload>> SearchAsync(string query, CancellationToken ct = default)
        {
            Query = query;
            Token = ct;
            if (Wait) await Task.Delay(Timeout.Infinite, ct);
            return [Source];
        }
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public void NarrowTutorRequiresExplicitSearchAndAttachmentAndCancelsWhenLeavingTheConversation(string locale)
    {
        using var culture = AppStrings.PushScopedCulture(locale);
        var search = new Search();
        using var runtime = new DesktopAppRuntime(Path.Join(_root.FullName, "cfg"), Path.Join(_root.FullName, "data"),
            new InMemoryMasterKeyProvider(), useFakeAi: true, webSearch: search);
        var state = new TutorPageState { CourseId = "private", DraftInput = "private draft" };
        using var window = new InteractionWindow(420, 1700);
        window.Mount(new MainPage { Runtime = runtime, TutorState = state, InitialTab = MainPage.TabTutor, InitialLanguage = locale });
        Assert.Null(search.Query);
        window.Click(AppStrings.Get("web.title"));
        Assert.Null(search.Query);
        window.Type(AppStrings.Get("web.query"), "angles");
        window.Click(AppStrings.Get("web.run"));
        window.WaitFor(Source.Title);
        Assert.Equal("angles", search.Query);
        Assert.Null(state.Attachment);
        window.Bounds("DOI " + Source.Doi);
        window.Click(AppStrings.Get("web.attach"));
        Assert.Equal(Source, state.Attachment);
        Assert.Equal("private draft", state.DraftInput);
        Assert.Null(state.WebSearch);
        window.Capture("web-source-" + locale);
        window.Click(AppStrings.Get("web.remove"));
        Assert.Null(state.Attachment);
        search.Wait = true;
        window.Click(AppStrings.Get("web.title"));
        window.Type(AppStrings.Get("web.query"), "public");
        window.Click(AppStrings.Get("web.run"));
        Assert.Equal("public", search.Query);
        Assert.False(search.Token.IsCancellationRequested);
        window.Click(AppStrings.Get("tutor.tab_side"));
        Assert.True(search.Token.IsCancellationRequested);
        Assert.Null(state.WebSearch);
        Assert.Empty(state.Messages);
    }

    [Fact]
    public async Task LiveSearchOnlyWhenRequested()
    {
        if (Environment.GetEnvironmentVariable("LEARNFAST_CHECK_CROSSREF") != "1") return;
        using var http = SafeHttpClientFactory.CreatePublicHttpsClient();
        var results = await new CrossrefWebSearch(http).SearchAsync("trigonometry", Ct);
        Assert.InRange(results.Count, 1, TutorWebSources.MaxResults);
        Assert.All(results, item => Assert.True(TutorWebSources.IsValid(item)));
    }
}

public sealed partial class M21TutorEndToEndAndUiTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExternalBibliographyIsFencedAndPersistedSeparatelyFromCitations(bool tools)
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("lf-web-turn-");
        try
        {
            var (repo, retrieval, memory, conversations, manifest, _) = await SeedCourseAndIndexAsync(dir.FullName, ct);
            var grading = new GradingEngine();
            var client = new ScriptedTutorFakeChatClient(tools);
            var tutor = new TutorService(repo, retrieval, memory, conversations, new TutorRoleRunner(() => client, grading),
                grading, () => new CapabilityProfile { SupportsTools = tools, ContextWindowTokens = 8192 });
            var web = new TutorWebSourcePayload("External study [c777]", "School", "10.1234/angles");
            var request = new TutorTurnRequestPayload
            {
                ConversationId = "conversation", CourseId = manifest.Id, UserPrompt = "请解释参考角", WebSource = web
            };
            var response = await tutor.SendTurnAsync(request, BaseNow, ct);
            Assert.True(response.TurnHasUntrustedExternalInput);
            Assert.Equal(web, response.WebSource);
            Assert.DoesNotContain(response.Citations, item => item.CitationId == "c777" || item.SourceId == web.Doi);
            Assert.All(response.PendingApprovals, item => Assert.True(item.RequiresDoubleConfirm));
            var prompt = string.Join("\n", client.RecordedRequests.First().Select(message => message.Text));
            Assert.Contains("external_bibliography", prompt, StringComparison.Ordinal);
            Assert.Contains(web.Title, prompt, StringComparison.Ordinal);
            var saved = await conversations.LoadAsync(manifest.Id, "conversation", ct);
            Assert.Equal(web, saved!.Messages.Last().WebSource);
            Assert.Null(saved.Messages.First().WebSource);
            var hint = await tutor.SendTurnAsync(request with { ConversationId = "hint", ActiveExercisePrompt = "练习" }, BaseNow, ct);
            Assert.Null(hint.WebSource);
            var side = await tutor.SendTurnAsync(request with { ConversationId = "side", IsSideQuestion = true }, BaseNow, ct);
            Assert.Null(side.WebSource);
        }
        finally { DeleteDirectoryForce(dir.FullName); }
    }
}
