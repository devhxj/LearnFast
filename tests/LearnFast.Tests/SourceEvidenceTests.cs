using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using LearnFast.Core.Cook;
using Xunit;
using Kinds = LearnFast.Contracts.LearnFastDomainConstants.SourceKinds;
using Status = LearnFast.Contracts.LearnFastDomainConstants.SourcePageStatuses;

namespace LearnFast.Tests;

public sealed class SourceEvidenceTests
{
    private static readonly SourcePagePayload First = new()
    {
        PageNumber = 1, Status = Status.Confirmed, Text = " A \n\n\n\n B ", StartSeconds = 3, EndSeconds = 4
    };

    private static readonly SourcePagePayload Second = new()
    {
        PageNumber = 2, Status = Status.Confirmed, Text = "C", StartSeconds = 90.1, EndSeconds = 114.2
    };

    private static readonly SourceManifestPayload Source = new()
    {
        SourceId = "s", Title = "Source", SourceKind = Kinds.Pdf, RawSha256 = "raw",
        ConfirmedRawSha256 = "raw", Pages = [First, Second]
    };

    [Fact]
    public void RejectsAmbiguousOrUnreadablePageStructuresWithoutLosingLegacyDefaults()
    {
        var region = new FormulaRegionPayload("r", [0, 0, 1, 1]);
        var valid = First with { FormulaRegions = [region], FigureRegions = [new("r", [0, 0, 1, 1])] };
        Assert.True(SourceEvidence.IsReadable(Source with { Pages = [valid] }));
        Assert.False(SourceEvidence.IsReadable(Source with { Pages = [First, First] }));
        foreach (var broken in new SourcePagePayload[]
        {
            First with { Text = null! }, First with { Lines = null! }, First with { FormulaRegions = [null!] },
            First with { FormulaRegions = [region, region] }, First with { Lines = [new("x", [0, 0, 1, 1], double.NaN)] },
            First with { FigureRegions = [new("r", [0, 0, double.PositiveInfinity, 1])] },
            First with { Recognition = new(OrientationConfidence: -1) }, First with { StartSeconds = double.NaN },
            First with { StartSeconds = 6 }, First with { PageNumber = 0 }
        })
            Assert.Throws<InvalidDataException>(() => SourceEvidence.InvalidateChangedSource(Source with { Pages = [broken] }));
    }

    [Fact]
    public void ParagraphChunksKeepExactSourceTextAndNeverSplitSurrogatePairs()
    {
        var text = new string('a', 119) + "𠀀" + new string('b', 63) + "。" + new string('c', 63)
            + "。结束\n\n  下一个段落\n\n\n\n  最后一段";
        var source = Source with { Pages = [First with { Text = text }] };
        var chunks = DocumentChunker.BuildConfirmedChunks([source], 120).Chunks;
        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, chunk =>
        {
            Assert.InRange(chunk.Text.Length, 1, 120);
            Assert.Contains(chunk.Text, text, StringComparison.Ordinal);
            Assert.False(char.IsLowSurrogate(chunk.Text[0]));
            Assert.False(char.IsHighSurrogate(chunk.Text[^1]));
            Assert.NotNull(SourceEvidence.Resolve(source, new() { Kind = "page", Page = 1 }, chunk.PageOrSegment, chunk.Text, cancellationToken: TestContext.Current.CancellationToken));
        });
        Assert.Contains(chunks, chunk => chunk.Text.Contains("𠀀", StringComparison.Ordinal));
        Assert.Throws<ArgumentOutOfRangeException>(() => DocumentChunker.SplitIntoParagraphChunks(text, 0));
    }

    [Fact]
    public void ReadingOrderChangesBothKeysWithoutRenumberingPages()
    {
        var reversed = Source with { Pages = [Second, First] };
        var (chunks, fingerprint) = DocumentChunker.BuildConfirmedChunks([reversed]);
        Assert.Equal(["s:p0002:000", "s:p0001:000"], chunks.Select(c => c.ChunkId));
        Assert.NotEqual(DocumentChunker.BuildConfirmedChunks([Source]).SourcesFingerprint, fingerprint);
        var original = ReuseKeyCalculator.CollectConfirmedSourceHashes([Source]);
        Assert.Equal($"s:p1:raw:{ReuseKeyCalculator.ComputeTextSha256(First.Text)}", original[0]);
        Assert.NotEqual(original, ReuseKeyCalculator.CollectConfirmedSourceHashes([reversed]));
        Assert.Equal(original, ReuseKeyCalculator.CollectConfirmedSourceHashes(
            [Source with { Pages = [First, new() { PageNumber = 3, Status = Status.Excluded }, Second] }]));
    }

    [Fact]
    public void ConfirmationRequiresCurrentContentAndHash()
    {
        var stale = Source with { RawSha256 = "raw2" };
        Assert.Empty(DocumentChunker.BuildConfirmedChunks([stale]).Chunks);
        Assert.Empty(ReuseKeyCalculator.CollectConfirmedSourceHashes([stale]));
        Assert.All(SourceEvidence.InvalidateChangedSource(stale).Pages, p => Assert.Equal(Status.PendingCheck, p.Status));
        Assert.False(SourceEvidence.IsConfirmed(First with { Text = "\uFEFF \t" }));
        Assert.False(SourceEvidence.CanConfirm(First with { Status = Status.PendingOcr }));
        Assert.True(SourceEvidence.CanConfirm(First with
            { Text = "", Status = Status.PendingCheck, FormulaRegions = [new("f", [0, 0, 1, 1], "a+b")] }));
    }

    [Fact]
    public void TimeSegmentsResolveByIdentityAndRangeAndRejectStaleText()
    {
        var source = Source with { SourceKind = Kinds.Subtitle };
        var items = SourceEvidence.ConfirmedPages(source, cancellationToken: TestContext.Current.CancellationToken).ToArray();
        var target = items[1];
        Assert.Equal("cit_s_p2", target.CitationId);
        Assert.Equal("seg-0002", target.PageOrSegment);
        Assert.Equal(2, target.Locator.Segment);
        var legacy = target.Locator with { Segment = null };
        Assert.Same(Second, SourceEvidence.Resolve(source, legacy, cancellationToken: TestContext.Current.CancellationToken)!.Page);
        Assert.Null(SourceEvidence.Resolve(source, legacy with { End = 115 }, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(SourceEvidence.Resolve(source, target.Locator, items[0].PageOrSegment, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(SourceEvidence.Resolve(source, target.Locator, target.PageOrSegment, "old text", cancellationToken: TestContext.Current.CancellationToken));
        Assert.NotNull(SourceEvidence.Resolve(source, items[0].Locator, items[0].PageOrSegment, "A\n\nB", cancellationToken: TestContext.Current.CancellationToken));
        var duplicateRange = source with { Pages = [Second with { PageNumber = 1 }, Second] };
        Assert.Null(SourceEvidence.Resolve(duplicateRange, legacy, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Same(Second, SourceEvidence.Resolve(duplicateRange, target.Locator, cancellationToken: TestContext.Current.CancellationToken)!.Page);
        var shifted = source with { Pages = [First, Second with { StartSeconds = 91 }] };
        Assert.NotEqual(ReuseKeyCalculator.CollectConfirmedSourceHashes([source]), ReuseKeyCalculator.CollectConfirmedSourceHashes([shifted]));
        Assert.NotEqual(DocumentChunker.BuildConfirmedChunks([source]).SourcesFingerprint, DocumentChunker.BuildConfirmedChunks([shifted]).SourcesFingerprint);
        Assert.False(SourceEvidence.SameLocation(new SourceLocatorPayload { Kind = "page", Page = 2 }, SourceEvidence.Locate(Kinds.Pptx, Second)));
    }
}
