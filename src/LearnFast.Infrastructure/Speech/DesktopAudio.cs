using System.Diagnostics;

namespace LearnFast.Infrastructure.Speech;

/// <summary>口述会话的停止信号与输入流分离。停止后识别器仍需读到 EOF，才能提交最后一段文字。</summary>
public interface IDictationCapture : IDisposable
{
    Stream Samples { get; }
    void Finish();
}

/// <summary>桌面音频平台入口。Linux 使用系统 ALSA 默认设备，Windows 使用 waveIn 与 PlaySound。</summary>
public static class DesktopAudio
{
    public static IAudioCaptureProbe CreateProbe() =>
        OperatingSystem.IsLinux() ? new AlsaProbe() : new WindowsAudioCaptureProbe();

    public static IDictationCapture Start() => OperatingSystem.IsLinux() ? new AlsaCapture() : new WindowsAudio();

    public static Task PlayAsync(Stream wav, CancellationToken ct = default) =>
        OperatingSystem.IsLinux() ? PlayAlsaAsync(wav, ct) : WindowsAudio.PlayAsync(wav, ct);

    private const string Record = "/usr/bin/arecord";

    private sealed class AlsaProbe : IAudioCaptureProbe
    {
        public AudioCaptureProbeResult Probe()
        {
            // 枚举逻辑设备不能证明有麦克风权限，首次录音才打开设备，避免仅查看设置就开始采集。
            return File.Exists(Record)
                ? new(AudioCaptureStatus.Available, 1, "ALSA default")
                : new(AudioCaptureStatus.UnsupportedPlatform, 0, "alsa-utils");
        }
    }

    private sealed class AlsaCapture : IDictationCapture
    {
        private readonly Process _process = Process.Start(new ProcessStartInfo(Record)
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-q", "-t", "raw", "-f", "S16_LE", "-r", "16000", "-c", "1", "-d", DictationController.MaxRecordingSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture) }
        }) ?? throw new IOException("arecord");

        public AlsaCapture() => _process.BeginErrorReadLine();
        public Stream Samples => _process.StandardOutput.BaseStream;

        public void Finish()
        {
            try { if (!_process.HasExited) _process.Kill(); }
            catch (InvalidOperationException) { /* 定时停止与用户松键可能同时发生。 */ }
        }

        public void Dispose()
        {
            Finish();
            _process.Dispose();
        }
    }

    private static async Task PlayAlsaAsync(Stream wav, CancellationToken ct)
    {
        using var process = Process.Start(new ProcessStartInfo("/usr/bin/aplay")
        {
            UseShellExecute = false, RedirectStandardInput = true, ArgumentList = { "-q", "-t", "wav" }
        }) ?? throw new IOException("aplay");
        try
        {
            await wav.CopyToAsync(process.StandardInput.BaseStream, ct).ConfigureAwait(false);
            process.StandardInput.Close();
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("aplay");
        }
        finally { if (!process.HasExited) process.Kill(); }
    }
}
