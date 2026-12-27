using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using SherpaOnnx;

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
        case "speak": Speak(); break;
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
    string previous = "";
    while (true)
    {
        var samples = ReadSamples(1600);
        var eof = samples.Length == 0;
        end += samples.Length;
        // Zipformer 需要右上下文，松键后补约 0.6 秒静音再取最终结果。
        stream.AcceptWaveform(16000, eof ? new float[9600] : samples);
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

void Transcribe()
{
    var config = new OfflineRecognizerConfig();
    config.ModelConfig.SenseVoice.Model = Model("model.int8.onnx");
    config.ModelConfig.SenseVoice.Language = args[2];
    config.ModelConfig.SenseVoice.UseInverseTextNormalization = 1;
    config.ModelConfig.Tokens = Model("tokens.txt");
    using var recognizer = new OfflineRecognizer(config);
    long offset = 0;
    // 限制每次解码的音频长度，长录音占用与时长无关。
    while (ReadSamples(16000 * 25) is { Length: > 0 } samples)
    {
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(16000, samples);
        recognizer.Decode(stream);
        Emit(stream.Result.Text, true, offset, offset + samples.Length);
        offset += samples.Length;
    }
}

void Speak()
{
    var config = new OfflineTtsConfig();
    config.Model.Kokoro.Model = Model("model.int8.onnx");
    config.Model.Kokoro.Voices = Model("voices.bin");
    config.Model.Kokoro.Tokens = Model("tokens.txt");
    config.Model.Kokoro.DataDir = Model("espeak-ng-data");
    config.Model.Kokoro.Lexicon = string.Join(",", Directory.GetFiles(root, "lexicon-*.txt").Order(StringComparer.Ordinal));
    using var tts = new OfflineTts(config);
    using var reader = new StreamReader(input, Encoding.UTF8);
    var speed = float.Parse(args[2], CultureInfo.InvariantCulture);
    var speaker = int.TryParse(args[3], out var id) ? id : 0;
    if (speaker < 0 || speaker >= tts.NumSpeakers) throw new InvalidDataException();
    var audio = tts.Generate(reader.ReadToEnd(), speed, speaker);
    try { WriteAudio(audio); }
    finally { audio.Dispose(); }
}

void WriteAudio(OfflineTtsGeneratedAudio audio)
{
    if (audio.NumSamples == 0) throw new InvalidDataException();
    using var wav = new BinaryWriter(output);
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
