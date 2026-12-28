using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.UI.Components;

/// <summary>用户主动播放本地原声。切换页面、出处或课程后，关闭片段解码和音频设备。</summary>
public sealed partial class SourceAudioPlayer : Component
{
    public required ISourceAudioReader Reader { get; init; }
    public required SourceAudioClip Clip { get; init; }
    public required ThemePalette Palette { get; init; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    private CancellationTokenSource? _playback;
    private bool _failed;

    protected override Node Build()
    {
        var label = _playback is not null ? AppStrings.Get("source.stop_audio") :
            _failed ? AppStrings.Get("source.retry_audio") :
            Clip.EndSeconds - Clip.StartSeconds > SourceAudioClip.MaxDurationSeconds
                ? AppStrings.Format("source.short_audio", SourceAudioClip.MaxDurationSeconds)
                : AppStrings.Get("source.play_audio");
        return UiPrimitives.Button(Palette, Layout, label, UiButtonVariant.Secondary, Toggle, compact: true);
    }

    private void Toggle()
    {
        if (_playback is not null)
        {
            _playback.Cancel();
            return;
        }
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        _failed = false;
        var session = _playback = new CancellationTokenSource();
        Invalidate();
        _ = PlayAsync();

        async Task PlayAsync()
        {
            var failed = false;
            try
            {
                var bytes = await Reader.ReadAudioClipAsync(Clip, session.Token).ConfigureAwait(false);
                session.Token.ThrowIfCancellationRequested();
                using var wave = new MemoryStream(bytes, writable: false);
                await DesktopAudio.PlayAsync(wave, session.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (session.IsCancellationRequested) { }
            catch (Exception ex) when (ex is IOException or InvalidDataException or InvalidOperationException
                or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OperationCanceledException
                or NotSupportedException or ArgumentException or System.Text.Json.JsonException)
            {
                // 驱动、原件或解码器损坏时保留文字出处和重试入口。
                failed = true;
            }
            finally
            {
                dispatcher.Post(() =>
                {
                    if (ReferenceEquals(_playback, session))
                    {
                        _playback = null;
                        _failed = failed && !session.IsCancellationRequested;
                        if (IsMounted) Invalidate();
                    }
                    session.Dispose();
                });
            }
        }
    }

    protected override void OnUnmount()
    {
        _playback?.Cancel();
        _playback = null;
        base.OnUnmount();
    }
}
