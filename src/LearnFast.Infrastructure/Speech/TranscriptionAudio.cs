using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using Microsoft.ML.OnnxRuntime;

namespace LearnFast.Infrastructure.Speech;

/// <summary>给本地整段识别器转发 PCM。仅对已安装的语音活动模型确认无人声的块填入等长静音。</summary>
public static class TranscriptionAudio
{
    private const int BlockBytes = SpeechPcmFormat.TranscriptionBlockSamples * sizeof(short);

    /// <summary>原地筛选仅供整段确认使用的短录音副本。返回是否还有需要识别的信号。</summary>
    /// <remarks>流式识别已消费完整输入。整段静音时不能采纳流式模型可能产生的误识别，也无需启动确认进程。</remarks>
    public static async ValueTask<bool> PrepareRecordingAsync(Memory<byte> recording, IVoiceActivityDetector detector,
        CancellationToken cancellationToken = default)
    {
        var signal = false;
        while (!recording.IsEmpty)
        {
            var block = recording[..Math.Min(recording.Length, BlockBytes)];
            // 即使前面已有语音，后面的每一个窗口仍要独立检查。
            signal |= await FilterBlockAsync(block, detector, cancellationToken).ConfigureAwait(false);
            recording = recording[block.Length..];
        }
        return signal;
    }

    /// <summary>按解码窗口逐段处理，保留原始流的字节数和采样位置。调用者拥有两个流和检测器。</summary>
    /// <remarks>
    /// 一段内只要检测到人声就原样保留，避免裁掉弱音、停顿及相邻单词。原件与在线输入不经过此过滤。
    /// 可选模型缺失或推理失败时保留原始录音。如实际输入或管道损坏，错误仍由识别调用方处理。
    /// </remarks>
    public static async Task CopyAsync(Stream source, Stream destination, IVoiceActivityDetector detector,
        CancellationToken cancellationToken = default)
    {
        if (!detector.IsAvailable)
        {
            await source.CopyToAsync(destination, cancellationToken).ConfigureAwait(false);
            return;
        }

        var buffer = new byte[BlockBytes];
        while (true)
        {
            var count = await source.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false,
                cancellationToken).ConfigureAwait(false);
            if (count == 0) return;
            var block = buffer.AsMemory(0, count);
            await FilterBlockAsync(block, detector, cancellationToken).ConfigureAwait(false);
            await destination.WriteAsync(block, cancellationToken).ConfigureAwait(false);
        }
    }

    private static async ValueTask<bool> FilterBlockAsync(Memory<byte> block, IVoiceActivityDetector detector,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (block.Length % sizeof(short) != 0) throw new InvalidDataException("PCM16");
        if (!Pcm16Mono.HasSignal(block.Span)) return false;
        if (!detector.IsAvailable) return true;
        // 口述可能由 MemoryStream 同步完成读取。模型加载和推理不能占用界面线程。
        var active = await Task.Run(() => HasVoice(detector, block.Span), cancellationToken).ConfigureAwait(false);
        if (!active) block.Span.Clear();
        return active;
    }

    private static bool HasVoice(IVoiceActivityDetector detector, ReadOnlySpan<byte> pcm)
    {
        try
        {
            // 这里仅排除整段背景噪声，单帧人声也保留，不能沿用裁剪长静音时的最短语句要求。
            return detector.DetectSegments(Pcm16Mono.ToSamples(pcm), minSpeechMs: 0).Count != 0 || !detector.IsAvailable;
        }
        catch (Exception error) when (error is OnnxRuntimeException or IOException or UnauthorizedAccessException
            or InvalidDataException or DllNotFoundException or EntryPointNotFoundException)
        {
            return true;
        }
    }
}
