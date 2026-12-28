using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using LearnFast.Contracts.App;
using LearnFast.Infrastructure.Speech;
using SherpaOnnx;
using static LearnFast.Contracts.App.SpeechPcmFormat;

// 运行目录与主进程分离，避免加载检索使用的另一版 onnxruntime。文字和音频仅走匿名管道。
if (args is ["--smoke-test"])
{
    var module = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsLinux() ? "libsherpa-onnx-c-api.so" : "sherpa-onnx-c-api.dll"));
    foreach (var symbol in new[] { "SherpaOnnxCreateOnlineRecognizer", "SherpaOnnxCreateOfflineRecognizer", "SherpaOnnxCreateOfflineTts" })
        NativeLibrary.GetExport(module, symbol);
    NativeLibrary.Free(module);
    return 0;
}
if (args is ["decode", var file]) return Media.DecodeToPipe(Path.GetFullPath(file)) < 0 ? 1 : 0;
if (args.Length < 2) return 2;
var root = Path.GetFullPath(args[1]);
string Model(string name) => Path.Combine(root, name);
using var input = Console.OpenStandardInput();
using var output = Console.OpenStandardOutput();
try
{
    switch (args[0])
    {
        case "listen": Listen(); break;
        case "transcribe": Transcribe(); break;
        case "speak": Speak(false); break;
        case NarrationProtocol.Command: Speak(true); break;
        default: return 2;
    }
    return 0;
}
catch (Exception error)
{
    // 异常消息可能含用户的课文或路径，不把它传给宿主日志。
    Console.Error.WriteLine(error.GetType().Name);
    return 1;
}

float[] ReadSamples(int samples)
{
    var buffer = new byte[samples * 2];
    var count = input.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false);
    if (count % 2 != 0) throw new InvalidDataException();
    var pcm = MemoryMarshal.Cast<byte, short>(buffer.AsSpan(0, count));
    var waveform = new float[pcm.Length];
    for (var i = 0; i < waveform.Length; i++) waveform[i] = pcm[i] / 32768f;
    return waveform;
}

// 时间戳以采样数传递。正文进行 Base64 编码以免换行影响边界。
void Emit(string text, bool final, long start, long end)
{
    var line = FormattableString.Invariant($"{(final ? 1 : 0)} {start} {end} {Convert.ToBase64String(Encoding.UTF8.GetBytes(text))}\n");
    output.Write(Encoding.ASCII.GetBytes(line));
    output.Flush();
}

void Listen()
{
    var config = new OnlineRecognizerConfig();
    config.ModelConfig.Transducer.Encoder = Model("encoder-epoch-99-avg-1.int8.onnx");
    config.ModelConfig.Transducer.Decoder = Model("decoder-epoch-99-avg-1.int8.onnx");
    config.ModelConfig.Transducer.Joiner = Model("joiner-epoch-99-avg-1.int8.onnx");
    config.ModelConfig.Tokens = Model("tokens.txt");
    config.EnableEndpoint = 1;
    using var recognizer = new OnlineRecognizer(config);
    using var stream = recognizer.CreateStream();
    long start = 0, end = 0;
    var peak = 0f;
    string previous = "";
    while (true)
    {
        var samples = ReadSamples(StreamingFrameSamples);
        var eof = samples.Length == 0;
        end += samples.Length;
        LevelPreview(samples, ref peak);
        // Zipformer 需要右上下文，松键后补约 0.6 秒静音再取最终结果。
        stream.AcceptWaveform(SampleRate, eof ? new float[6 * StreamingFrameSamples] : samples);
        if (eof) stream.InputFinished();
        while (recognizer.IsReady(stream)) recognizer.Decode(stream);
        var text = recognizer.GetResult(stream).Text;
        var final = eof || recognizer.IsEndpoint(stream);
        if (final || previous != text) Emit(text, final, start, end);
        if (eof) break;
        previous = text;
        if (final)
        {
            recognizer.Reset(stream);
            previous = "";
            start = end;
        }
    }
}

// Zipformer 容易漏掉低电平输入。每次录音按已收到的峰值把小声段最多提高约 36 dB，
// 目标为半幅（约 -6 dBFS）。峰值只增不减，停顿时不会反复放大底噪。
// 只改流式模型自己的浮点缓冲，宿主留给 SenseVoice 的 PCM 和导入的原件始终不变。
static void LevelPreview(Span<float> samples, ref float peak)
{
    const float target = 0.5f;
    const float maximumGain = 64f;
    if (peak >= target) return;
    foreach (var value in samples) peak = Math.Max(peak, Math.Abs(value));
    if (peak is 0 or >= target) return;
    var gain = Math.Min(maximumGain, target / peak);
    for (var i = 0; i < samples.Length; i++) samples[i] *= gain;
}

void Transcribe()
{
    var config = new OfflineRecognizerConfig();
    config.ModelConfig.NumThreads = SpeechInferenceBudget.OfflineThreads(Environment.ProcessorCount);
    config.ModelConfig.SenseVoice.Model = Model("model.int8.onnx");
    config.ModelConfig.SenseVoice.Language = args[2];
    config.ModelConfig.SenseVoice.UseInverseTextNormalization = 1;
    config.ModelConfig.Tokens = Model("tokens.txt");
    using var recognizer = new OfflineRecognizer(config);
    long offset = 0;
    // 限制每次解码的音频长度，长录音占用与时长无关。
    while (ReadSamples(TranscriptionBlockSamples) is { Length: > 0 } samples)
    {
        var start = offset;
        offset += samples.Length;
        // SenseVoice 可能为全零输入生成文字。只跳过数字静音，微弱信号仍送入模型。
        // 时间按原始采样数递进，否则后续转写引用会指到被跳过的空白处。
        if (!samples.AsSpan().ContainsAnyExcept(0f)) continue;
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(SampleRate, samples);
        recognizer.Decode(stream);
        Emit(stream.Result.Text, true, start, offset);
    }
}

void Speak(bool sequence)
{
    var config = new OfflineTtsConfig();
    config.Model.NumThreads = SpeechInferenceBudget.OfflineThreads(Environment.ProcessorCount);
    config.Model.Kokoro.Model = Model("model.int8.onnx");
    config.Model.Kokoro.Voices = Model("voices.bin");
    config.Model.Kokoro.Tokens = Model("tokens.txt");
    // sherpa-onnx 2.x 直接使用随模型提供的中英词典，已忽略旧的 Kokoro.DataDir。
    config.Model.Kokoro.Lexicon = string.Join(",", NarrationProtocol.Lexicons.Select(Model));
    using var tts = new OfflineTts(config);
    using var reader = new StreamReader(input, Encoding.UTF8);
    // 避免每个 16 位采样都向进程管道发起一次写入。每段末尾的 BinaryWriter 会刷新缓冲。
    using var buffered = new BufferedStream(output);
    var speed = float.Parse(args[2], CultureInfo.InvariantCulture);
    var speaker = int.TryParse(args[3], out var id) ? id : 0;
    if (speaker < 0 || speaker >= tts.NumSpeakers) throw new InvalidDataException();
    if (!sequence)
    {
        Generate(reader.ReadToEnd());
        return;
    }

    // 同一模型串行处理多句。管道只在播放端需要下一句时才收到请求，正文可以含换行。
    while (reader.ReadLine() is { } line) Generate(Encoding.UTF8.GetString(Convert.FromBase64String(line)));

    void Generate(string text)
    {
        var audio = tts.Generate(text, speed, speaker);
        try { WriteAudio(audio, buffered); }
        finally { audio.Dispose(); }
    }
}

static void WriteAudio(OfflineTtsGeneratedAudio audio, Stream output)
{
    if (audio.NumSamples <= 0 || audio.NumSamples > (NarrationProtocol.MaxSegmentBytes - 44) / sizeof(short))
        throw new InvalidDataException();
    using var wav = new BinaryWriter(output, Encoding.UTF8, leaveOpen: true);
    wav.Write("RIFF"u8);
    wav.Write(36 + audio.NumSamples * 2);
    wav.Write("WAVEfmt "u8);
    wav.Write(16);
    wav.Write((short)1);
    wav.Write((short)1);
    wav.Write(audio.SampleRate);
    wav.Write(audio.SampleRate * 2);
    wav.Write((short)2);
    wav.Write((short)16);
    wav.Write("data"u8);
    wav.Write(audio.NumSamples * 2);
    foreach (var sample in audio.Samples) wav.Write((short)(Math.Clamp(sample, -1f, 1f) * short.MaxValue));
}
