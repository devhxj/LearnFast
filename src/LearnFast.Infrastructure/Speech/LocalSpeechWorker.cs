using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Retrieval;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Speech;

/// <summary>只执行安装目录内的语音进程。模型目录无执行权限，正文与原始 PCM 均由宿主写入标准输入。</summary>
public sealed partial class LocalSpeechWorker(Func<string?> ttsDirectory, string? dataDirectory = null) : ILocalTtsBackend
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
            bool Has(string name) => LocalFile.IsRegular(Path.Combine(dir, name));
            return Has("tokens.txt") && model switch
            {
                Streaming => new[] { "encoder", "decoder", "joiner" }.All(part => Has($"{part}-epoch-99-avg-1.int8.onnx")),
                Offline => Has("model.int8.onnx"),
                Kokoro => Has("model.int8.onnx") && Has("voices.bin") && NarrationProtocol.Lexicons.All(Has),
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
        string file, string model, string language, IVoiceActivityDetector detector, CancellationToken ct)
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
        using var decoder = OperatingSystem.IsLinux()
            ? LinuxMediaDecoder.Start(SourceFileFormats.Extension(path)) : Start("decode", path);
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
            using var worker = new Recognition(model, language);
            var segments = new List<SpeechTranscriptSegment>();
            await foreach (var segment in worker.Run(samples, ct, detector: detector).ConfigureAwait(false))
                segments.Add(segment);
            return segments;
        }
    }

    /// <summary>单次输入专用的识别进程。串行消费预览和确认的枚举器持有它，退出枚举时一并释放。</summary>
    internal sealed class Recognition(string model, string? language) : IDisposable
    {
        private Process? _process;
        private bool _considered;

        private Process Launch() => Start(language is null ? "listen" : "transcribe", model, language ?? "auto");

        /// <summary>仅收到真实预览后考虑提前加载。进程等在输入管道，录音结束并完成静音检测后才发送数据。</summary>
        public void Preload()
        {
            if (_considered || _process is not null) return;
            _considered = true;
            var memory = GC.GetGCMemoryInfo();
            if (!SpeechInferenceBudget.CanPreload(Environment.ProcessorCount, memory.TotalAvailableMemoryBytes,
                memory.HighMemoryLoadThresholdBytes, memory.MemoryLoadBytes)) return;
            try { _process = Launch(); }
            catch (Exception error) when (error is IOException or Win32Exception or UnauthorizedAccessException)
            {
                // 预加载是可选优化。保留完整采集，松键后再按正常路径启动并处理失败或回退。
            }
        }

        public IAsyncEnumerable<SpeechTranscriptSegment> Run(Stream pcm, CancellationToken ct,
            MemoryStream? recording = null, IVoiceActivityDetector? detector = null)
        {
            ct.ThrowIfCancellationRequested();
            return Recognize(_process ??= Launch(), pcm, ct, recording, detector);
        }

        public void Dispose()
        {
            // 取消、检测到无人声或用户中途关闭窗口时，预加载进程可能一直在等首个采样。
            if (_process is not { } process) return;
            _process = null;
            try { Stop(process); }
            finally { process.Dispose(); }
        }
    }

    private static async IAsyncEnumerable<SpeechTranscriptSegment> Recognize(
        Process process, Stream pcm, [EnumeratorCancellation] CancellationToken ct,
        MemoryStream? recording, IVoiceActivityDetector? detector)
    {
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
                    yield return new(text, parts[0] == "1", long.Parse(parts[1], CultureInfo.InvariantCulture) / (double)Pcm16Mono.SampleRate,
                        long.Parse(parts[2], CultureInfo.InvariantCulture) / (double)Pcm16Mono.SampleRate);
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
            try
            {
                var pipe = process.StandardInput.BaseStream;
                if (detector is not null)
                    await TranscriptionAudio.CopyAsync(pcm, pipe, detector, cancel.Token).ConfigureAwait(false);
                else if (recording is not null)
                    await Pcm16Mono.RecordAsync(pcm, recording, pipe, cancel.Token).ConfigureAwait(false);
                else
                    await pcm.CopyToAsync(pipe, LearnFast.Contracts.App.SpeechPcmFormat.StreamingFrameSamples * sizeof(short), cancel.Token).ConfigureAwait(false);
            }
            finally { process.StandardInput.Close(); }
        }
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
