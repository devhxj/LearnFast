namespace LearnFast.Infrastructure.Speech;

/// <summary>录音和解码片段共用的 16 kHz 单声道 PCM16 边界。短录音可以在内存中补齐 WAV 文件头后提交。</summary>
internal static class Pcm16Mono
{
    public const int SampleRate = 16_000;
    public const int BytesPerSecond = SampleRate * sizeof(short);
    public const int HeaderSize = 44;
    public const int MaxRecordingBytes = BytesPerSecond * DictationController.MaxRecordingSeconds;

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
    public static async Task RecordAsync(Stream pcm, MemoryStream recording, Stream? forward, CancellationToken token)
    {
        var buffer = new byte[BytesPerSecond / 10];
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
