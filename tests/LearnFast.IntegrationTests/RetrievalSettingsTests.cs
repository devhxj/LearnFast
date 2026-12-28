using System.Net;
using System.Text;
using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class RetrievalSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static EmbeddingConfigPayload Online => new()
    {
        ProviderType = "online", Endpoint = "https://example.org/v1", Model = "vectors", ApiKey = "fixture", OnlineConsent = true
    };

    [Fact]
    public void ServiceChangeInvalidatesPermissionAndStoredCredential()
    {
        var draft = new RetrievalEditor(Online);
        Assert.Equal(Online.ApiKey, draft.Embedding(Online).ApiKey);
        Assert.Empty(draft.NewKey);
        draft.ChangeEndpoint("https://example.net/v1");
        Assert.False(draft.Consent);
        draft.ToggleConsent();
        Assert.Throws<FormatException>(() => draft.Embedding(Online));
        draft.ChangeKey("other");
        Assert.Throws<FormatException>(() => draft.Embedding(Online));
        draft.ToggleConsent();
        Assert.Equal("other", draft.Embedding(Online).ApiKey);
        draft.ChangeModel("next");
        Assert.False(draft.Consent);
        draft.ChangeEndpoint("https://example.net/v1?key=placeholder");
        Assert.Empty(draft.NewKey);
        draft.ChangeKey("new");
        draft.ToggleConsent();
        Assert.Throws<FormatException>(() => draft.Embedding(Online));
        draft.Choose("local");
        var switched = draft.Embedding(Online);
        Assert.False(switched.OnlineConsent);
        Assert.Null(switched.ApiKey);
        Assert.Null(switched.Endpoint);
        Assert.Equal(new EmbeddingConfigPayload().Model, switched.Model);
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("ja")]
    [InlineData("ko")]
    [InlineData("en")]
    public void CompactSettingsRequireIndependentConsentAndAllowManualRebuild(string locale)
    {
        using var culture = AppStrings.PushScopedCulture(locale);
        var vector = new RetrievalEditor(new EmbeddingConfigPayload());
        var rerank = new RetrievalEditor(new RerankConfigPayload());
        var applied = new List<(RetrievalEditor, bool)>();
        var rebuilt = 0;
        using var window = new InteractionWindow(420, 2200);
        window.Mount(new RetrievalSettingsView
        {
            Palette = ThemePalette.WarmPaper, Layout = window.Layout, Embedding = vector, Rerank = rerank, CourseTitle = "Angles",
            OnApply = (draft, probe) => applied.Add((draft, probe)), OnRebuild = () => rebuilt++
        });
        window.Click(AppStrings.Get("settings.vector_remote"));
        window.Click(AppStrings.Get("settings.rerank_remote"));
        window.Click(AppStrings.Get("settings.test_model"));
        Assert.Empty(applied);
        window.Click(AppStrings.Get("share.consent_no"));
        Assert.True(vector.Consent);
        Assert.False(rerank.Consent);
        window.Click(AppStrings.Get("settings.test_model"));
        Assert.Equal((vector, true), Assert.Single(applied));
        window.Click(AppStrings.Get("settings.retrieval.mode_fts"));
        Assert.False(vector.Consent);
        window.Click(AppStrings.Get("settings.rebuild"));
        Assert.Equal(1, rebuilt);
        window.Capture("retrieval-" + locale);
    }

    [Fact]
    public async Task RerankSettingsBoundDocumentsAndResultsAndRejectImpossibleLimits()
    {
        var old = new RerankConfigPayload { Endpoint = "https://example.org/v1/rerank", Model = "rank", ApiKey = "fixture" };
        var edit = new RetrievalEditor(old) { Candidates = "2", TopK = "3", Timeout = "1" };
        edit.Choose("online");
        edit.ToggleConsent();
        Assert.Throws<FormatException>(() => edit.Rerank(old));
        edit.TopK = "1";
        var handler = new Reply("""{"results":[{"index":0,"relevance_score":0.1},{"index":1,"relevance_score":0.9}]}""");
        using var http = new HttpClient(handler);
        using var service = new RerankService(edit.Rerank(old), http);
        var scores = await service.ScoreAsync("test", ["a", "b", "c"], Ct);
        Assert.NotNull(scores);
        Assert.Equal(1, Assert.Single(scores).Index);
        using var request = JsonDocument.Parse(handler.Body);
        Assert.Equal(2, request.RootElement.GetProperty("documents").GetArrayLength());
        Assert.Equal(1, request.RootElement.GetProperty("top_n").GetInt32());
    }

    [Fact]
    public async Task DuplicateEmbeddingIndexesCannotMixUpPageContents()
    {
        using var http = new HttpClient(new Reply("""{"data":[{"index":0,"embedding":[1,0]},{"index":0,"embedding":[0,1]}]}"""));
        using var client = new HybridEmbeddingClient(httpClient: http);
        var options = new EmbeddingRequestOptions { ProviderType = "online", Endpoint = Online.Endpoint, ApiKey = Online.ApiKey, OnlineConsent = true };
        Assert.Null(await client.EmbedAsync(["page A", "page B"], options, Ct));
    }

    [Fact]
    public async Task RebuildAndFailedSaveKeepTheLastActiveConfiguration()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-retrieval-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Join(dir.FullName, "cfg"), Path.Join(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var course = await runtime.OpenSampleCourseAsync(Ct);
            var index = await runtime.RebuildIndexAsync(course.Id, Ct);
            Assert.True(index.Count > 0);
            Assert.False(index.HasVectors);
            var missing = Path.Join(dir.FullName, "missing");
            Assert.False(await runtime.ProbeEmbeddingAsync(new() { ProviderType = "local", LocalModelDir = missing }, Ct));
            Assert.False(await runtime.ProbeRerankAsync(new() { Mode = "local", LocalModelDir = missing }, Ct));
            Assert.False(await runtime.ProbeEmbeddingAsync(Online with { OnlineConsent = false }, Ct));
            await File.WriteAllTextAsync(Path.Join(runtime.ConfigDirectory, "embedding"), "occupied", Ct);
            await Assert.ThrowsAnyAsync<IOException>(() => runtime.SaveEmbeddingConfigAsync(Online, Ct));
            Assert.False(runtime.IsEmbeddingActive);
            Assert.Equal("disabled", runtime.EmbeddingConfig.ProviderType);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    private sealed class Reply(string json) : HttpMessageHandler
    {
        public string Body { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
