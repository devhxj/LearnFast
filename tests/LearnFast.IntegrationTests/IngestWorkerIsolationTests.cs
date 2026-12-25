using LearnFast.Infrastructure.Ingest;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class IngestWorkerIsolationTests
{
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
}
