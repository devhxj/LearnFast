using System.Text.Json;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Chunking;

namespace LearnFast.App.State;

/// <summary>课次的身份同时包含主题和课次编号，目录和课末导航共用清单顺序。</summary>
internal sealed record CourseLesson(string TopicId, string LessonId, string Title);

/// <summary>资料列表仅持有定位与短摘录。正文、页图和音频由出处查看器在用户打开后按需读取。</summary>
internal sealed record CourseMaterial(string SourceId, string Title, bool ExcerptsOnly, IReadOnlyList<CitationPayload> Locations);

public sealed partial class CourseWorkspace
{
    /// <summary>纯题库没有课文实例，沿用练习池选中的主题。</summary>
    internal string? CurrentTopicId => PracticeTopic?.TopicId;

    internal CourseLesson? NextLesson()
    {
        if (Study is not { } study) return null;
        var found = false;
        foreach (var topic in Topics)
        {
            foreach (var lesson in topic.Lessons)
            {
                if (found) return new(topic.TopicId, lesson.Id, lesson.Title);
                found = topic.TopicId == study.Topic.TopicId && lesson.Id == study.Lesson.Id;
            }
        }
        return null;
    }

    /// <summary>即时检查的更改早于落盘。当前课次从学习状态读，其余课次从进度快照读。</summary>
    internal ConceptStatePayload? LessonProgress(string topicId, string lessonId) =>
        Study is { } study && study.Topic.TopicId == topicId && study.Lesson.Id == lessonId
            ? study.ConceptState : Progress.ConceptStates.GetValueOrDefault(lessonId);

    /// <summary>只在总览页读取资料。未引用的已确认页面同样可查；缺原件和精简包只展示课程保存的引文。</summary>
    internal Task<IReadOnlyList<CourseMaterial>> ReadMaterialsAsync(CancellationToken ct)
    {
        var manifest = Manifest;
        var repo = _runtime.CourseRepository;
        return Task.Run<IReadOnlyList<CourseMaterial>>(async () =>
        {
            var entries = new List<CourseMaterial>();
            var saved = manifest.Citations.Values.ToLookup(c => c.SourceId, StringComparer.Ordinal);
            var ids = repo.ListSourceIds(manifest.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var id in ids.Union(saved.Select(g => g.Key), StringComparer.Ordinal).Order(StringComparer.Ordinal))
            {
                ct.ThrowIfCancellationRequested();
                var title = id;
                if (ids.Contains(id))
                {
                    try
                    {
                        var source = await repo.LoadSourceAsync(manifest.Id, id, ct).ConfigureAwait(false);
                        if (source?.SourceId == id && SourceEvidence.IsReadable(source))
                        {
                            if (!string.IsNullOrWhiteSpace(source.Title)) title = source.Title;
                            var pages = SourceEvidence.ConfirmedPages(source, ct).Select(e => e.Cite(e.Text)).ToArray();
                            if (pages.Length > 0)
                            {
                                entries.Add(new(id, title, false, pages));
                                continue;
                            }
                        }
                    }
                    catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
                    {
                        // 独立资料损坏不能阻止打开其他资料，保留只在课程清单中出现的摘录。
                    }
                }
                entries.Add(new(id, title, true, saved[id].ToArray()));
            }
            return entries;
        }, ct);
    }
}
