using System.Text;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Export;
using LearnFast.Core.Validation;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>将 CSV 导入为独立的外部卡组。忽略文件携带的课内引用与路径，按原始行重建可追溯摘录。</summary>
public sealed class FlashcardImportService(ICourseRepository repository, IGradingEngine grading)
{
    public async Task<(CourseManifestPayload Manifest, int Count)> ImportAsync(string title, string csv, CancellationToken ct = default)
    {
        var cards = CourseExporter.ImportFlashcardsCsv(csv);
        if (cards.Count == 0) throw new InvalidDataException("CSV · front,back");
        var id = $"cards-{Guid.NewGuid():N}";
        const string sourceId = "csv";
        var pages = new List<SourcePagePayload>(cards.Count);
        var topics = new List<TopicFilePayload>();
        var summaries = new List<TopicSummaryPayload>();
        var citations = new Dictionary<string, CitationPayload>(StringComparer.Ordinal);
        var validator = new CourseValidator(grading, CourseScaleLimits.Default with { MinExercises = 0 });
        foreach (var group in cards.GroupBy(c => c.TopicId, StringComparer.Ordinal))
        foreach (var batch in group.Chunk(CourseScaleLimits.Default.MaxCards))
        {
            var topicId = $"t{topics.Count + 1}";
            var normalized = new List<CardPayload>(batch.Length);
            foreach (var card in batch)
            {
                var page = pages.Count + 1;
                var quote = $"{card.Front}\n{card.Back}";
                var citation = $"csv_{page}";
                pages.Add(new SourcePagePayload { PageNumber = page, Text = quote });
                citations.Add(citation, new CitationPayload { SourceId = sourceId, Locator = new() { Kind = "page", Page = page }, Quote = quote });
                normalized.Add(card with { TopicId = topicId, Refs = [citation] });
            }
            summaries.Add(new TopicSummaryPayload { Id = topicId, Title = group.Key, File = $"topics/{topicId}.json", Status = LearnFastDomainConstants.TopicStatuses.Ready });
            topics.Add(new TopicFilePayload { TopicId = topicId, Cards = normalized });
        }
        var manifest = new CourseManifestPayload { Id = id, Title = title, Origin = LearnFastDomainConstants.CourseOrigins.External,
            Topics = summaries, Citations = citations };
        var allowed = citations.Keys.ToHashSet(StringComparer.Ordinal);
        var accepted = new CourseValidator.CourseIds();
        foreach (var topic in topics)
        {
            var validation = validator.ValidateNextTopic(manifest, topic, allowed, accepted);
            if (!validation.IsValid) throw new InvalidDataException(validation.Issues[0].Message);
        }

        // 最后写入清单。未写完的卡组不会出现在课程库中，用户已有课程也不受影响。
        var source = new SourceManifestPayload
        {
            SourceId = sourceId, Title = title, SourceKind = LearnFastDomainConstants.SourceKinds.Flashcards,
            RawSha256 = AtomicJsonStore.ComputeNormalizedSha256(Encoding.UTF8.GetBytes(csv)),
            TrustLevel = LearnFastDomainConstants.TrustLevels.ExternalUntrusted, Pages = pages
        };
        await repository.SaveSourceAsync(id, source, ct);
        foreach (var topic in topics) await repository.SaveTopicAsync(id, topic, cancellationToken: ct);
        await repository.SaveManifestAsync(manifest, cancellationToken: ct);
        return (manifest, cards.Count);
    }
}
