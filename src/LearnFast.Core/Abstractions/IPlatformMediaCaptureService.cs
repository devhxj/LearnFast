namespace LearnFast.Core.Abstractions;

/// <summary>
/// 跨平台相机拍照采集接缝（Android 手机/平板直接拍摄白板、板书或纸质讲义进入读取检查流程；桌面端默认不可用）。
/// </summary>
public interface IPlatformMediaCaptureService
{
    bool IsCameraCaptureAvailable { get; }

    /// <summary>调起系统相机拍摄一张资料照片并返回已写入暂存路径的本地文件，用户取消或不支持时返回 <see langword="null"/>。</summary>
    Task<string?> CapturePhotoAsync(string promptTitle, CancellationToken cancellationToken = default);
}
