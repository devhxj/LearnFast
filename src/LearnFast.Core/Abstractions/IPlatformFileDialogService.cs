namespace LearnFast.Core.Abstractions;

/// <summary>平台文件选择/保存对话框接缝（解耦桌面弹窗与无头测试）。</summary>
public interface IPlatformFileDialogService
{
    Task<string?> PickOpenFileAsync(string title, IReadOnlyList<string> allowedExtensions, CancellationToken cancellationToken = default);
    Task<string?> PickSaveFileAsync(string title, string defaultFileName, string extension, CancellationToken cancellationToken = default);
}
