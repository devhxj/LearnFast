using LearnFast.Core.Abstractions;

namespace LearnFast.App.Platform;

/// <summary>无原生文件弹窗实现时的默认占位服务（桌面端由 Windows 模块初始化器替换，Android 端由 SAF 实现替换）。</summary>
public sealed class UnsupportedFileDialogService : IPlatformFileDialogService
{
    public Task<string?> PickOpenFileAsync(
        string title,
        IReadOnlyList<string> allowedExtensions,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);

    public Task<string?> PickSaveFileAsync(
        string title,
        string defaultFileName,
        string extension,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}
