#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../src/LearnFast.Infrastructure/LearnFast.Infrastructure.csproj
#:include benchmarks/RecognitionScore.cs
using System.Diagnostics;
using System.Globalization;
using LearnFast.Contracts.App;
using LearnFast.Infrastructure.Retrieval;
using LearnFast.Infrastructure.Speech;

// 用本地 FLEURS 测试集评估两种口述模式和文件转写。语音进程与依赖放在基准程序旁的 speech/，
// 权重来自工作目录的 models/。只打印汇总值，不留存识别结果，不录音、不联网。
var options = args.Skip(1).Where(value => value.StartsWith("--", StringComparison.Ordinal)).ToArray();
var numbers = args.Skip(1).Where(value => !value.StartsWith("--", StringComparison.Ordinal)).ToArray();
var locals = new[] { ("cmn_hans_cn", true), ("en_us", false) };
var languages = options.Where(value => value.StartsWith("--language=", StringComparison.Ordinal))
    .Select(value => value["--language=".Length..]).ToArray();
if (args.Length == 0 || numbers.Length > 1 || languages.Length > 1 ||
    options.Any(value => value != "--paced" && !value.StartsWith("--language=", StringComparison.Ordinal)) ||
    languages.Any(lang => !locals.Any(item => item.Item1 == lang)))
{
    Console.Error.WriteLine("benchmark_speech <FLEURS directory> [sentences] [--paced] [--language=cmn_hans_cn|en_us]");
    return 2;
}
var paced = options.Contains("--paced");
var count = numbers.Length == 0 ? 50 : int.Parse(numbers[0], CultureInfo.InvariantCulture);
ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
var profile = SherpaOnnxRuntimeProbe.Probe(new(), Environment.CurrentDirectory);
if (!profile.IsReady || profile.ConfirmationDirectory is null) throw new InvalidDataException("Requires Zipformer and SenseVoice.");
using var fast = new HybridSpeechRecognizer(() => new() { ConfirmAutoDictation = false }, dataDirectory: Environment.CurrentDirectory);
using var recognizer = new HybridSpeechRecognizer(() => new(), dataDirectory: Environment.CurrentDirectory);
using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(60));
var ct = timeout.Token;
var hasVad = LocalModelLocator.ResolveSileroVadModelPath(null, Environment.CurrentDirectory) is not null;
if (!paced)
{
    // 空白与底噪分别测量。只用合成的控制信号，避免依赖物理采集设备。
    foreach (var noise in new[] { "silence", "dc", "hum", "white", "hiss", "mixed" })
    {
        using var input = new MemoryStream();
        using var writer = new BinaryWriter(input);
        var rng = new Random(42);
        for (var i = 0; i < 5 * SpeechPcmFormat.SampleRate; i++)
        {
            var hum = 80 * Math.Sin(2 * Math.PI * 60 * i / SpeechPcmFormat.SampleRate);
            var white = rng.Next(-20, 21);
            writer.Write((short)(noise switch
            {
                "dc" => 1, "hum" => hum, "white" => white, "hiss" => 10 * white, "mixed" => hum + white, _ => 0
            }));
        }
        input.Position = 0;
        var messages = await recognizer.StreamAsync(input, cancellationToken: ct).CountAsync(ct);
        Console.WriteLine($"[V15] 5s {noise} vad={hasVad} messages={messages}");
        if ((noise == "silence" || hasVad) && messages != 0) throw new InvalidDataException($"Unexpected speech on {noise}.");
    }
}

foreach (var (locale, characters) in locals)
{
    if (languages.Length == 1 && locale != languages[0]) continue;
    var folder = Path.Combine(args[0], locale);
    var examples = File.ReadLines(Path.Combine(folder, "test.tsv")).Select(row => row.Split('\t'))
        .DistinctBy(columns => columns[0]).Take(count).ToArray();
    if (examples.Length != count) throw new InvalidDataException("Not enough distinct sentences.");
    var streamed = new RecognitionScore(characters);
    var confirmed = new RecognitionScore(characters);
    var transcribed = new RecognitionScore(characters);
    var partials = new List<long>();
    var finalDelays = new List<long>();
    double seconds = 0;
    foreach (var row in examples)
    {
        // 上游 TSV 的列依次为句子编号、文件名、原文、规范化文本、分词、采样数和说话者性别。
        if (row.Length != 7 || !row[1].EndsWith(".wav", StringComparison.Ordinal)
            || !ulong.TryParse(row[1].AsSpan(0, row[1].Length - 4), NumberStyles.None, CultureInfo.InvariantCulture, out _))
            throw new InvalidDataException("Unexpected FLEURS metadata.");
        var file = Path.Combine(folder, "test", row[1]);
        var expected = row[3];
        using var wave = File.OpenRead(file);
        var duration = WavePcmReader.DurationSeconds(wave) ?? throw new InvalidDataException("WAVE format");
        if (Math.Abs(duration * Pcm16Mono.SampleRate - int.Parse(row[5], CultureInfo.InvariantCulture)) > 0.5)
            throw new InvalidDataException("WAVE duration");
        seconds += duration;
        if (!paced) await DictateAsync(fast, streamed, false);
        await DictateAsync(recognizer, confirmed, true);
        if (paced) continue;

        var timer = Stopwatch.StartNew();
        var result = await recognizer.TranscribeAsync(file, cancellationToken: ct);
        transcribed.Add(expected, string.Join(' ', result.Select(s => s.Text)), timer.ElapsedMilliseconds);

        async Task DictateAsync(HybridSpeechRecognizer engine, RecognitionScore score, bool measurePreview)
        {
            wave.Position = 0;
            using var pcm = WavePcmReader.Open(wave);
            var transcript = new DictationTranscript();
            long? first = null;
            // 默认尽快送入样本。--paced 模拟每 100 ms 收到一帧，计时都包含模型加载。
            var elapsed = Stopwatch.StartNew();
            using var replay = paced ? new PacedAudio(pcm, elapsed) : null;
            await foreach (var segment in engine.StreamAsync(replay ?? pcm, cancellationToken: ct))
            {
                if (!segment.IsFinal) first ??= elapsed.ElapsedMilliseconds;
                transcript.Update(segment);
            }
            if (measurePreview && first.HasValue) partials.Add(first.Value);
            if (replay is not null && transcript.Text.Length != 0)
                finalDelays.Add(elapsed.ElapsedMilliseconds - replay.FinishMs);
            score.Add(expected, transcript.Text, elapsed.ElapsedMilliseconds);
        }
    }
    Console.WriteLine(FormattableString.Invariant(
        $"[V15] {locale} n={count} audio={seconds:F2}s paced={paced} partial={partials.Count} first_partial_median={Median(partials)}ms"));
    if (!paced) Console.WriteLine($"[V15] Speed (Zipformer) {streamed}");
    Console.WriteLine($"[V15] Accuracy (auto) {confirmed}");
    if (paced) Console.WriteLine($"[V15] End of input to final median={Median(finalDelays)}ms");
    else Console.WriteLine($"[V15] File (SenseVoice) {transcribed}");
}
return 0;

static double Median(List<long> values)
{
    values.Sort();
    return values.Count == 0 ? -1 : (values[(values.Count - 1) / 2] + values[values.Count / 2]) / 2d;
}

/// <summary>按累计采样数模拟输入。延迟包括样本开头的停顿，不包括物理设备和界面。</summary>
sealed class PacedAudio(Stream input, Stopwatch elapsed) : Stream
{
    private long _sent;
    public long FinishMs { get; private set; }
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var frame = buffer[..Math.Min(buffer.Length, SpeechPcmFormat.StreamingFrameSamples * sizeof(short))];
        var read = await input.ReadAsync(frame, cancellationToken);
        _sent += read;
        var remaining = TimeSpan.FromSeconds(_sent / (double)SpeechPcmFormat.BytesPerSecond) - elapsed.Elapsed;
        if (remaining > TimeSpan.Zero) await Task.Delay(remaining, cancellationToken);
        if (read == 0) FinishMs = elapsed.ElapsedMilliseconds;
        return read;
    }
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Flush() { }
}
