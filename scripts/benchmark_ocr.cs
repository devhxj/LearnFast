#!/usr/bin/env dotnet
#:property PublishAot=false
#:project ../src/LearnFast.Infrastructure/LearnFast.Infrastructure.csproj
#:include benchmarks/RecognitionScore.cs
using System.Diagnostics;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Ingest;

// 每张图交给解压包的独立读取进程。耗时含启动、模型加载和页图落盘，不与 G5 热运行预算混用。
if (args.Length is < 2 or > 4)
{
    Console.Error.WriteLine("benchmark_ocr <LearnFast> <image and reference folder> [fast|document|photo] [tiny|small|medium]");
    return 2;
}
var mode = args.Length > 2 ? args[2] : LearnFastDomainConstants.OcrModes.Fast;
var model = args.Length > 3 ? args[3] : OcrEngineProfile.Small;
if (mode is not (LearnFastDomainConstants.OcrModes.Fast or LearnFastDomainConstants.OcrModes.Document or LearnFastDomainConstants.OcrModes.Photo)
    || !OcrEngineProfile.Models.Contains(model)) throw new ArgumentException("Unknown OCR mode or model.");
var worker = new IngestWorkerClient(Path.GetFullPath(args[0]));
var images = Directory.GetFiles(Path.GetFullPath(args[1])).Where(file =>
    SourceFileFormats.Matches(SourceFileFormats.Extension(file), LearnFastDomainConstants.SourceKinds.Image))
    .Order(StringComparer.Ordinal).ToArray();
if (images.Length == 0) throw new InvalidDataException("No supported images.");
var score = new RecognitionScore(characters: true);
var lines = 0;
var confidence = 0d;
var fallback = 0;
var pending = 0;
var engine = new OcrEngineProfile(model, false);
var json = IngestIpcJsonContext.Default;
foreach (var file in images)
{
    var reference = File.ReadAllText(Path.ChangeExtension(file, ".txt"));
    var temp = Directory.CreateTempSubdirectory("learnfast-ocr-");
    try
    {
        var payload = new IngestSourceJobPayload(file, LearnFastDomainConstants.SourceKinds.Image, temp.FullName, OcrMode: mode, Engine: engine);
        var request = new IngestWorkerRequest("ocr", "ingest_source", JsonSerializer.Serialize(payload, json.IngestSourceJobPayload));
        var watch = Stopwatch.StartNew();
        var job = await worker.RunSingleJobAsync(request, TimeSpan.FromMinutes(2));
        watch.Stop();
        if (!job.Succeeded) throw new InvalidDataException($"Image import failed at image {pending + 1}.");
        var message = job.Responses.Single(r => r.Kind == "result").Message!;
        var page = JsonSerializer.Deserialize(message, json.IngestSourceJobResult)!.Pages.Single();
        if (page.Status is not (LearnFastDomainConstants.SourcePageStatuses.PendingCheck or LearnFastDomainConstants.SourcePageStatuses.PendingOcr)
            || page.PageNumber != 1 || page.Recognition?.Engine != engine || !File.Exists(Path.Combine(temp.FullName, "page-0001.png")))
            throw new InvalidDataException("Unexpected image review state.");
        pending++;
        if (page.Recognition.UsedFallback) fallback++;
        foreach (var line in page.Lines)
        {
            if (!double.IsFinite(line.Confidence) || line.Confidence is < 0 or > 1) throw new InvalidDataException("Invalid confidence.");
            lines++;
            confidence += line.Confidence;
        }
        // 只评估识别文字，表格的结构标记不属于参考文本。保留实际阅读顺序，串栏也计错。
        var actual = string.Join('\n', page.Lines.Select(line => line.IsTable ? line.OriginalText : line.Text));
        score.Add(reference, actual, watch.ElapsedMilliseconds);
    }
    finally { temp.Delete(true); }
}
Console.WriteLine(FormattableString.Invariant(
    $"[V6] {mode} {model} pending={pending}/{images.Length} fallback={fallback} lines={lines} mean_confidence={confidence / Math.Max(lines, 1):F3} {score}"));
return 0;
