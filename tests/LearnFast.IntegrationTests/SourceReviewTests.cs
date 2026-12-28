using LearnFast.Agent.Runners;
using LearnFast.App.State;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Chunking;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using Xunit;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.IntegrationTests;

public sealed class SourceReviewTests
{
    private static readonly SourceManifestPayload Source = new()
    {
        SourceId = "s", Title = "Notes", SourceKind = Kinds.Image, RawSha256 = "raw",
        Pages =
        [
            new() { PageNumber = 1, Status = Status.Failed, Text = "failure" },
            new() { PageNumber = 2, Status = Status.PendingOcr, ImagePath = "pages/page-0002.png" },
            new() { PageNumber = 3, Text = "  " },
            new() { PageNumber = 4, Text = "ABC", Lines = [new("ABC", [0, 0, 1, .5], .6)] }
        ]
    };

    [Fact]
    public void EditingAndExclusionNeverCarryForwardConfirmationOrConvertFailuresToLessons()
    {
        var review = new IngestReviewState([Source]);
        review.ToggleExcludePage("s", 1);
        review.ToggleExcludePage("s", 1);
        review.ReplaceText("s", 1, "correction");
        review.ConfirmAllEligiblePages();
        Assert.Equal(Status.Failed, review.SelectedPage!.Status);
        Assert.Equal("failure", review.SelectedPage.Text);
        Assert.Equal(1, review.ConfirmedPageCount);
        review.SelectedPageNumber = 4;
        review.UpdateLineText("s", 4, 0, "ABC");
        Assert.True(review.CanEnterPlanning());
        review.UpdateLineText("s", 4, 0, "DEF");
        Assert.False(review.CanEnterPlanning());
        Assert.Null(review.SelectedSource!.ConfirmedRawSha256);
        Assert.Equal("DEF", review.SelectedPage!.Text);
        Assert.False(IngestReviewState.IsLowConfidenceLine(review.SelectedPage.Lines[0]));
        review.ConfirmPage("s", 4);
        review.ReplaceText("s", 4, "edited");
        Assert.Empty(review.SelectedPage.Lines);
        Assert.Null(review.SelectedSource.ConfirmedRawSha256);
        review.ToggleExcludePage("s", 4);
        review.ReplaceText("s", 4, "ignored");
        review.ConfirmAllEligiblePages();
        Assert.False(review.CanEnterPlanning());
        review.ToggleExcludePage("s", 4);
        Assert.Equal(Status.PendingCheck, review.SelectedPage.Status);
        Assert.Equal("edited", review.SelectedPage.Text);
        review.SelectedPageNumber = 2;
        Assert.Null(review.AddRegion("s", 2, ReviewRegionKind.Formula, [0, 0, 1.1, .6]));
        var id = Assert.IsType<string>(review.AddRegion("s", 2, ReviewRegionKind.Formula, [0, 0, .7, .6]));
        review.ConfirmPage("s", 2);
        Assert.False(review.CanEnterPlanning());
        review.UpdateFormulaLatex("s", 2, id, "a+b");
        review.ConfirmPage("s", 2);
        Assert.True(review.CanEnterPlanning());
        review.UpdateFormulaLatex("s", 2, id, "a-b");
        Assert.False(review.CanEnterPlanning());
        var figure = Assert.IsType<string>(review.AddRegion("s", 2, ReviewRegionKind.Figure, [0, .6, .7, .4]));
        review.ConfirmPage("s", 2);
        review.UpdateFigureCaption("s", 2, figure, "图注");
        Assert.False(review.CanEnterPlanning());
        review.ConfirmPage("s", 2);
        Assert.Equal("a-b\n图注", SourceEvidence.ConfirmedPages(review.SelectedSource, TestContext.Current.CancellationToken).Single().Text);
        review.RemoveRegion("s", 2, ReviewRegionKind.Formula, id);
        Assert.Null(review.SelectedSource.ConfirmedRawSha256);
    }

    [Theory]
    [InlineData(true, Kinds.Subtitle)]
    [InlineData(false, Kinds.Subtitle)]
    [InlineData(true, Kinds.Pptx)]
    [InlineData(false, Kinds.Pptx)]
    public async Task HostLocksActualLocationAndAnnotationForBothCookPaths(bool tools, string kind)
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-source-");
        try
        {
            var source = Source with
            {
                SourceKind = kind, ConfirmedRawSha256 = "raw",
                Pages =
                [
                    new() { PageNumber = 2, Status = Status.Confirmed, StartSeconds = 45.5, EndSeconds = 57,
                        FigureRegions = [new("fig", [0, 0, 1, 1], Caption: "核心概念")] },
                    new() { PageNumber = 1, Status = Status.Confirmed, StartSeconds = 1, EndSeconds = 9, Text = "other" }
                ]
            };
            var repo = new FileSystemCourseRepository(dir.FullName);
            await repo.SaveSourceAsync("course", source, ct);
            using var embedding = new HybridEmbeddingClient();
            using var rerank = new RerankService(new RerankConfigPayload { Mode = "disabled" });
            var retrieval = new HybridRetrievalService(repo, embedding, new EmbeddingRequestOptions(), rerank);
            var grading = new GradingEngine();
            // 检索和预打包必须交付真实的第 2 页及其幻灯片或时间片位置。
            var fake = new ScriptedCookFakeChatClient();
            var cook = new CookOrchestrator(repo, retrieval,
                new CookPipelineRoleRunner(() => fake, new CourseValidator(grading)), grading);
            var result = await cook.RunAsync(new CookPipelineRequest
            {
                CourseId = "course", RunId = "run", Sources = [source], OutlineApproved = true,
                CapabilitiesProvider = () => new CapabilityProfile { SupportsTools = tools, ContextWindowTokens = 16384 }
            }, ct);
            Assert.Equal("completed", result.EndReason);
            var manifest = await repo.LoadManifestAsync("course", ct);
            Assert.NotNull(manifest);
            var citation = manifest.Citations["cit_s_p2"];
            Assert.Equal("核心概念", citation.Quote);
            Assert.Null(citation.Locator.Page);
            if (kind == Kinds.Pptx) Assert.Equal(2, citation.Locator.Slide);
            else
            {
                Assert.Equal(2, citation.Locator.Segment);
                Assert.Equal(45.5, citation.Locator.Start);
                Assert.Equal(57, citation.Locator.End);
            }
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }
}
