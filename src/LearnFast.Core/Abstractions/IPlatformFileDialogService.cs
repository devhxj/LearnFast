namespace LearnFast.Core.Abstractions;

/// <summary>平台文件选择/保存对话框接缝（解耦桌面弹窗与无头测试）。</summary>
public interface IPlatformFileDialogService
{
    /// <summary>仅宿主有原生目录选择能力时提供迁移入口。取消对话框返回空值。</summary>
    bool SupportsDirectorySelection => false;
    Task<string?> PickDirectoryAsync(string title, CancellationToken cancellationToken = default) => Task.FromResult<string?>(null);
    Task<string?> PickOpenFileAsync(string title, IReadOnlyList<string> allowedExtensions, CancellationToken cancellationToken = default);
    Task<string?> PickSaveFileAsync(string title, string defaultFileName, string extension, CancellationToken cancellationToken = default);
}
