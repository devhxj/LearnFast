using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Enhancers;

namespace LearnFast.App.State;

public sealed partial class CourseWorkspace
{
    /// <summary>后台读取与前台采用之间以清单实例为基线。它不携带进度、草稿或其他可变会话状态。</summary>
    internal sealed record Publication(CourseManifestPayload Baseline, CourseManifestPayload Manifest,
        IReadOnlyList<TopicFilePayload> Topics, PagePreviewPixels? Cover);

    /// <summary>通知只表明宿主已提交清单。重新读取已公开内容，决不从事件拼出未经校验的主题。</summary>
    internal Task<Publication?> ReadPublicationAsync(bool settled)
    {
        var before = Manifest;
        var previous = Topics;
        var cover = Cover;
        var repo = _runtime.CourseRepository;
        return Task.Run<Publication?>(async () =>
        {
            var (manifest, topics) = await ReadContentAsync(repo, before.Id).ConfigureAwait(false);
            var known = previous.ToDictionary(t => t.TopicId, StringComparer.Ordinal);
            var json = ContractsJsonContext.Default;
            // 续跑会逐个复核以前就绪的主题。若半途取得的清单尚未恢复原来的条目，等下一次通知，
            // 以免在读到一半时短暂切课。暂停和终态则必须采用最后一次实际提交的范围。
            if (!settled && known.Keys.Except(topics.Select(t => t.TopicId), StringComparer.Ordinal).Any()) return null;
            var merged = topics.Select(topic => known.TryGetValue(topic.TopicId, out var original) &&
                SameContent(original, topic, json.TopicFilePayload) ? original : topic).ToArray();
            if (previous.Count == merged.Length && previous.Zip(merged).All(pair => ReferenceEquals(pair.First, pair.Second))
                && SameContent(before, manifest, json.CourseManifestPayload)) return null;
            if (manifest.CoverSha256 != before.CoverSha256)
                cover = manifest.CoverSha256 is { } digest
                    ? (await CourseArtwork.TryLoadAsync(repo.GetCourseDirectory(before.Id), digest).ConfigureAwait(false))?.Preview
                    : null;
            return new(before, manifest, merged, cover);
        });
    }

    /// <summary>只在读取后未另行改课时接受更新。没有变化的主题保持实例，以保留选区、动画和本地变式。</summary>
    internal bool ApplyPublication(Publication update, DateTimeOffset now)
    {
        if (!ReferenceEquals(update.Baseline, Manifest)) return false;
        RefreshContent(update.Manifest, update.Topics, now);
        Cover = update.Cover;
        return true;
    }
}
