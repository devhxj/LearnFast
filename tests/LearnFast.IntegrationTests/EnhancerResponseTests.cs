using System.Net;
using LearnFast.Contracts.App;
using LearnFast.Infrastructure.Enhancers;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class EnhancerResponseTests
{
    private static EnhancersConfigPayload Config()
    {
        var card = new EnhancerProviderCardPayload
        {
            Enabled = true, OnlineConsent = true, Model = "illustration", ApiKey = "test", Endpoint = "https://example.com"
        };
        return new() { Vision = card, ImageGeneration = card };
    }

    private sealed class Response(HttpContent content) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    private sealed class DelayedBody : HttpContent
    {
        public bool Started { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken ct)
        {
            Started = true;
            return Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            throw new InvalidOperationException("Missing response cancellation token");

        protected override bool TryComputeLength(out long length) { length = -1; return false; }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RequestDeadlineIncludesTheResponseBody(bool vision)
    {
        using var body = new DelayedBody();
        using var http = new HttpClient(new Response(body)) { Timeout = TimeSpan.FromMilliseconds(250) };
        using var client = new EnhancerClients(Config, http);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vision
            ? (Task)client.TranscribePageAsync([0], limit.Token) : client.GenerateImageAsync("geometry", limit.Token));
        Assert.True(body.Started);
        Assert.False(limit.IsCancellationRequested);
    }

    [Fact]
    public async Task VisionRefusesAnOversizedBodyBeforeReadingItsContents()
    {
        using var body = new DelayedBody();
        body.Headers.ContentLength = 1024 * 1024 + 1;
        using var http = new HttpClient(new Response(body)) { Timeout = TimeSpan.FromSeconds(2) };
        using var client = new EnhancerClients(Config, http);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.TranscribePageAsync([0], TestContext.Current.CancellationToken));
        Assert.False(body.Started);
    }
}
