using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Infrastructure.Ingest;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class IngestWorkerIsolationTests
{
    [Fact]
    public void OnlyNewPagesOfTheSameDocumentRenewTheDeadline()
    {
        var start = new IngestWorkerResponse("current", "progress", 0, 5);
        var previous = start with { CurrentPage = 2 };
        var next = previous with { CurrentPage = 3 };
        Assert.True(start.AdvancesPage("current", null));
        Assert.True(next.AdvancesPage("current", previous));
        Assert.False(next.AdvancesPage("other", previous));
        Assert.False(previous.AdvancesPage("current", previous));
        Assert.False(start.AdvancesPage("current", previous));
        Assert.False((next with { Kind = "error" }).AdvancesPage("current", previous));
        Assert.False((next with { TotalPages = 6 }).AdvancesPage("current", previous));
        Assert.False((next with { CurrentPage = 6 }).AdvancesPage("current", previous));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellingFromProgressStopsBeforeAcceptingTheResult(bool useProcess)
    {
        using var local = new InProcessIngestJobRunner();
        IIngestJobRunner runner = useProcess
            ? new IngestWorkerClient("dotnet", Path.Combine(AppContext.BaseDirectory, "LearnFast.dll")) : local;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var response = await runner.RunSingleJobAsync(new("read", "ping_source", "slides.pptx"),
            TimeSpan.FromSeconds(10), _ => cancel.Cancel(), cancel.Token);

        Assert.True(cancel.IsCancellationRequested);
        Assert.False(response.Succeeded);
        Assert.Null(response.ExitCode);
        Assert.Equal("progress", Assert.Single(response.Responses).Kind);
    }

    [Fact]
    public async Task V7_IngestWorkerCrashDoesNotBringDownHostAndRecoversOnNextJob()
    {
        var appDll = Path.Combine(AppContext.BaseDirectory, "LearnFast.dll");
        var client = File.Exists(appDll)
            ? new IngestWorkerClient("dotnet", appDll)
            : throw new FileNotFoundException($"未找到宿主程序集: {appDll}");

        var hello = await client.RunSingleJobAsync(
            new IngestWorkerRequest("j0", "hello"),
            TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken);
        Assert.True(hello.Succeeded);
        Assert.Contains(hello.Responses, r => r.Message == "ingest-worker:v1");

        // 触发模拟损坏 PDF 崩溃：子进程非 0 退出 (139)，主进程应干净捕获。
        var crashed = await client.RunSingleJobAsync(
            new IngestWorkerRequest("j1", "simulate_crash", "broken.pdf"),
            TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken);
        Assert.False(crashed.Succeeded);
        Assert.Equal(139, crashed.ExitCode);

        // 崩溃后立即拉起新子进程处理下一份资料，验证隔离恢复。
        var recovered = await client.RunSingleJobAsync(
            new IngestWorkerRequest("j2", "ping_source", "lecture.pdf"),
            TimeSpan.FromSeconds(10),
            TestContext.Current.CancellationToken);
        Assert.True(recovered.Succeeded);
        Assert.Contains(recovered.Responses, r => r.Kind == "progress" && r.CurrentPage == 1);
        Assert.Contains(recovered.Responses, r => r.Kind == "result" && r.Message == "ok:lecture.pdf");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReaderPropagatesProgressFailureAndCanReadAgain(bool useProcess)
    {
        using var local = new InProcessIngestJobRunner();
        IIngestJobRunner runner = useProcess
            ? new IngestWorkerClient("dotnet", Path.Combine(AppContext.BaseDirectory, "LearnFast.dll")) : local;
        var directory = Directory.CreateTempSubdirectory("lf-progress-");
        try
        {
            var token = TestContext.Current.CancellationToken;
            var path = Path.Combine(directory.FullName, "讲义.srt");
            await File.WriteAllTextAsync(path, "1\n00:00:01,000 --> 00:00:02,000\n角度与弧度\n", token);
            var job = new IngestSourceJobPayload(path, LearnFastDomainConstants.SourceKinds.Subtitle, directory.FullName);
            var request = new IngestWorkerRequest("read", "ingest_source",
                JsonSerializer.Serialize(job, IngestIpcJsonContext.Default.IngestSourceJobPayload));
            var expected = new InvalidOperationException("进度接收器已关闭");
            var calls = 0;
            var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                runner.RunSingleJobAsync(request, TimeSpan.FromSeconds(10), _ =>
                {
                    calls++;
                    throw expected;
                }, token));
            Assert.Same(expected, error);
            Assert.Equal(1, calls);

            var retry = await runner.RunSingleJobAsync(request, TimeSpan.FromSeconds(10), cancellationToken: token);
            Assert.True(retry.Succeeded);
            Assert.Collection(retry.Responses, progress => Assert.Equal("progress", progress.Kind),
                result => Assert.Equal("result", result.Kind));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
