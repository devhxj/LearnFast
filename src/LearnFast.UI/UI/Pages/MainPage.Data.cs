using AwAUI.UI;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.App.UI.Pages;

/// <summary>数据操作占用独立页面，在预览和确认之间阻止导航、计时和其他写入。提交后旧工作区不再接受输入。</summary>
public sealed partial class MainPage
{
    /// <summary>桌面宿主重建组合根及所有页面，旧课程对象和编辑草稿不能跨越数据目录切换。</summary>
    public Action? OnReopenData { get; init; }

    private int _activeActions;
    private CancellationTokenSource? _dataRequest;
    private DataTask? _dataTask;
    private LearningDataDeletion? _deletion;
    private string? _targetDirectory;
    private string? _dataResult;
    private bool _dataFailed;
    private bool _dataRetired;
    private bool _clearing;
    private MigrationProgress? _migration;
    private enum DataTask { Backup, Migrate, Delete }

    private Node BuildDataActions(ThemePalette p, AdaptiveLayoutProfile layout, bool onboarding)
    {
        var row = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
        void Add(string key, UiButtonVariant variant, DataTask action) =>
            row.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(key), variant, () => ShowDataTask(action),
                enabled: _runtime is not null, compact: true));

        if (_runtime?.FileDialogs.SupportsDirectorySelection == true)
            Add("data.choose", UiButtonVariant.Secondary, DataTask.Migrate);
        if (!onboarding)
        {
            Add("data.backup", UiButtonVariant.Primary, DataTask.Backup);
            Add("data.delete", UiButtonVariant.TintDanger, DataTask.Delete);
        }
        return row;
    }

    private void ShowDataTask(DataTask action)
    {
        if (_runtime is null || _dataTask is not null) return;
        _dataTask = action;
        _dataResult = null;
        _migration = null;
        _dataFailed = false;
        _workflowVersion.Value++;
        if (Volatile.Read(ref _activeActions) != 0 || MaterialsBusy || _cooking is not null || _attachment is not null)
        {
            _dataFailed = true;
            _dataResult = AppStrings.Get("data.busy");
            return;
        }
        if (action != DataTask.Backup) StartDataTask(false);
    }

    private void CloseDataTask()
    {
        if (_dataRequest is { } pending)
        {
            if (!_clearing) pending.Cancel();
            return;
        }
        if (_dataRetired)
        {
            try { OnReopenData?.Invoke(); }
            catch (Exception)
            {
                _dataFailed = true;
                _dataResult = AppStrings.Get("data.restart");
                _workflowVersion.Value++;
            }
            return;
        }
        _dataTask = null;
        _deletion = null;
        _targetDirectory = null;
        _dataResult = null;
        _workflowVersion.Value++;
    }

    private void StartDataTask(bool confirmed)
    {
        if (_dataRequest is not null || _dataTask is not { } action || _runtime is null || _dataResult is not null) return;
        _clearing = confirmed && action == DataTask.Delete;
        var request = _dataRequest = new CancellationTokenSource();
        _workflowVersion.Value++;
        _ = ExecuteDataTaskAsync(action, request, confirmed);
    }

    private async Task ExecuteDataTaskAsync(DataTask action, CancellationTokenSource request, bool confirmed)
    {
        var ct = request.Token;
        var runtime = _runtime!;
        var dialog = runtime.FileDialogs;
        var storage = runtime.LearningData;
        string? message = null;
        var retired = false;
        var failed = false;
        var close = false;
        var preview = _deletion;
        var folder = _targetDirectory;
        try
        {
            if (_course is { } course) await course.FlushAsync();
            ct.ThrowIfCancellationRequested();
            switch (action)
            {
                case DataTask.Migrate when !confirmed:
                    folder = await dialog.PickDirectoryAsync(AppStrings.Get("data.empty_folder"), ct);
                    close = folder is null;
                    break;
                case DataTask.Migrate when folder is not null:
                    long last = 0;
                    var copy = await Task.Run(() => storage.MigrateAsync(folder, ct, progress =>
                    {
                        var now = Environment.TickCount64;
                        if (now - last < 125 && progress.Completed != progress.Total) return;
                        last = now;
                        DispatchUi(() =>
                        {
                            if (request != _dataRequest) return;
                            _migration = progress;
                            _workflowVersion.Value++;
                        });
                    }), ct);
                    retired = true;
                    message = AppStrings.Format("data.moved", copy.Files.Count, folder);
                    break;
                case DataTask.Delete when !confirmed:
                    preview = await Task.Run(() => storage.PreviewDeletionAsync(ct), ct);
                    if (preview.FileCount == 0) message = AppStrings.Get("data.empty");
                    break;
                case DataTask.Delete when preview is not null:
                    var remainder = await Task.Run(() => storage.ClearAsync(preview, ct), ct);
                    retired = true;
                    failed = remainder is not null;
                    message = remainder is null ? AppStrings.Get("data.deleted") : AppStrings.Format("data.remainder", remainder);
                    break;
                case DataTask.Backup when confirmed:
                    var output = await dialog.PickSaveFileAsync(AppStrings.Get("data.backup"),
                        $"LearnFast-{DateTime.Today:yyyy-MM-dd}.zip", ".zip", ct);
                    if (output is null) { close = true; break; }
                    var backup = await Task.Run(() => storage.BackupAsync(output, ct), ct);
                    message = AppStrings.Format("data.exported", backup.Files.Count, output);
                    break;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { close = true; }
        catch (LearningDataRecoveryException ex)
        {
            failed = retired = true;
            message = AppStrings.Format("data.recovery", ex.DirectoryPath);
        }
        catch (ArgumentException) when (action == DataTask.Migrate)
        {
            failed = true;
            message = AppStrings.Get("data.empty_folder");
        }
        catch (Exception)
        {
            failed = true;
            message = AppStrings.Get("data.failed");
        }
        finally
        {
            DispatchUi(() =>
            {
                request.Dispose();
                if (_dataRequest != request) return;
                _dataRequest = null;
                _clearing = false;
                _deletion = preview;
                _targetDirectory = folder;
                _dataRetired = retired;
                _dataFailed = failed;
                _dataResult = message;
                if (close) CloseDataTask();
                else _workflowVersion.Value++;
            });
        }
    }

    private Node BuildDataDialog(ThemePalette p, AdaptiveLayoutProfile layout, DataTask action)
    {
        var title = action switch
        {
            DataTask.Migrate => "data.choose",
            DataTask.Backup => "data.backup",
            _ => "data.delete"
        };
        var body = new List<Node>();
        var waiting = _dataRequest is not null;
        var result = _dataResult is not null;
        var warning = action == DataTask.Delete && !result;
        var note = _dataResult ?? (waiting ? AppStrings.Get("settings.working") : action switch
        {
            DataTask.Migrate => AppStrings.Format("data.move_hint", _targetDirectory!),
            DataTask.Backup => AppStrings.Get("data.privacy"),
            _ => AppStrings.Format("data.confirm_delete", _deletion!.FileCount, _deletion.Bytes)
        });
        body.Add(UiPrimitives.AlertBanner(p, note, _dataFailed || warning ? UiTone.Danger : result ? UiTone.Success : UiTone.Info));
        if (waiting && _migration is { Total: > 0 } migration)
            body.Add(UiPrimitives.ProgressBar(p, migration.Completed / (double)migration.Total));
        if (_dataRetired && OnReopenData is null) body.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("data.restart"), UiTone.Info));
        else if (!_clearing)
        {
            var buttons = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:12px;" };
            buttons.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(_dataRetired ? "data.reopen" : result ? "nav.back" : "cook.cancel"),
                UiButtonVariant.Secondary, CloseDataTask));
            if (!waiting && !result)
                buttons.Children.Add(UiPrimitives.Button(p, layout,
                    AppStrings.Get(warning ? "data.erase" : action == DataTask.Backup ? "data.save" : "data.move"),
                    warning ? UiButtonVariant.TintDanger : UiButtonVariant.Primary, () => StartDataTask(true)));
            body.Add(buttons);
        }

        return new Div
        {
            Style = $"width:100%; height:100%; padding:20px; overflow-y:auto; box-sizing:border-box; background-color:{p.Paper};",
            Children =
            {
                UiPrimitives.SectionCard(p, layout, AppStrings.Get(title),
                    AppStrings.Format("main.data_dir_label", _runtime!.DataDirectory), children: body.ToArray())
            }
        };
    }
}
