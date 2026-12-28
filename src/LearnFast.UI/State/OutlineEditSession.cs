using LearnFast.Contracts.Cook;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.App.State;

/// <summary>按编辑顺序写入大纲草稿。界面只捕获不可变的标题、主题和选项，后台维护已提交的文件版本。</summary>
internal sealed class OutlineEditSession(FileSystemCourseRepository repository, CookRunSnapshot snapshot, OutlineEditorState editor,
    Action<OutlineEditSession, CookRunRecordPayload> committed)
{
    private CookRunSnapshot _stored = snapshot;
    private (CookOutlinePayload Outline, string Tier) _requested = (editor.Draft, editor.SelectedScale);
    public Task Pending { get; private set; } = Task.CompletedTask;
    public string SavedHash => _stored.ContentHash;

    public Task Save(bool periodic)
    {
        var previous = Pending;
        if (periodic && !previous.IsCompleted) return previous;
        var current = (editor.Draft, editor.SelectedScale);
        if (ReferenceEquals(_requested.Outline, current.Draft) && _requested.Tier == current.SelectedScale &&
            (!previous.IsFaulted || periodic)) return previous;
        _requested = current;
        var edits = editor.Capture();
        return Pending = Task.Run(async () =>
        {
            // 临时故障可由下一次显式保存重试。版本冲突仍用原摘要，不能把新版本误当作自己的基线。
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            _stored = await _stored.SaveOutlineEditsAsync(repository, edits).ConfigureAwait(false);
            committed(this, _stored.Record);
        });
    }
}
