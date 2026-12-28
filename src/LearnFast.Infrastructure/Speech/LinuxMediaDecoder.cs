using System.Diagnostics;
using System.Globalization;
using LearnFast.Core.Abstractions;

namespace LearnFast.Infrastructure.Speech;

/// <summary>本地转写与原声片段共用同一 FFmpeg 输入边界。进程只接收匿名管道，不能借媒体播放列表打开文件或网络地址。</summary>
internal static class LinuxMediaDecoder
{
    private const string Executable = "/usr/bin/ffmpeg";
    private const int Rate = Pcm16Mono.SampleRate;
    private const int BytesPerSecond = Pcm16Mono.BytesPerSecond;
    public static bool Available => OperatingSystem.IsLinux() && File.Exists(Executable);

    public static Process Start(string extension, SourceAudioClip? clip = null)
    {
        // QuickTime 系容器可能把 moov 索引放在音轨之后。只为这类容器启用匿名临时缓存，
        // 允许解复用器读到末尾再回看。媒体本身仍无权访问 file 或网络协议。
        var seekable = extension is "mp4" or "m4a" or "mov";
        var info = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-nostdin", "-v", "error", "-protocol_whitelist", seekable ? "pipe,cache" : "pipe" }
        };
        if (seekable)
        {
            info.ArgumentList.Add("-read_ahead_limit");
            info.ArgumentList.Add("-1");
        }
        info.ArgumentList.Add("-i");
        info.ArgumentList.Add(seekable ? "cache:pipe:0" : "pipe:0");
        if (clip is not null)
        {
            // pipe 不可随机定位。把 -ss 放在输入之后，由解码器丢弃起点之前的采样。
            var duration = Math.Min(clip.EndSeconds - clip.StartSeconds, SourceAudioClip.MaxDurationSeconds);
            info.ArgumentList.Add("-ss");
            info.ArgumentList.Add(clip.StartSeconds.ToString("0.######", CultureInfo.InvariantCulture));
            info.ArgumentList.Add("-t");
            info.ArgumentList.Add(duration.ToString("0.######", CultureInfo.InvariantCulture));
        }
        foreach (var arg in new[] { "-map", "0:a:0", "-ac", "1", "-ar", Rate.ToString(CultureInfo.InvariantCulture), "-f", "s16le", "pipe:1" })
            info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new IOException("FFmpeg");
        process.BeginErrorReadLine();
        return process;
    }

    /// <summary>输出大小设独立上限，成功后补齐可定位的 WAV 文件头，播放器不接触原媒体或课程目录。</summary>
    public static async Task<byte[]> DecodeClipAsync(Stream media, string extension, SourceAudioClip clip, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        var ct = timeout.Token;
        using var process = Start(extension, clip);
        void Stop()
        {
            try { if (!process.HasExited) process.Kill(); }
            catch (InvalidOperationException) { /* 解码器可能恰好完成。 */ }
        }
        using var registration = ct.Register(Stop);
        var input = FeedAsync();
        try
        {
            const int headerSize = Pcm16Mono.HeaderSize;
            const int maxBytes = SourceAudioClip.MaxDurationSeconds * BytesPerSecond;
            var bytes = new byte[headerSize + maxBytes + 1];
            var count = await process.StandardOutput.BaseStream.ReadAtLeastAsync(bytes.AsMemory(headerSize), maxBytes + 1,
                throwOnEndOfStream: false, cancellationToken: ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (count <= 0 || count > maxBytes || count % sizeof(short) != 0) throw new InvalidDataException("PCM");
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidDataException("FFmpeg");
            using var destination = new MemoryStream(bytes);
            Pcm16Mono.WriteWaveHeader(destination, count);
            return bytes[..(count + headerSize)];
        }
        finally
        {
            Stop();
            try { await input.ConfigureAwait(false); }
            catch (IOException) { /* 截取短片段后 FFmpeg 会主动关闭管道，成功与否由退出码和实际输出共同确定。 */ }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            token.ThrowIfCancellationRequested();
        }

        async Task FeedAsync()
        {
            try { await media.CopyToAsync(process.StandardInput.BaseStream, ct).ConfigureAwait(false); }
            finally { process.StandardInput.Close(); }
        }
    }
}
