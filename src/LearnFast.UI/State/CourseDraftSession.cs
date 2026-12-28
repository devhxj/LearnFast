using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.App.State;

/// <summary>检查和大纲编辑共用一条有序的保存队列。回到资料页后，仍以刚写完的大纲版本为基线。</summary>
/// <remarks>界面只捕获不可变快照。后台独占实际提交版本，直到批准、重排或放弃等待队列完成后再移交。</remarks>
internal sealed class CourseDraftSession(FileSystemCourseRepository repository, CookRunRecordPayload run, SourceFileVersions versions,
    IngestReviewState review, CookRunSnapshot? checkpoint, OutlineEditorState? editor,
    Action<CourseDraftSession, SourceReviewSave, CookRunSnapshot?> committed)
{
    private SourceManifestPayload?[] _requested = review.Sources.Select(s => versions.Revoked.Contains(s.SourceId) ? null : s).ToArray();
    private (string? Id, int Page) _cursor = (review.SelectedSourceId, review.SelectedPageNumber);
    private (CookOutlinePayload? Draft, string? Tier) _requestedOutline = (editor?.Draft, editor?.SelectedScale);
    private readonly SourceManifestPayload[] _opened = review.Sources.ToArray();
    private SourceManifestPayload?[] _saved = review.Sources.Select(s => versions.Revoked.Contains(s.SourceId) ? null : s).ToArray();
    private (CookOutlinePayload? Draft, string? Tier) _savedOutline = (editor?.Draft, editor?.SelectedScale);
    private readonly HashSet<string> _unavailable = new(StringComparer.Ordinal);
    private CookRunRecordPayload _stored = run;
    private CookRunSnapshot? _checkpoint = checkpoint;
    public Task Pending { get; private set; } = Task.CompletedTask;
    private readonly (string Course, string Run) _identity = (run.CourseId, run.RunId);
    private readonly bool _openedFromCorrections = run.SourceEdits is not null || versions.Revoked.Count > 0;
    public bool InitialReview { get; } = run.SourceReview is not null;
    public SourceReviewBookmark? SavedBookmark => _stored.SourceReview;
    public string? SavedHash => InitialReview ? null : _checkpoint?.ContentHash;
    public SourceFileVersions Versions => versions;
    public bool IsFor(CookRunRecordPayload record) => _identity == (record.CourseId, record.RunId);

    /// <summary>用户回到检查页并修改资料后，旧批准不能启动写作。仅移动光标不触发重新规划。</summary>
    public bool NeedsReplanning => !InitialReview && (_openedFromCorrections ||
        !review.Sources.SequenceEqual(_opened, ReferenceEqualityComparer.Instance));

    public async Task DiscardAsync()
    {
        await Pending.ConfigureAwait(false);
        if (!InitialReview) throw new CookRunChangedException();
        await SourceReviewStore.DiscardAsync(repository, _stored).ConfigureAwait(false);
    }

    /// <summary>排在已提交保存之后。未保存的编辑已由用户明确放弃，原件错误不阻止结束，主文件版本冲突仍须拒绝。</summary>
    public async Task<CookCancellation> CancelAsync(IBridgeEventSink sink)
    {
        await Pending.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (InitialReview || _checkpoint is null) throw new CookRunChangedException();
        return await _checkpoint.CancelAsync(repository, sink).ConfigureAwait(false);
    }

    public Task Save(bool periodic, bool planning)
    {
        var previous = Pending;
        if ((periodic && !previous.IsCompleted) || review.SelectedSourceId is not { } id) return previous;
        var page = review.SelectedPageNumber;
        var outline = (Draft: editor?.Draft, Tier: editor?.SelectedScale);
        var cursorChanged = _cursor != (id, page) && (InitialReview || NeedsReplanning);
        if (!planning && !cursorChanged && (!previous.IsFaulted || periodic) &&
            ReferenceEquals(_requestedOutline.Draft, outline.Draft) && _requestedOutline.Tier == outline.Tier &&
            review.Sources.SequenceEqual(_requested, ReferenceEqualityComparer.Instance)) return previous;

        _cursor = (id, page);
        _requestedOutline = outline;
        var edits = editor?.Capture();
        var sources = review.Sources.ToArray();
        _requested = sources;
        return Pending = Task.Run(async () =>
        {
            // 显式保存可从最后一次成功的版本重试。定时器不会每秒重试同一个冲突并反复打断用户。
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            var changes = sources.Where((source, i) => !ReferenceEquals(_saved[i], source))
                .Select(EnsureReviewed).ToArray();
            SourceReviewSave save;
            if (InitialReview)
            {
                save = await SourceReviewStore.SaveAsync(repository, _stored, changes, id, page, versions: versions).ConfigureAwait(false);
            }
            else
            {
                if (_checkpoint is null) throw new CookRunChangedException();
                if (!ReferenceEquals(_savedOutline.Draft, outline.Draft) || _savedOutline.Tier != outline.Tier)
                {
                    _checkpoint = await _checkpoint.SaveOutlineEditsAsync(repository, edits).ConfigureAwait(false);
                    _savedOutline = outline;
                }
                IReadOnlyList<string> unavailable = [];
                if (changes.Length > 0 || cursorChanged)
                    (_checkpoint, unavailable) = await SourceReviewStore.SaveCorrectionsAsync(repository, _checkpoint,
                        versions, changes, id, page).ConfigureAwait(false);
                save = new(_checkpoint.Record, unavailable);
            }
            _stored = save.Record;
            _saved = sources;
            _unavailable.UnionWith(save.ChangedOriginals);
            committed(this, save, InitialReview ? null : _checkpoint);
            // 先前的保存可能刚撤销确认，而界面通知尚在排队。禁止用规划按钮捕获的旧快照启动模型。
            if (planning && sources.FirstOrDefault(HasStaleOriginal) is { } stale)
                throw new SourceOriginalChangedException(stale.SourceId);
        });
    }

    private bool HasStaleOriginal(SourceManifestPayload source) => !source.OriginalUnavailable &&
        source.Original is not null && _unavailable.Contains(source.SourceId);

    private SourceManifestPayload EnsureReviewed(SourceManifestPayload source) =>
        HasStaleOriginal(source) ? SourceEvidence.RequireReview(source) : source;
}
