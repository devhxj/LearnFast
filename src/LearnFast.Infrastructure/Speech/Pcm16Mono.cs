using System.Buffers.Binary;
using LearnFast.Contracts.App;

namespace LearnFast.Infrastructure.Speech;

/// <summary>录音和解码片段共用的 16 kHz 单声道 PCM16 边界。短录音可以在内存中补齐 WAV 文件头后提交。</summary>
public static class Pcm16Mono
{
    public const int SampleRate = SpeechPcmFormat.SampleRate;
    public const int BytesPerSecond = SpeechPcmFormat.BytesPerSecond;
    public const int HeaderSize = 44;
    public const int MaxRecordingBytes = BytesPerSecond * DictationController.MaxRecordingSeconds;

    /// <summary>仅过滤空录音和全部为零的采样。输入只包含原始 PCM，不包括文件头。</summary>
    internal static bool HasSignal(ReadOnlySpan<byte> samples) => samples.ContainsAnyExcept((byte)0);

    /// <summary>保留 PCM16 负满幅，转为本地语音活动检测接受的归一化浮点采样。</summary>
    internal static float[] ToSamples(ReadOnlySpan<byte> pcm)
    {
        if (pcm.Length % sizeof(short) != 0) throw new InvalidDataException("PCM16");
        var floats = new float[pcm.Length / sizeof(short)];
        for (var i = 0; i < floats.Length; i++)
            floats[i] = BinaryPrimitives.ReadInt16LittleEndian(pcm[(i * sizeof(short))..]) / 32768f;
        return floats;
    }

    /// <summary>写入恰好容纳指定字节数的 WAV 头。调用方负责随后提供相同长度的完整采样。</summary>
    public static void WriteWaveHeader(Stream destination, int bytes)
    {
        if (bytes <= 0 || bytes % sizeof(short) != 0) throw new InvalidDataException("PCM16");
        using var writer = new BinaryWriter(destination, System.Text.Encoding.ASCII, leaveOpen: true);
        writer.Write("RIFF"u8);
        writer.Write(bytes + 36);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(SampleRate);
        writer.Write(BytesPerSecond);
        writer.Write((short)sizeof(short));
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(bytes);
    }

    /// <summary>录音结束前不将数据提交给在线服务。可选的本地转发流用于双语实时预览。</summary>
    internal static async Task RecordAsync(Stream pcm, MemoryStream recording, Stream? forward, CancellationToken token)
    {
        var buffer = new byte[SpeechPcmFormat.StreamingFrameSamples * sizeof(short)];
        var length = 0;
        while (true)
        {
            var count = await pcm.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) break;
            if ((length += count) > MaxRecordingBytes)
                throw new InvalidDataException("录音超过上限。");
            recording.Write(buffer, 0, count);
            if (forward is not null)
                await forward.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
        }
        if (length % sizeof(short) != 0) throw new InvalidDataException("PCM16");
    }
}
