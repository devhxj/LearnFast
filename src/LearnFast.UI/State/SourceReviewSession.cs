using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.App.State;

/// <summary>规划前的自动保存队列。界面线程只比较资料引用和原页号，后台按顺序写入发生变化的资料。</summary>
/// <remarks>读取检查用新记录替换编辑过的资料。只需复制资料列表即可冻结一次保存，不复制长文档的每一页。</remarks>
internal sealed class SourceReviewSession(FileSystemCourseRepository repository, CookRunRecordPayload run, IngestReviewState review,
    Action<SourceReviewSession, SourceReviewSave> committed)
{
    // 请求快照只在 UI 线程访问。实际提交的版本和失效集合由串行后台任务维护，放弃时等待 Pending 后再读版本。
    private SourceManifestPayload[] _requested = review.Sources.ToArray();
    private (string Id, int Page) _cursor = (run.SourceReview!.SourceId, run.SourceReview.PageNumber);
    private SourceManifestPayload[] _saved = review.Sources.ToArray();
    private readonly HashSet<string> _unavailable = new(StringComparer.Ordinal);
    private CookRunRecordPayload _stored = run;
    private readonly (string Course, string Run) _identity = (run.CourseId, run.RunId);

    public Task Pending { get; private set; } = Task.CompletedTask;
    /// <summary>仅在最后一次保存完成且编辑已冻结后交给规划器。</summary>
    public SourceReviewBookmark SavedBookmark => _stored.SourceReview!;
    public bool IsFor(CookRunRecordPayload record) => _identity == (record.CourseId, record.RunId);

    public async Task DiscardAsync()
    {
        await Pending.ConfigureAwait(false);
        await SourceReviewStore.DiscardAsync(repository, _stored).ConfigureAwait(false);
    }

    public Task Save(bool periodic, bool planning)
    {
        var previous = Pending;
        if ((periodic && !previous.IsCompleted) || review.SelectedSourceId is not { } id) return previous;
        var page = review.SelectedPageNumber;
        if (!planning && _cursor == (id, page) && !previous.IsFaulted &&
            review.Sources.SequenceEqual(_requested, ReferenceEqualityComparer.Instance)) return previous;

        _cursor = (id, page);
        var sources = _requested = review.Sources.ToArray();
        return Pending = Task.Run(async () =>
        {
            // 每次失败已由界面独立报告。后续快照仍从最后成功写入的版本继续，不能让一次失败封死整条队列。
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            var changes = sources.Where((source, i) => planning || !ReferenceEquals(_saved[i], source))
                .Select(EnsureReviewed).ToArray();
            var saved = await SourceReviewStore.SaveAsync(repository, _stored, changes, id, page).ConfigureAwait(false);
            _stored = saved.Record;
            _saved = sources;
            _unavailable.UnionWith(saved.ChangedOriginals);
            committed(this, saved);
            // 更早的自动保存可能刚刚撤销确认，UI 通知尚在排队。不得使用规划按钮原先捕获的确认快照。
            if (planning && sources.FirstOrDefault(HasStaleOriginal) is { } stale)
                throw new SourceOriginalChangedException(stale.SourceId);
        });
    }

    private bool HasStaleOriginal(SourceManifestPayload source) => !source.OriginalUnavailable &&
        source.Original is not null && _unavailable.Contains(source.SourceId);

    private SourceManifestPayload EnsureReviewed(SourceManifestPayload source) =>
        HasStaleOriginal(source) ? SourceEvidence.RequireReview(source) : source;
}
