using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Cook;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Persistence;
using End = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.App.UI.Pages;

/// <summary>结束生成只关闭当前运行。已发布的主题仍保留在课程库，首次检查草稿另走清理流程。</summary>
public sealed partial class MainPage
{
    private bool _endingCook;

    private Node BuildPendingCookRow(ThemePalette p, AdaptiveLayoutProfile layout, PendingRun item)
    {
        var run = item.Record;
        var title = string.IsNullOrWhiteSpace(run.OutlineEdits?.CourseTitle)
            ? run.ApprovedOutline?.CourseTitle ?? run.RunId : run.OutlineEdits.CourseTitle;
        var enabled = _cooking is null && !MaterialsBusy;
        return new Div
        {
            Key = (run.CourseId, run.RunId),
            Style = "display:flex; flex-direction:row; align-items:center; flex-wrap:wrap; gap:8px; min-width:0;",
            Children =
            {
                UiPrimitives.Button(p, layout, $"{AppStrings.Get("cook.resume")} · {title}",
                    UiButtonVariant.TintInfo, () => RunUiAction(() => RestoreCookAsync(run)), enabled: enabled),
                new EndGenerationAction
                {
                    Key = item.Snapshot?.ContentHash, Palette = p, Layout = layout, Enabled = enabled,
                    Confirm = () =>
                    {
                        if (ActiveTabId == TabCourses && _pending.Any(current => ReferenceEquals(item, current)))
                            RunUiAction(() => EndSavedCookAsync(item));
                    }
                }
            }
        };
    }

    private void EndFromMonitor(CookPanelState panel)
    {
        if (_panel != panel || ActiveTabId != TabCookPanel || panel.IsTerminal || MaterialsBusy) return;
        if (panel.IsRunning)
        {
            StopCook(false);
            return;
        }
        if (_draftSession is { InitialReview: false } session &&
            _pending.FirstOrDefault(item => session.IsFor(item.Record)) is { } item)
            RunUiAction(() => EndSavedCookAsync(item));
    }

    private void RemovePending(CookRunRecordPayload run) =>
        _pending = _pending.Where(item => item.Record.RunId != run.RunId || item.Record.CourseId != run.CourseId).ToArray();

    private async Task EndSavedCookAsync(PendingRun item)
    {
        if (_runtime is not { } runtime || _cooking is not null || MaterialsBusy || item.Record.SourceReview is not null) return;
        var active = _draftSession?.IsFor(item.Record) == true ? _draftSession : null;
        _endingCook = true;
        _restoreVersion++;
        _workflowVersion.Value++;
        CookCancellation? result = null;
        try
        {
            // 关窗须等待这次本地提交。后台只等文件写入，不能依赖 UI 回调来解除关窗等待。
            var save = Task.Run(() => active is not null ? active.CancelAsync(runtime.EventBus) :
                (item.Snapshot ?? throw new CookRunChangedException()).CancelAsync(runtime.CourseRepository, runtime.EventBus));
            await TrackLocalSaveAsync(save).ConfigureAwait(false);
            result = await save.ConfigureAwait(false);
        }
        finally
        {
            DispatchUi(() =>
            {
                _endingCook = false;
                if (result is not null)
                {
                    RemovePending(result.Record);
                    if (active is not null && active == _draftSession)
                    {
                        _draftSession = null;
                        _review?.DiscardRecognition();
                        _review = null;
                        OutlineEditor = null;
                        _outlineApproved = false;
                        // 保留课程编号与面板的已完成主题，用户仍可直接打开这些课次。
                        _panel?.Finish(End.Cancelled);
                    }
                    _statusBanner.Value = result.EventRecorded
                        ? ActiveTabId == TabCookPanel ? string.Empty : AppStrings.Get("cook.cancelled")
                        : AppStrings.Get("cook.end_log_error");
                }
                _workflowVersion.Value++;
                RunUiAction(LoadLibraryAsync);
            });
        }
    }
}
