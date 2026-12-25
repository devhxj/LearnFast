using LearnFast.Core.Abstractions;

namespace LearnFast.App.Platform;

/// <summary>桌面端默认媒体采集占位实现（Android 端替换为系统相机拍照采集实现）。</summary>
public sealed class UnsupportedMediaCaptureService : IPlatformMediaCaptureService
{
    public bool IsCameraCaptureAvailable => false;

    public Task<string?> CapturePhotoAsync(string promptTitle, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(null);
}
