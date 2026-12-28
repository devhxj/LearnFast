using System.Security.Cryptography;
using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Calendar;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Git;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.IntegrationTests;

/// <summary>用真实 PDF 读取进程和本地课程包验证跨重启的 G7 链路。模型始终使用离线脚本。</summary>
/// <remarks>默认启动测试输出目录的宿主。Linux 打包之后另传解压的程序，复测 NativeAOT 子进程与当前组合根的协议。</remarks>
public sealed class PdfCourseLifecycleTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lf-pdf-course-");
    private readonly InMemoryMasterKeyProvider _keys = new();
    private const int Bookmark = 187;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private DesktopAppRuntime Open()
    {
        var worker = Environment.GetEnvironmentVariable("LEARNFAST_TEST_INGEST_WORKER") is { Length: > 0 } app
            ? new IngestWorkerClient(Path.GetFullPath(app))
            : new IngestWorkerClient("dotnet", Path.Combine(AppContext.BaseDirectory, "LearnFast.dll"));
        return new(Path.Combine(_root.FullName, "config"), Path.Combine(_root.FullName, "data"), _keys,
            historyService: new GitCourseHistoryService(), ingestWorker: worker, useFakeAi: true);
    }

    public void Dispose() => CookPipelineG7Tests.DeleteDirectoryForce(_root);

    [Fact]
    public async Task ReviewedPdfKeepsEveryPageThroughRestartPlanningAndExchange()
    {
        var pdf = Path.Combine(_root.FullName, "数学 讲义.pdf");
        var bytes = PdfFixture.Build();
        var digest = "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));
        var exam = DateOnly.FromDateTime(DateTime.Today).AddDays(5);
        await File.WriteAllBytesAsync(pdf, bytes, Ct);
        string courseId, sourceId, runId;
        using (var runtime = Open())
        {
            Assert.False(runtime.IsEmbeddingActive);
            var page = new MainPage { Runtime = runtime };
            await page.PrepareMaterialsAsync(null, [pdf], StudyDate.Write(exam));
            var source = Assert.Single(page.IngestState!.Sources);
            sourceId = source.SourceId;
            Assert.Equal(digest, source.Original!.Sha256);
            Assert.Equal(PdfFixture.PageCount, source.Pages.Count);
            Assert.All(source.Pages, (item, index) =>
            {
                Assert.Equal(index + 1, item.PageNumber);
                Assert.Equal(PdfFixture.Text(index + 1), item.Text);
                Assert.True(SourceEvidence.CanConfirm(item));
                Assert.NotNull(item.ImagePath);
            });
            await page.RunCookAsync(false);
            var repository = runtime.CourseRepository;
            var run = Assert.Single(await repository.ListPendingRunsAsync(Ct));
            courseId = run.CourseId;
            runId = run.RunId;
            Assert.Equal(EndReasons.AwaitingSourceReview, run.EndReason);
            Assert.Empty(repository.ListCourseIds());
            var folder = Path.Combine(repository.GetCourseDirectory(courseId), "runs", runId);
            Assert.False(File.Exists(Path.Combine(folder, "events.jsonl")));
            Assert.False(File.Exists(Path.Combine(folder, "usage.json")));
            await SourceReviewStore.SaveAsync(repository, run, [], sourceId, Bookmark, Ct);
        }
        File.Delete(pdf);
        using (var runtime = Open())
        {
            var page = new MainPage { Runtime = runtime };
            var repository = runtime.CourseRepository;
            await page.RestoreCookAsync(Assert.Single(await repository.ListPendingRunsAsync(Ct)));
            Assert.Equal(MainPage.TabIngestReview, page.ActiveTabId);
            Assert.Equal(Bookmark, page.IngestState!.SelectedPageNumber);
            Assert.Equal(PdfFixture.Text(Bookmark), page.IngestState.SelectedPage!.Text);
            Assert.False(page.IngestState.CanEnterPlanning());
            page.IngestState.ConfirmAllEligiblePages();
            await page.RunCookAsync(false);
            Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
            Assert.Empty(repository.ListCourseIds());
            var planned = Assert.Single(await repository.ListPendingRunsAsync(Ct));
            Assert.Equal(EndReasons.AwaitingOutlineApproval, planned.EndReason);
            Assert.False(planned.OutlineApproved);
            Assert.Equal(exam, planned.ExamDate);
            Assert.Null(planned.ReviewAttachments);
        }
        var pack = Path.Combine(_root.FullName, "完整课程.lfpack");
        byte[][] originalPages;
        using (var runtime = Open())
        {
            var page = new MainPage { Runtime = runtime };
            var repository = runtime.CourseRepository;
            await page.RestoreCookAsync(Assert.Single(await repository.ListPendingRunsAsync(Ct)));
            Assert.Equal(MainPage.TabOutline, page.ActiveTabId);
            Assert.Equal(PdfFixture.PageCount, page.IngestState!.ConfirmedPageCount);
            await page.RunCookAsync(true);
            Assert.Equal(EndReasons.Completed, page.CookState!.EndReason);
            Assert.Equal(runId, page.CookState.RunId);
            Assert.Empty(await repository.ListPendingRunsAsync(Ct));
            Assert.Equal(courseId, Assert.Single(repository.ListCourseIds()));
            var directory = repository.GetCourseDirectory(courseId);
            Assert.Single(runtime.HistoryReader.ListCommits(directory));
            var events = File.ReadLines(Path.Combine(directory, "runs", runId, "events.jsonl"))
                .Select(line => JsonSerializer.Deserialize(line, ContractsJsonContext.Default.CookEventLogEntryPayload)!.Sequence).ToArray();
            Assert.NotEmpty(events);
            Assert.All(events, (sequence, index) => Assert.Equal(index + 1L, sequence));
            originalPages = await VerifyPagesAsync(runtime, courseId, sourceId, digest);
            var result = await runtime.Lfpack.ExportAsync(courseId, pack, cancellationToken: Ct);
            Assert.DoesNotContain(result.Entries, e => e.RelativePath.StartsWith("runs/", StringComparison.Ordinal));
        }
        using (var runtime = Open())
        {
            var imported = await runtime.Lfpack.ImportAsync(pack, "imported", cancellationToken: Ct);
            Assert.Equal(LearnFastDomainConstants.CourseOrigins.External, imported.Origin);
            var pages = await VerifyPagesAsync(runtime, imported.Id, sourceId, digest);
            Assert.All(pages, (hash, index) => Assert.Equal(originalPages[index], hash));
        }
    }

    private static async Task<byte[][]> VerifyPagesAsync(DesktopAppRuntime runtime, string course, string id, string digest)
    {
        var repository = runtime.CourseRepository;
        var manifest = await repository.LoadManifestAsync(course, Ct);
        Assert.NotEmpty(manifest!.Citations);
        foreach (var citation in manifest.Citations.Values)
        {
            var match = await runtime.Ingest.ResolveCitationAsync(course, citation, Ct);
            Assert.False(string.IsNullOrWhiteSpace(citation.Quote));
            Assert.Contains(citation.Quote, match!.Text, StringComparison.Ordinal);
        }
        var source = await repository.LoadSourceAsync(course, id, Ct);
        Assert.False(source!.OriginalUnavailable);
        Assert.Equal(digest, source.Original!.Sha256);
        Assert.Equal(PdfFixture.PageCount, SourceEvidence.ConfirmedPages(source, Ct).Count());
        var hashes = new List<byte[]>();
        foreach (var item in source.Pages)
        {
            var png = await runtime.Ingest.ReadPagePngAsync(new(course, id, item.ImagePath!), Ct);
            hashes.Add(SHA256.HashData(png));
            var hits = await runtime.RetrievalService.SearchAsync(course, $"{item.PageNumber:D3}", cancellationToken: Ct);
            Assert.Contains(hits, hit => hit.CourseId == course && hit.SourceId == id && hit.Locator.Page == item.PageNumber &&
                !hit.UsedRerank && !hit.UsedVector && hit.Text == PdfFixture.Text(item.PageNumber));
        }
        return [.. hashes];
    }
}
