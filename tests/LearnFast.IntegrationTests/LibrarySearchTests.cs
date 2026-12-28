using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.Ingest;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.IntegrationTests;

public sealed class LibrarySearchTests
{
    [Fact]
    public async Task FindsCourseAndLessonAndOpensExactStepWithoutGivingMasteryCredit()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-search-content-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            using var runtime = CreateRuntime(dir);
            var sample = await runtime.OpenSampleCourseAsync(ct);
            var title = await runtime.LibrarySearch.SearchAsync([sample], sample.Title, ct);
            Assert.Contains(title.Content, m => m.CourseId == sample.Id && m.TopicId is null);
            var lesson = await runtime.LibrarySearch.SearchAsync([sample], "认识参考角", ct);
            Assert.Contains(lesson.Content, m => m.LessonTitle == "认识参考角" && m.StepIndex is null);
            var film = await runtime.LibrarySearch.SearchAsync([sample], "旋转终边", ct);
            var target = Assert.Single(film.Content);
            Assert.Contains("旋转终边", target.Excerpt);
            Assert.True(target.StepIndex > 0);
            var page = new MainPage { Runtime = runtime };
            await page.OpenCourseAsync(target.CourseId, MainPage.TabStudy, target.TopicId, target.LessonId, target.StepIndex);
            Assert.Equal(target.LessonId, page.StudyState!.Lesson.Id);
            Assert.Equal(target.StepIndex, page.StudyState.CurrentStepIndex);
            Assert.Equal(StudyWalkMode.Free, page.StudyState.Mode);
            Assert.Equal(0, (await runtime.CourseRepository.LoadProgressAsync(sample.Id, ct)).TotalAttempts);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public async Task SourceNamesAndConfirmedPagesSurviveBrokenNeighborsButStaleIndexResultsAreDropped()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-search-source-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            using var runtime = CreateRuntime(dir);
            var sample = await runtime.OpenSampleCourseAsync(ct);
            var repo = runtime.CourseRepository;
            var source = new SourceManifestPayload
            {
                SourceId = "audio", SourceKind = "audio", Title = "Guest lecturer", RawSha256 = "original",
                ConfirmedRawSha256 = "original",
                Pages =
                [
                    new() { PageNumber = 1, Text = "private notes", Status = Status.PendingCheck },
                    new() { PageNumber = 2, Text = "specialized terminology", StartSeconds = 75, EndSeconds = 88, Status = Status.Confirmed }
                ]
            };
            await repo.SaveSourceAsync(sample.Id, source, ct);
            var name = await runtime.LibrarySearch.SearchAsync([sample], "guest", ct);
            var hit = Assert.Single(name.Sources);
            Assert.Equal("specialized terminology", hit.Text);
            Assert.Equal(75, hit.Locator.Start);
            Assert.Equal(2, hit.Locator.Segment);
            Assert.Empty((await runtime.LibrarySearch.SearchAsync([sample], "private notes", ct)).Sources);
            await runtime.IndexSourcesAsync(sample, ct);
            var indexed = await runtime.RetrievalService.SearchAsync(sample.Id, "terminology", cancellationToken: ct);
            Assert.Contains(indexed, h => h.SourceId == source.SourceId);
            var broken = Directory.CreateDirectory(Path.Combine(repo.GetCourseDirectory(sample.Id), "sources", "broken"));
            await File.WriteAllTextAsync(Path.Combine(broken.FullName, "source.json"), "{", ct);
            var partial = await runtime.LibrarySearch.SearchAsync([sample], "terminology", ct);
            Assert.Equal(1, partial.SkippedFiles);
            Assert.Equal(source.SourceId, Assert.Single(partial.Sources).SourceId);
            await repo.SaveSourceAsync(sample.Id, source with { RawSha256 = "modified" }, ct);
            var stale = await runtime.LibrarySearch.SearchAsync([sample], "terminology", ct);
            Assert.Empty(stale.Sources);
            using var stop = new CancellationTokenSource();
            stop.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.LibrarySearch.SearchAsync([sample], "x", stop.Token));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    private static DesktopAppRuntime CreateRuntime(DirectoryInfo dir) => new(
        Path.Combine(dir.FullName, "config"), Path.Combine(dir.FullName, "data"), new InMemoryMasterKeyProvider(), useFakeAi: true);
}
