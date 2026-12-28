using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.LocalModels;

namespace LearnFast.App.UI.Pages;

/// <summary>设置与首次引导共用安装状态。仅在选择和操作结束时检查磁盘，文件校验与网络请求都在后台完成。</summary>
public sealed partial class MainPage
{
    private enum ModelOperation { Download, Import, Verify }

    private LocalModelPackage? _selectedPackage;
    private LocalModelInstallState _installState;
    private CancellationTokenSource? _installation;
    private ModelTransferProgress? _transfer;
    private string? _modelNotice;
    private bool _installFailed;

    private Node BuildLocalModels(ThemePalette p, AdaptiveLayoutProfile layout, bool microphoneOnly)
    {
        return new LocalModelSettingsView
        {
            Palette = p, Layout = layout,
            Packages = microphoneOnly
                ? [LocalModelPackage.Dictation, LocalModelPackage.Transcription, LocalModelPackage.Vad]
                : LocalModelPackage.All,
            Selected = _selectedPackage, Status = _installState, Progress = _transfer,
            Busy = _installation is not null, FeedbackKey = _modelNotice, Failed = _installFailed,
            OnSelect = SelectPackage,
            OnCancel = () => _installation?.Cancel(),
            OnImport = _runtime?.FileDialogs.SupportsDirectorySelection == true ? () => Run(ModelOperation.Import) : null,
            OnDownload = () => Run(ModelOperation.Download),
            OnVerify = () => Run(ModelOperation.Verify)
        };

        void Run(ModelOperation operation) => RunUiAction(() => ManagePackageAsync(operation));
    }

    private void SelectPackage(LocalModelPackage? package)
    {
        if (_installation is not null || _runtime is null) return;
        _selectedPackage = package;
        _installState = package is null ? default : _runtime.LocalModels.Inspect(package);
        _modelNotice = null;
        _workflowVersion.Value++;
    }

    private void LeaveLocalModels()
    {
        _installation?.Cancel();
        _selectedPackage = null;
        _modelNotice = null;
        _transfer = null;
    }

    private async Task ManagePackageAsync(ModelOperation operation)
    {
        if (_runtime is not { } runtime || _selectedPackage is not { } package || _installation is not null) return;
        var current = _installation = new CancellationTokenSource();
        var ct = current.Token;
        var installer = runtime.LocalModels;
        _modelNotice = operation == ModelOperation.Verify ? "weights.verifying" : "settings.working";
        _installFailed = false;
        _workflowVersion.Value++;
        string? result = null;
        var failed = false;
        var lastUpdate = 0L;
        try
        {
            if (operation == ModelOperation.Verify)
            {
                var valid = await Task.Run(() => installer.VerifyAsync(package, ct), ct);
                failed = !valid;
                result = valid ? "weights.verified" : "weights.mismatch";
                return;
            }

            if (operation == ModelOperation.Import)
            {
                var directory = await runtime.FileDialogs.PickDirectoryAsync(AppStrings.Format("weights.choose", package.Name), ct);
                if (string.IsNullOrWhiteSpace(directory)) return;
                await Task.Run(() => installer.ImportAsync(package, directory, Progress, ct), ct);
            }
            else await Task.Run(() => installer.InstallAsync(package, Progress, ct), ct);
            result = "weights.installed";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            failed = true;
            result = error switch
            {
                HttpRequestException or HttpIOException or OperationCanceledException or EndOfStreamException => "weights.network",
                InvalidDataException => "weights.mismatch",
                PlatformNotSupportedException => "weights.decoder",
                _ => "weights.failed"
            };
        }
        finally
        {
            var state = installer.Inspect(package);
            DispatchUi(() =>
            {
                current.Dispose();
                if (_installation != current) return;
                _installation = null;
                _transfer = null;
                if (_selectedPackage == package)
                {
                    _installState = state;
                    _modelNotice = result;
                    _installFailed = failed;
                }
                _workflowVersion.Value++;
            });
        }

        // 合并高带宽下的进度事件，避免 UI 线程为每个文件块重绘整个设置页。
        void Progress(ModelTransferProgress progress)
        {
            var now = Environment.TickCount64;
            if (!progress.Verifying && progress.Received < progress.Total && now - lastUpdate < 125) return;
            lastUpdate = now;
            DispatchUi(() =>
            {
                if (_installation != current || _selectedPackage != package || ct.IsCancellationRequested) return;
                _transfer = progress;
                _modelNotice = progress.Verifying ? "weights.verifying" : null;
                _workflowVersion.Value++;
            });
        }
    }
}
