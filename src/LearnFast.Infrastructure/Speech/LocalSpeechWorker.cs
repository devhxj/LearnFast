using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Retrieval;

namespace LearnFast.Infrastructure.Speech;

/// <summary>只执行安装目录内的语音进程。模型目录无执行权限，正文与原始 PCM 均由宿主写入标准输入。</summary>
public sealed class LocalSpeechWorker(Func<string?> ttsDirectory, string? dataDirectory = null) : ILocalTtsBackend
{
    internal const string Streaming = "sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20";
    internal const string Offline = "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17";
    internal const string Kokoro = "sherpa-onnx-kokoro-int8-multi-lang-v1_1";
    private static string Executable => Path.Combine(AppContext.BaseDirectory, "speech", OperatingSystem.IsLinux() ? "LearnFast.SpeechWorker" : "LearnFast.SpeechWorker.exe");
    internal static bool Installed => File.Exists(Executable)
        && File.Exists(Path.Combine(AppContext.BaseDirectory, "speech", OperatingSystem.IsLinux() ? "libsherpa-onnx-c-api.so" : "sherpa-onnx-c-api.dll"))
        && File.Exists(Path.Combine(AppContext.BaseDirectory, "speech", OperatingSystem.IsLinux() ? "libonnxruntime.so" : "onnxruntime.dll"));

    internal static string? Locate(string? configured, string model, string? data) =>
        LocalModelLocator.ResolveModelDirectory(configured, model, dir =>
        {
            bool Has(string name) => File.Exists(Path.Combine(dir, name));
            return Has("tokens.txt") && model switch
            {
                Streaming => new[] { "encoder", "decoder", "joiner" }.All(part => Has($"{part}-epoch-99-avg-1.int8.onnx")),
                Offline => Has("model.int8.onnx"),
                Kokoro => Has("model.int8.onnx") && Has("voices.bin") && Directory.Exists(Path.Combine(dir, "espeak-ng-data")),
                _ => false
            };
        }, data);

    public bool IsReady => Installed && Locate(ttsDirectory(), Kokoro, dataDirectory) is not null;

    public async Task<byte[]> SynthesizeWavAsync(string text, string voice, double speed, CancellationToken cancellationToken = default)
    {
        var model = Locate(ttsDirectory(), Kokoro, dataDirectory);
        if (model is null || !Installed) throw new TtsUnavailableException("missing_local_tts_model", "Kokoro");
        using var process = Start("speak", model, speed.ToString(CultureInfo.InvariantCulture), voice);
        using var registration = cancellationToken.Register(() => Stop(process));
        try
        {
            await process.StandardInput.BaseStream.WriteAsync(Encoding.UTF8.GetBytes(text), cancellationToken).ConfigureAwait(false);
            process.StandardInput.Close();
            using var output = new MemoryStream();
            await process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0 || output.Length <= 44) throw new InvalidDataException("Kokoro");
            return output.ToArray();
        }
        finally { Stop(process); }
    }

    /// <summary>压缩音视频由另一个 worker 调用系统解码器。管道自然施加背压，长录像不需要临时 WAV。</summary>
    internal static async Task<IReadOnlyList<SpeechTranscriptSegment>> RecognizeFileAsync(
        string file, string model, string language, CancellationToken ct)
    {
        if (Path.GetExtension(file).Equals(".wav", StringComparison.OrdinalIgnoreCase))
        {
            await using var wav = File.OpenRead(file);
            await using var samples = WavePcmReader.Open(wav);
            return await CollectAsync(samples).ConfigureAwait(false);
        }

        var path = Path.GetFullPath(file);
        if (path.StartsWith(@"\\", StringComparison.Ordinal) || !File.Exists(path))
            throw new InvalidDataException("Media");
        using var decoder = OperatingSystem.IsLinux() ? StartFfmpeg() : Start("decode", path);
        using var registration = ct.Register(() => Stop(decoder));
        try
        {
            var input = FeedAsync();
            IReadOnlyList<SpeechTranscriptSegment> result;
            try { result = await CollectAsync(decoder.StandardOutput.BaseStream).ConfigureAwait(false); }
            catch
            {
                // 识别中断时先终止解码器再回收写端，不让管道关闭异常覆盖原始识别错误。
                Stop(decoder);
                try { await input.ConfigureAwait(false); }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { }
                ct.ThrowIfCancellationRequested();
                throw;
            }
            await input.ConfigureAwait(false);
            await decoder.WaitForExitAsync(ct).ConfigureAwait(false);
            if (decoder.ExitCode != 0) throw new InvalidDataException(decoder.StartInfo.FileName);
            return result;
        }
        finally { Stop(decoder); }

        async Task FeedAsync()
        {
            try
            {
                if (OperatingSystem.IsLinux())
                {
                    await using var fileStream = File.OpenRead(path);
                    await fileStream.CopyToAsync(decoder.StandardInput.BaseStream, ct).ConfigureAwait(false);
                }
            }
            finally { decoder.StandardInput.Close(); }
        }

        async Task<IReadOnlyList<SpeechTranscriptSegment>> CollectAsync(Stream samples)
        {
            var segments = new List<SpeechTranscriptSegment>();
            await foreach (var segment in Recognize(samples, model, language, ct).ConfigureAwait(false))
                segments.Add(segment);
            return segments;
        }
    }

    internal static async IAsyncEnumerable<SpeechTranscriptSegment> Recognize(
        Stream pcm, string model, string? language, [EnumeratorCancellation] CancellationToken ct)
    {
        using var process = Start(language is null ? "listen" : "transcribe", model, language ?? "auto");
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var registration = cancel.Token.Register(() => Stop(process));
        var send = PumpAsync();
        try
        {
            while (await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false) is { } line)
            {
                var parts = line.Split(' ');
                if (parts.Length != 4 || parts[0] is not ("0" or "1")) throw new InvalidDataException("ASR");
                var text = Encoding.UTF8.GetString(Convert.FromBase64String(parts[3]));
                if (!string.IsNullOrWhiteSpace(text))
                    yield return new(text, parts[0] == "1", long.Parse(parts[1], CultureInfo.InvariantCulture) / 16000d,
                        long.Parse(parts[2], CultureInfo.InvariantCulture) / 16000d);
            }
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new InvalidDataException($"ASR ({process.ExitCode})");
            await send.ConfigureAwait(false);
        }
        finally
        {
            await cancel.CancelAsync().ConfigureAwait(false);
            try { await send.ConfigureAwait(false); }
            catch (Exception ex) when (ex is OperationCanceledException or IOException) { /* 子进程提前退出时，管道也会关闭。 */ }
        }

        async Task PumpAsync()
        {
            try { await pcm.CopyToAsync(process.StandardInput.BaseStream, 3200, cancel.Token).ConfigureAwait(false); }
            finally { process.StandardInput.Close(); }
        }
    }

    // FFmpeg 仅可从匿名管道读取，播放列表无法触发网络请求或打开其他本地文件。
    private static Process StartFfmpeg()
    {
        var info = new ProcessStartInfo("/usr/bin/ffmpeg")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "-nostdin", "-v", "error", "-protocol_whitelist", "pipe", "-i", "pipe:0",
                "-map", "0:a:0", "-ac", "1", "-ar", "16000", "-f", "s16le", "pipe:1" }
        };
        var process = Process.Start(info) ?? throw new IOException("FFmpeg");
        process.BeginErrorReadLine();
        return process;
    }

    private static Process Start(params string[] args)
    {
        var info = new ProcessStartInfo(Executable)
        {
            WorkingDirectory = Path.GetDirectoryName(Executable)!,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), UseShellExecute = false, CreateNoWindow = true
        };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        var process = Process.Start(info) ?? throw new IOException(nameof(LocalSpeechWorker));
        process.BeginErrorReadLine();
        return process;
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(); }
        catch (InvalidOperationException) { /* 检查与终止之间子进程自行退出。 */ }
    }
}
