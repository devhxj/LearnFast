using System.Net;
using System.Text;
using LearnFast.Contracts.App;
using LearnFast.Infrastructure.Speech;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>逐句消费时检查请求边界。一次性收集所有结果无法发现越过当前段落的在线请求。</summary>
public sealed class NarrationSequenceTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("learnfast-narrate-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly EnhancerProviderCardPayload Local = new()
    {
        Enabled = true, ProviderType = "local", Voice = "3", Speed = 1.25
    };
    private static readonly EnhancerProviderCardPayload Online = new()
    {
        Enabled = true, ProviderType = "online", Endpoint = "https://api.example.org", OnlineConsent = true,
        Model = "voice", Voice = "v", ApiKey = "test"
    };

    public void Dispose() => _root.Delete(true);

    [Fact]
    public async Task LocalSequenceBorrowsEachStreamInOrderAndOnlyPreparesOneAhead()
    {
        var backend = new Backend();
        using var service = new TtsService(() => Local, _root.FullName, backend);
        string[] lines = ["第一句。", "第一幕\n第二行", "结语。"];
        for (var repeat = 0; repeat < 2; repeat++)
        {
            var position = 0;
            Stream? previous = null;
            await foreach (var (index, audio) in service.NarrateAsync(lines, Ct))
            {
                Assert.Equal(position, index);
                if (previous is not null) Assert.False(previous.CanRead);
                using var reader = new StreamReader(audio, leaveOpen: true);
                Assert.Equal(lines[position], await reader.ReadToEndAsync(Ct));
                if (repeat == 0) Assert.Equal(lines.Take(position + 2), backend.Requests);
                previous = audio;
                position++;
            }
            Assert.Equal(lines.Length, position);
            Assert.False(Assert.IsAssignableFrom<Stream>(previous).CanRead);
            Assert.Equal(repeat + 1, backend.Disposals);
        }
        Assert.Equal(lines, backend.Requests);
        Assert.Equal(3, service.CacheHits);
        Assert.Equal(3, service.CacheMisses);
    }

    [Fact]
    public async Task BreakingPlaybackCancelsPendingLocalSynthesisBeforeReleasingSession()
    {
        var backend = new Backend { BlockSecond = true };
        using var service = new TtsService(() => Local, _root.FullName, backend);
        await foreach (var item in service.NarrateAsync(["one", "two", "three"], Ct))
        {
            Assert.Equal(0, item.Index);
            Assert.True(backend.Waiting);
            break;
        }
        Assert.Equal(["one", "two"], backend.Requests);
        Assert.False(backend.Waiting);
        Assert.Equal(1, backend.Disposals);
        Assert.Single(Directory.GetFiles(service.CacheDirectory));
    }

    [Fact]
    public async Task ErrorInTheNextSentenceIsReportedOnlyAfterTheCurrentAudioIsConsumed()
    {
        var backend = new Backend { FailSecond = true };
        using var service = new TtsService(() => Local, _root.FullName, backend);
        await using var sequence = service.NarrateAsync(["first", "second", "third"], Ct).GetAsyncEnumerator(Ct);
        Assert.True(await sequence.MoveNextAsync());
        Assert.Equal(0, sequence.Current.Index);
        await Assert.ThrowsAsync<InvalidDataException>(() => sequence.MoveNextAsync().AsTask());
        Assert.Equal(["first", "second"], backend.Requests);
        Assert.Equal(1, backend.Disposals);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OnlineReadsAreNeverSpeculativeAndChangingConsentEndsPlayback(bool revoke)
    {
        var config = Online;
        using var handler = new VoiceHandler();
        using var http = new HttpClient(handler);
        using var service = new TtsService(() => config, _root.FullName, httpClient: http);
        await using var sequence = service.NarrateAsync(["chapter", "lesson"], Ct).GetAsyncEnumerator(Ct);
        Assert.Equal(0, handler.Count);
        Assert.True(await sequence.MoveNextAsync());
        Assert.Equal(1, handler.Count);
        if (revoke) config = config with { OnlineConsent = false };
        Assert.Equal(!revoke, await sequence.MoveNextAsync());
        Assert.Equal(revoke ? 1 : 2, handler.Count);
    }

    [Fact]
    public async Task ChangingFromLocalToOnlineNeverTransfersAnExistingPlan()
    {
        var config = Local;
        using var handler = new VoiceHandler();
        using var http = new HttpClient(handler);
        var backend = new Backend { BlockSecond = true };
        using var service = new TtsService(() => config, _root.FullName, backend, http);
        await using var sequence = service.NarrateAsync(["first", "second", "private"], Ct).GetAsyncEnumerator(Ct);
        Assert.True(await sequence.MoveNextAsync());
        config = Online;
        Assert.False(await sequence.MoveNextAsync());
        Assert.Equal(0, handler.Count);
        Assert.Equal(1, backend.Disposals);
    }

    private sealed class VoiceHandler : HttpMessageHandler
    {
        public int Count { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Count++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) });
        }
    }

    private sealed class Backend : ILocalTtsBackend, ILocalNarrationSession
    {
        public bool IsReady => true;
        public List<string> Requests { get; } = [];
        public bool BlockSecond { get; init; }
        public bool FailSecond { get; init; }
        public int Disposals { get; private set; }
        public bool Waiting { get; private set; }
        public ILocalNarrationSession OpenNarration() => this;
        Task<byte[]> ILocalTtsBackend.SynthesizeWavAsync(string text, string voice, double speed, CancellationToken ct) =>
            throw new InvalidOperationException("Unexpected single-shot synthesis.");
        public async Task<byte[]> SynthesizeWavAsync(string text, string voice, double speed, CancellationToken cancellationToken)
        {
            Assert.Equal(Local.Voice, voice);
            Assert.Equal(Local.Speed, speed);
            Requests.Add(text);
            if (Requests.Count == 2)
            {
                if (FailSecond) throw new InvalidDataException("Second");
                if (BlockSecond)
                {
                    Waiting = true;
                    try { await Task.Delay(Timeout.Infinite, cancellationToken); }
                    finally { Waiting = false; }
                }
            }
            return Encoding.UTF8.GetBytes(text);
        }
        public void Dispose()
        {
            Assert.False(Waiting);
            Disposals++;
        }
    }
}
