using System.Globalization;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Cook;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.App.UI.Pages;

/// <summary>课程库中的读取草稿。恢复只打开检查页，放弃需要在同一条目上再次确认。</summary>
public sealed partial class MainPage
{
    private CourseDraftSession? _draftSession;
    private CookRunRecordPayload? _confirmDiscard;
    private bool _discardingReview;
    private int _restoreVersion;

    private void TrackDraft(CookRunRecordPayload run, IngestReviewState review, SourceFileVersions versions, CookRunSnapshot? checkpoint = null)
    {
        if (run.OutlineEdits is { } edits && OutlineEditor is { } editor &&
            !editor.Restore(edits, run.SourceEdits is not null || versions.Revoked.Count > 0))
            _statusBanner.Value = AppStrings.Get("outline.invalid_draft");
        _draftSession = new(_runtime!.CourseRepository, run, versions, review, checkpoint, OutlineEditor, (session, saved, snapshot) => DispatchUi(() =>
        {
            if (session != _draftSession || _dataRetired || _discardingReview) return;
            if (saved.Record.SourceEdits is not null) _outlineApproved = false;
            // 保留正在确认的同一条目。编辑期间只更新库数据，不让定时保存重建正文和列表。
            _pending = _pending.Select(item => session.IsFor(item.Record) ? new PendingRun(saved.Record, snapshot) : item).ToArray();
            if (_confirmDiscard is { } confirming && session.IsFor(confirming)) _confirmDiscard = saved.Record;
            if (saved.ChangedOriginals.Count == 0)
            {
                if (ActiveTabId == TabCourses) _workflowVersion.Value++;
                return;
            }
            foreach (var source in review.Sources.Where(s => s.Original is not null && !s.OriginalUnavailable &&
                saved.ChangedOriginals.Contains(s.SourceId, StringComparer.Ordinal)).ToArray())
                review.MarkOriginalUnavailable(source.SourceId, focus: false);
            _statusBanner.Value = AppStrings.Get("source.original_changed");
            _workflowVersion.Value++;
        }));
        _pending = _pending.Where(item => !_draftSession.IsFor(item.Record)).Prepend(new PendingRun(run, checkpoint)).ToArray();
    }

    // 定时保存、离页和退出共用同一队列。规划先等待队列排空，再独占资料及运行记录。
    private Task SaveCourseDraft(bool periodic = false, bool planning = false)
    {
        if (_draftSession is not { } session || _cooking is not null || _dataRetired || _dataRequest is not null || _discardingReview || _endingCook)
            return Task.CompletedTask;
        var previous = session.Pending;
        var save = session.Save(periodic, planning);
        if (save != previous) RunBackgroundSave(() => save);
        return save;
    }

    private Node BuildSourceReviewRow(ThemePalette p, AdaptiveLayoutProfile layout, CookRunRecordPayload run)
    {
        var confirm = ReferenceEquals(_confirmDiscard, run);
        var row = new Div
        {
            Key = run.RunId,
            Style = $"display:flex; flex-direction:column; gap:8px; padding:14px; border:1px solid {p.BorderSoft}; background-color:{p.CardGlass}; border-radius:{UiDesignTokens.RadiusMd}px; min-width:0;"
        };
        row.Children.Add(new Text(run.SourceReview!.Title)
        {
            Style = $"font-size:15px; font-weight:600; color:{p.Ink}; overflow:hidden; text-overflow:ellipsis; white-space:nowrap;"
        });
        var stamp = run.SourceReview.SavedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        row.Children.Add(new Text(AppStrings.Format("ingest.draft_info", run.SourceIds.Count, stamp))
        {
            Style = $"font-size:13px; color:{p.MutedInk};"
        });
        if (confirm)
            row.Children.Add(new Text(AppStrings.Get("ingest.discard_hint")) { Style = $"font-size:13px; color:{p.Cinnabar};" });
        var buttons = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
        void Confirm(bool value)
        {
            _confirmDiscard = value ? run : null;
            _workflowVersion.Value++;
        }
        var enabled = !MaterialsBusy && _cooking is null;
        buttons.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(confirm ? "cook.cancel" : "ingest.resume"),
            confirm ? UiButtonVariant.Secondary : UiButtonVariant.TintInfo, () =>
            {
                if (confirm) Confirm(false);
                else RunUiAction(() => RestoreCookAsync(run));
            }, enabled: enabled));
        buttons.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(confirm ? "ingest.discard_confirm" : "ingest.discard_draft"),
            confirm ? UiButtonVariant.TintDanger : UiButtonVariant.Secondary, () =>
            {
                if (confirm) RunUiAction(() => DiscardReviewAsync(run));
                else Confirm(true);
            }, enabled: enabled));
        row.Children.Add(buttons);
        return row;
    }

    private async Task DiscardReviewAsync(CookRunRecordPayload run)
    {
        if (_runtime is not { } runtime || ActiveTabId != TabCourses || !ReferenceEquals(_confirmDiscard, run)
            || _cooking is not null || MaterialsBusy) return;
        var active = _draftSession?.IsFor(run) == true ? _draftSession : null;
        _restoreVersion++;
        _confirmDiscard = null;
        _discardingReview = true;
        _workflowVersion.Value++;
        var removed = false;
        try
        {
            await TrackLocalSaveAsync(Task.Run(() => active is not null ? active.DiscardAsync() :
                SourceReviewStore.DiscardAsync(runtime.CourseRepository, run))).ConfigureAwait(false);
            removed = true;
        }
        finally
        {
            DispatchUi(() =>
            {
                _discardingReview = false;
                if (removed && active is not null && _draftSession == active)
                {
                    _review?.DiscardRecognition();
                    _draftSession = null;
                    _review = null;
                    _draftCourseId = null;
                    _draftExamDate = null;
                    _panel = null;
                    runtime.Lifecycle.ActiveCookPanel = null;
                }
                if (removed) RemovePending(run);
                _workflowVersion.Value++;
                RunUiAction(LoadLibraryAsync);
            });
        }
    }
}
