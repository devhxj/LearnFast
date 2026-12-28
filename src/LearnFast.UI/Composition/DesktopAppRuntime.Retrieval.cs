using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Retrieval;
using LearnFast.Infrastructure.Sqlite;

namespace LearnFast.App.Composition;

/// <summary>模型测试采用单独的推理会话和无私人内容的固定短句。只在保存后才将草稿用于课程与查询。</summary>
public sealed partial class DesktopAppRuntime
{
    public Task<bool> ProbeEmbeddingAsync(EmbeddingConfigPayload draft, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            using var probe = new HybridEmbeddingClient(httpClient: _sharedHttpClient);
            var options = BuildEffectiveEmbeddingOptions(draft);
            var documents = await probe.EmbedAsync(["Study notes", "Course"], options, ct).ConfigureAwait(false);
            if (documents?.IsComplete(2) != true) return false;
            var query = await probe.EmbedAsync(["Study"], options with { InputKind = EmbeddingInputKind.Query }, ct).ConfigureAwait(false);
            return query?.IsComplete(1) == true && query.Dimensions == documents.Dimensions && query.Model == documents.Model;
        }, ct);

    public Task<bool> ProbeRerankAsync(RerankConfigPayload draft, CancellationToken ct = default) =>
        Task.Run(async () =>
        {
            using var probe = new RerankService(BuildEffectiveRerankConfig(draft), _sharedHttpClient);
            var scores = await probe.ScoreAsync("Study", ["Study notes", "Course"], ct).ConfigureAwait(false);
            return scores is { Count: > 0 } && scores.All(s => s.Index is 0 or 1 && double.IsFinite(s.Score));
        }, ct);

    /// <summary>显式重建后回读实际索引，区分无片段、词法降级和向量就绪。</summary>
    public async Task<(int Count, bool HasVectors)> RebuildIndexAsync(string courseId, CancellationToken ct = default)
    {
        var manifest = await CourseRepository.LoadManifestAsync(courseId, ct).ConfigureAwait(false);
        if (manifest is null || manifest.Id != courseId) throw new InvalidDataException(nameof(courseId));
        var count = await IndexSourcesAsync(manifest, ct).ConfigureAwait(false);
        var db = Path.Join(CourseRepository.GetCourseDirectory(courseId), "index.sqlite");
        using var meta = CourseSearchIndex.Open(db, readOnly: true);
        if (count == 0 || !int.TryParse(meta.GetMeta("embedding_dim"), out var dim) || dim <= 0) return (count, false);
        using var index = CourseSearchIndex.Open(db, dim, readOnly: true);
        return (count, index.HasSqliteVec);
    }
}
