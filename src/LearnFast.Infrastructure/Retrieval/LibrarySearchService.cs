using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using Microsoft.Data.Sqlite;

namespace LearnFast.Infrastructure.Retrieval;

/// <summary>用户发起的跨课程检索，合并课内文本导航与逐页复核的资料命中。</summary>
/// <remarks>课程标题和正文只在本机查找，不送入嵌入或重排服务，也不作为代理检索证据。
/// 每个文件独立读取，损坏索引、单个缺页不能使其他课程的结果丢失。取消请求始终向上抛出。</remarks>
public sealed class LibrarySearchService(ICourseRepository repository, IRetrievalService retrieval)
{
    public async Task<LibrarySearchResult> SearchAsync(IEnumerable<CourseManifestPayload> courses, string query,
        CancellationToken cancellationToken = default)
    {
        var content = new List<CourseContentMatch>();
        var sources = new List<RetrievalHit>();
        var skipped = 0;
        query = query.Trim();
        if (query.Length == 0) return new([], [], 0);
        bool Matches(string? text) => text?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        foreach (var course in courses)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = new CourseContentMatch(course.Id, course.Title);
            if (Matches(course.Title)) content.Add(root);
            foreach (var topic in course.Topics)
            {
                if (topic.Status == LearnFastDomainConstants.TopicStatuses.NeedsReview) continue;
                cancellationToken.ThrowIfCancellationRequested();
                var target = root with { TopicId = topic.Id, TopicTitle = topic.Title };
                if (Matches(topic.Title)) content.Add(target);
                try
                {
                    var file = await repository.LoadTopicAsync(course.Id, topic.Id, cancellationToken).ConfigureAwait(false);
                    if (file?.TopicId != topic.Id) { skipped++; continue; }
                    foreach (var lesson in file.Lessons)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var entry = target with { LessonId = lesson.Id, LessonTitle = lesson.Title };
                        if (Matches(lesson.Title)) content.Add(entry);
                        for (var i = 0; i < lesson.Steps.Count; i++)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var found = lesson.Steps[i].SelectMany(SearchableText).FirstOrDefault(Matches);
                            if (found is not null)
                                content.Add(entry with { StepIndex = i, Excerpt = Excerpt(found, query) });
                        }
                    }
                }
                catch (Exception ex) when (IsUnreadable(ex)) { skipped++; }
            }

            IReadOnlyList<RetrievalHit> hits = [];
            try
            {
                hits = await retrieval.SearchAsync(course.Id, query, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsUnreadable(ex))
            {
                // 本地索引可重建。故障期间仍支持标题与已确认正文的逐字搜索。
                skipped++;
            }
            string[] ids;
            try { ids = repository.ListSourceIds(course.Id).Order(StringComparer.Ordinal).ToArray(); }
            catch (Exception ex) when (IsUnreadable(ex)) { skipped++; continue; }

            foreach (var id in ids)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var source = await repository.LoadSourceAsync(course.Id, id, cancellationToken).ConfigureAwait(false);
                    if (source?.SourceId != id) { skipped++; continue; }
                    var heading = $"{course.Title} · {source.Title}";
                    var start = sources.Count;
                    foreach (var hit in hits.Where(h => h.SourceId == id))
                    {
                        if (SourceEvidence.Resolve(source, hit.Locator, hit.PageOrSegment, hit.Text, cancellationToken) is { } evidence)
                            sources.Add(hit with { CourseId = course.Id, Locator = evidence.Locator, HeadingPath = heading });
                    }

                    if (sources.Count != start) continue;
                    // 无索引、分词器不支持的短词，以及仅标题命中的资料，最多补一条可打开的真实出处。
                    var confirmed = SourceEvidence.ConfirmedPages(source, cancellationToken);
                    var page = confirmed.FirstOrDefault(p => Matches(p.Text)) ?? (Matches(source.Title) ? confirmed.FirstOrDefault() : null);
                    if (page is null) continue;
                    sources.Add(new RetrievalHit(page.CitationId, id, page.PageOrSegment, page.Locator, heading,
                        Excerpt(page.Text, query), 0, false, false) { CourseId = course.Id });
                }
                catch (Exception ex) when (IsUnreadable(ex)) { skipped++; }
            }
        }
        return new(content, sources.OrderByDescending(h => h.Score).ToArray(), skipped);
    }

    private static bool IsUnreadable(Exception error) => error is JsonException or SqliteException or InvalidDataException
        or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException;

    /// <summary>只索引教学内容，不把答案、评分细则、诊断或扩展元数据当作课程片段展示。</summary>
    private static IEnumerable<string?> SearchableText(ContentBlockPayload block)
    {
        if (!LearnFastDomainConstants.BlockTypes.IsKnown(block.Type)) yield break;
        yield return block.Title;
        yield return block.Text;
        yield return block.Markdown;
        yield return block.Prompt;
        yield return block.Latex;
        yield return block.SpokenText;
        yield return block.Expression;
        foreach (var scene in block.Scenes ?? [])
        {
            if (scene is null) continue;
            yield return scene.Title;
            yield return scene.Caption;
        }
    }

    private static string Excerpt(string text, string query)
    {
        const int context = 72;
        var offset = Math.Max(0, text.IndexOf(query, StringComparison.OrdinalIgnoreCase));
        var first = Math.Max(0, offset - context);
        var end = Math.Min(text.Length, offset + Math.Min(query.Length, context) + context);
        if (first > 0 && char.IsLowSurrogate(text[first])) first--;
        if (end < text.Length && char.IsLowSurrogate(text[end])) end++;
        return text[first..end];
    }
}
