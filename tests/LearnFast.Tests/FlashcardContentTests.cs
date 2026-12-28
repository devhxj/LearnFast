using LearnFast.Contracts.Course;
using LearnFast.Core.Export;
using LearnFast.Core.Grading;
using LearnFast.Core.Scheduling;
using LearnFast.Core.Validation;
using Xunit;

namespace LearnFast.Tests;

public sealed class FlashcardContentTests
{
    private static CardPayload Card => new()
    {
        Id = "card", TopicId = "t", Front = "请填空", Back = "两处相同", Refs = ["ref"],
        FrontMedia = new("x^2", "ref"), BackMedia = new("=1"),
        Cloze = [new("同一词"), new("相同", true), new("，另一个词"), new("相同", true), new("。")]
    };

    [Fact]
    public void EachExplicitBlankRevealsInOrderWithoutReplacingMatchingWords()
    {
        Assert.Equal(2, FlashcardContent.BlankCount(Card));
        Assert.Equal("同一词〔1〕，另一个词〔2〕。", FlashcardContent.Sentence(Card, 0));
        Assert.Equal("同一词相同，另一个词〔2〕。", FlashcardContent.Sentence(Card, 1));
        Assert.Equal("同一词相同，另一个词相同。", FlashcardContent.Sentence(Card, 2));
    }

    [Fact]
    public void TablesRetainClozeAndMathAndNeverTransferAFileReference()
    {
        var csv = CourseExporter.ExportFlashcardsCsv([Card]);
        var copy = Assert.Single(CourseExporter.ImportFlashcardsCsv(csv));
        Assert.Equal(Card.Cloze, copy.Cloze);
        Assert.Equal(Card.FrontMedia!.Latex, copy.FrontMedia!.Latex);
        Assert.Equal(Card.BackMedia!.Latex, copy.BackMedia!.Latex);
        Assert.Null(copy.FrontMedia.ImageRef);
        var tsv = CourseExporter.ExportFlashcardsAnkiTsv([Card with { Front = "#head" }]);
        var anki = Assert.Single(CourseExporter.ImportFlashcardsAnkiTsv(tsv));
        Assert.StartsWith("#head", anki.Front, StringComparison.Ordinal);
        Assert.Contains("〔1〕", anki.Front, StringComparison.Ordinal);
        Assert.DoesNotContain("相同", anki.Front, StringComparison.Ordinal);
        Assert.Contains("另一个词相同。", anki.Back, StringComparison.Ordinal);
        Assert.Contains("=1", anki.Back, StringComparison.Ordinal);
        Assert.Empty(anki.Refs);
        Assert.Throws<InvalidDataException>(() => CourseExporter.ImportFlashcardsCsv("a,\"unfinished"));
        Assert.Throws<InvalidDataException>(() => CourseExporter.ImportFlashcardsCsv("front,back,topic_id,refs,cloze_json\na,b,t,r,[null]"));
    }

    [Fact]
    public void HostChecksFormulasPartsAndMembershipInTheCardsOwnEvidence()
    {
        var validator = new CourseValidator(new GradingEngine(), CourseScaleLimits.Default with { MinExercises = 0 },
            formulaCheck: latex => latex.Length <= 3);
        var citation = new CitationPayload { SourceId = "s", Locator = new() { Kind = "page", Page = 1 }, Quote = "quote" };
        var manifest = new CourseManifestPayload { Id = "c", Title = "C", Citations = new() { ["ref"] = citation, ["other"] = citation } };
        var allowed = manifest.Citations.Keys.ToHashSet(StringComparer.Ordinal);
        var valid = new TopicFilePayload { TopicId = "t", Cards = [Card] };
        Assert.True(validator.ValidateTopic(manifest, valid, allowed).IsValid);
        var wrong = validator.ValidateTopic(manifest, valid with
        {
            Cards = [Card with { Cloze = [new("visible")], FrontMedia = new("too long", "other") }]
        }, allowed);
        Assert.Contains(wrong.Issues, i => i.Code == "invalid_cloze");
        Assert.Contains(wrong.Issues, i => i.Code == "invalid_formula");
        Assert.Contains(wrong.Issues, i => i.Code == "unauthorized_citation");
        Assert.False(CourseValidator.IsReadableTopic(valid with { Cards = [Card with { Cloze = [null!] }] }));
    }
}
