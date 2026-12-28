using System.Net;
using System.Net.Http.Headers;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.LocalModels;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>固定清单、断点与落盘边界。默认只用内存响应，显式指定真实模型验收时才下载生产清单。</summary>
public sealed class LocalModelInstallationTests(ITestOutputHelper output) : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lf-model-installation-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static LocalModelPackage Vad => LocalModelPackage.Vad;
    private string Models => Path.Combine(_root.FullName, "models");
    private string Target => Path.Combine(Models, Vad.DirectoryName);

    public void Dispose() => _root.Delete(true);

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
    {
        public int Requests { get; private set; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal("LearnFast", Assert.Single(request.Headers.UserAgent).Product?.Name);
            Assert.Null(request.Headers.Authorization);
            Assert.False(request.Headers.Contains("Cookie"));
            return Task.FromResult(send(request));
        }
    }

    [Theory]
    [InlineData("https://example.org/model")]
    [InlineData("http://release-assets.githubusercontent.com/asset")]
    [InlineData("https://127.0.0.1/asset")]
    [InlineData("https://cdn-lfs-cn-1.modelscope.cn/asset")]
    [InlineData("https://release-assets.githubusercontent.com:8443/asset")]
    public async Task RedirectMustBelongToTheSameDistributionChannel(string location)
    {
        var handler = new Handler(request => new(HttpStatusCode.Redirect) { Headers = { Location = new(location) } });
        using var http = new HttpClient(handler);
        var service = new LocalModelInstaller(_root.FullName, http);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.InstallAsync(Vad, ct: Ct));
        Assert.Equal(1, handler.Requests);
        Assert.False(Directory.Exists(Target));
        Assert.Equal(LocalModelInstallState.Missing, service.Inspect(Vad));
    }

    [Fact]
    public async Task TemporaryFailureRetriesThePinnedAddressButPermanentDenialDoesNot()
    {
        var requests = 0;
        var handler = new Handler(request =>
        {
            Assert.Equal(Vad.Source, request.RequestUri!.Host);
            return new(++requests == 1 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.Forbidden);
        });
        using var http = new HttpClient(handler);
        var service = new LocalModelInstaller(_root.FullName, http);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => service.InstallAsync(Vad, ct: Ct));
        Assert.Equal(HttpStatusCode.Forbidden, error.StatusCode);
        Assert.Equal(2, requests);
        Assert.Equal(LocalModelInstallState.Missing, service.Inspect(Vad));
    }

    [Fact]
    public async Task FailedTransferResumesAtExactlyTheVerifiedBoundaryAndRejectsCorruptContent()
    {
        var attempts = 0;
        var handler = new Handler(request =>
        {
            if (request.RequestUri!.Host == "github.com")
                return new(HttpStatusCode.Redirect) { Headers = { Location = new("https://release-assets.githubusercontent.com/model") } };
            attempts++;
            if (attempts == 1)
            {
                Assert.Null(request.Headers.Range);
                var stream = new StreamContent(new MemoryStream(new byte[23]));
                stream.Headers.ContentLength = Vad.DownloadBytes;
                return new(HttpStatusCode.OK) { Content = stream };
            }
            Assert.Equal(23L, Assert.Single(request.Headers.Range!.Ranges).From);
            var start = attempts == 2 ? 24L : 23L;
            var content = new ByteArrayContent(new byte[Vad.DownloadBytes - start]);
            content.Headers.ContentRange = new ContentRangeHeaderValue(start, Vad.DownloadBytes - 1, Vad.DownloadBytes);
            return new(HttpStatusCode.PartialContent) { Content = content };
        });
        using var http = new HttpClient(handler);
        var service = new LocalModelInstaller(_root.FullName, http);
        await Assert.ThrowsAsync<EndOfStreamException>(() => service.InstallAsync(Vad, ct: Ct));
        Assert.Equal(LocalModelInstallState.Partial, service.Inspect(Vad));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.InstallAsync(Vad, ct: Ct));
        Assert.Equal(23, new FileInfo(Assert.Single(Directory.EnumerateFiles(Path.Join(Models, ".partial")))).Length);
        await Assert.ThrowsAsync<InvalidDataException>(() => service.InstallAsync(Vad, ct: Ct));
        Assert.Equal(3, attempts);
        Assert.False(Directory.Exists(Target));
        Assert.Equal(LocalModelInstallState.Missing, service.Inspect(Vad));
    }

    [Fact]
    public async Task CancellationKeepsPartialFileWithoutPublishingAndOfflineImportNeverFallsBackToHttp()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[Vad.DownloadBytes]) });
        using var http = new HttpClient(handler);
        var service = new LocalModelInstaller(_root.FullName, http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InstallAsync(Vad, progress =>
        {
            if (progress.Received > 0) cancel.Cancel();
        }, cancel.Token));
        Assert.Equal(LocalModelInstallState.Partial, service.Inspect(Vad));
        Assert.False(Directory.Exists(Target));
        await Assert.ThrowsAsync<InvalidDataException>(() => service.ImportAsync(Vad, _root.FullName, ct: Ct));
        Directory.CreateDirectory(Target);
        await File.WriteAllTextAsync(Path.Combine(Target, "existing.txt"), "user", Ct);
        await Assert.ThrowsAsync<IOException>(() => service.InstallAsync(Vad, ct: Ct));
        Assert.Equal("user", await File.ReadAllTextAsync(Path.Combine(Target, "existing.txt"), Ct));
        Assert.Equal(1, handler.Requests);
        Assert.False(await service.VerifyAsync(Vad, Ct));
    }

    [Fact]
    public async Task ModelDirectoryLinksAreRejectedBeforeAnyNetworkActivity()
    {
        if (OperatingSystem.IsWindows()) return;
        var outside = Directory.CreateDirectory(Path.Combine(_root.FullName, "other"));
        Directory.CreateSymbolicLink(Models, outside.FullName);
        var handler = new Handler(_ => throw new InvalidOperationException());
        using var http = new HttpClient(handler);
        var service = new LocalModelInstaller(_root.FullName, http);
        Assert.Equal(LocalModelInstallState.Inaccessible, service.Inspect(Vad));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.InstallAsync(Vad, ct: Ct));
        Assert.Empty(outside.EnumerateFileSystemInfos());
        Assert.Equal(0, handler.Requests);
    }

    [Fact]
    public async Task VerifyPinnedModelPackagesWhenRequested()
    {
        var mode = Environment.GetEnvironmentVariable("LEARNFAST_CHECK_INSTALL");
        if (mode is not ("download" or "import" or "bundle")) return;
        using var http = SafeHttpClientFactory.CreatePublicHttpsClient();
        var service = new LocalModelInstaller(_root.FullName, http);
        var selected = Environment.GetEnvironmentVariable("LEARNFAST_CHECK_PACKAGE");
        var packages = LocalModelPackage.All.Where(m => selected == null || m.Id == selected).ToArray();
        Assert.NotEmpty(packages);
        foreach (var package in packages)
        {
            var started = Environment.TickCount64;
            if (mode == "download")
            {
                if (package == LocalModelPackage.Embedding)
                {
                    using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.InstallAsync(package, p =>
                    {
                        if (p.Received > 2_000_000) stop.Cancel();
                    }, stop.Token));
                    Assert.Equal(LocalModelInstallState.Partial, service.Inspect(package));
                }
                await service.InstallAsync(package, ct: Ct);
            }
            else
            {
                var path = mode == "bundle" ? Environment.GetEnvironmentVariable("LEARNFAST_MODEL_ARCHIVE")! :
                    Path.Combine(FindRepository(), "models", package.DirectoryName);
                await service.ImportAsync(package, path, ct: Ct);
            }
            Assert.True(await service.VerifyAsync(package, Ct), package.Id);
            Assert.Equal(LocalModelInstallState.Present, service.Inspect(package));
            Assert.True(File.Exists(Path.Join(Models, package.DirectoryName, "MODEL-NOTICE.txt")));
            output.WriteLine($"{mode} {package.Name}: {Environment.TickCount64 - started} ms, verified");
        }
    }

    private static string FindRepository()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LearnFast.slnx"))) return dir.FullName;
        throw new DirectoryNotFoundException();
    }
}
