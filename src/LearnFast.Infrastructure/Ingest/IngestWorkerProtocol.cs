using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>父子进程 stdio JSON-Lines 请求帧（<c>--ingest-worker</c>）。</summary>
public sealed record IngestWorkerRequest(string JobId, string Kind, string? Payload = null);

/// <summary>父子进程 stdio JSON-Lines 响应帧。</summary>
public sealed record IngestWorkerResponse(string JobId, string Kind, int CurrentPage = 0, int TotalPages = 0, string? Message = null);

/// <summary><c>ingest_source</c> 内部请求载荷。</summary>
public sealed record IngestSourceJobPayload(
    string SourceFilePath,
    string SourceKind,
    string StagingDir,
    double PdfDpi = 150.0,
    bool EnableOcr = true,
    bool RenderPdfImages = true);

/// <summary><c>ingest_source</c> 内部结果载荷：仅返回暂存目录内相对文件名，主进程核验后再移入课程包。</summary>
public sealed record IngestSourceJobResult(IReadOnlyList<SourcePagePayload> Pages);

/// <summary><c>ocr_region</c> 内部请求载荷。</summary>
public sealed record OcrRegionJobPayload(string ImageFilePath, double[]? NormalizedBox = null);

/// <summary><c>ocr_region</c> 内部结果载荷。</summary>
public sealed record OcrRegionJobResult(IReadOnlyList<OcrLinePayload> Lines);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    PropertyNameCaseInsensitive = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(IngestWorkerRequest))]
[JsonSerializable(typeof(IngestWorkerResponse))]
[JsonSerializable(typeof(IngestSourceJobPayload))]
[JsonSerializable(typeof(IngestSourceJobResult))]
[JsonSerializable(typeof(OcrRegionJobPayload))]
[JsonSerializable(typeof(OcrRegionJobResult))]
[JsonSerializable(typeof(SourcePagePayload))]
[JsonSerializable(typeof(OcrLinePayload))]
public sealed partial class IngestIpcJsonContext : JsonSerializerContext
{
}

/// <summary>
/// <c>--ingest-worker</c> 子进程服务端入口，仅读写 UTF-8 无 BOM 的 stdin/stdout JSON-Lines。
/// </summary>
/// <remarks>
/// 单写者边界：子进程只负责解析与 OCR，并把页图写入主进程分配的暂存目录 <c>StagingDir</c>，
/// 绝不直接写入 <c>course.json</c>、<c>source.json</c> 或 <c>index.sqlite</c>。
/// </remarks>
public static class IngestWorkerHost
{
    /// <summary>可替换的跨平台 PDF 读取器（默认通过 PDFium 同时支持 Windows <c>pdfium.dll</c> 与 Android <c>libpdfium.so</c>）。</summary>
    public static IPdfDocumentReader PdfReader { get; set; } = new PdfiumDocumentReaderAdapter();

    public static int Run(TextReader input, TextWriter output) =>
        Run(input, output, sharedOcrQueue: null);

    internal static int Run(TextReader input, TextWriter output, OcrEngineQueue? sharedOcrQueue)
    {
        // 中文 Windows 下默认控制台代码页为 CP936/GBK；若调用方直接传入 Console.In/Out，切换至无 BOM UTF-8 流，
        // 避免中文路径与识别结果经子进程管道出现乱码，同时不影响单元测试传入的 StringReader/StringWriter。
        StreamReader? utf8In = null;
        StreamWriter? utf8Out = null;
        var effectiveIn = input;
        var effectiveOut = output;
        if (ReferenceEquals(input, Console.In) && ReferenceEquals(output, Console.Out))
        {
            var utf8 = new UTF8Encoding(false);
            utf8In = new StreamReader(Console.OpenStandardInput(), utf8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            utf8Out = new StreamWriter(Console.OpenStandardOutput(), utf8, bufferSize: 4096, leaveOpen: true) { AutoFlush = true };
            effectiveIn = utf8In;
            effectiveOut = utf8Out;
        }

        OcrEngineQueue? ownedOcr = sharedOcrQueue is null ? new OcrEngineQueue() : null;
        var ocrQueue = sharedOcrQueue ?? ownedOcr!;
        try
        {
            while (effectiveIn.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                IngestWorkerRequest? req;
                try
                {
                    req = JsonSerializer.Deserialize(line, IngestIpcJsonContext.Default.IngestWorkerRequest);
                }
                catch (JsonException ex)
                {
                    Write(effectiveOut, new IngestWorkerResponse("", "error", Message: $"invalid_request_json:{ex.Message}"));
                    continue;
                }

                if (req is null)
                {
                    continue;
                }

                switch (req.Kind)
                {
                    case "hello":
                        Write(effectiveOut, new IngestWorkerResponse(req.JobId, "result", Message: "ingest-worker:v1"));
                        break;
                    case "ping_source":
                        Write(effectiveOut, new IngestWorkerResponse(req.JobId, "progress", 1, 2, "reading"));
                        Write(effectiveOut, new IngestWorkerResponse(req.JobId, "result", 2, 2, $"ok:{req.Payload}"));
                        break;
                    case "ingest_source":
                        HandleIngestSource(req, effectiveOut, ocrQueue);
                        break;
                    case "ocr_region":
                        HandleOcrRegion(req, effectiveOut, ocrQueue);
                        break;
                    case "simulate_crash":
                        // 模拟原生 PDFium/OCR 遇到损坏输入导致子进程崩溃退出。
                        return 139;
                    case "cancel":
                        Write(effectiveOut, new IngestWorkerResponse(req.JobId, "result", Message: "cancelled"));
                        break;
                    case "shutdown":
                        Write(effectiveOut, new IngestWorkerResponse(req.JobId, "result", Message: "bye"));
                        return 0;
                    default:
                        Write(effectiveOut, new IngestWorkerResponse(req.JobId, "error", Message: $"unknown_kind:{req.Kind}"));
                        break;
                }
            }

            return 0;
        }
        finally
        {
            ownedOcr?.Dispose();
            utf8Out?.Dispose();
            utf8In?.Dispose();
        }
    }

    private static void HandleIngestSource(IngestWorkerRequest req, TextWriter output, OcrEngineQueue ocrQueue)
    {
        try
        {
            var job = req.Payload is null
                ? null
                : JsonSerializer.Deserialize(req.Payload, IngestIpcJsonContext.Default.IngestSourceJobPayload);
            if (job is null || string.IsNullOrWhiteSpace(job.SourceFilePath) || string.IsNullOrWhiteSpace(job.StagingDir))
            {
                Write(output, new IngestWorkerResponse(req.JobId, "error", Message: "invalid_ingest_payload"));
                return;
            }

            if (!File.Exists(job.SourceFilePath))
            {
                Write(output, new IngestWorkerResponse(req.JobId, "error", Message: $"source_not_found:{job.SourceFilePath}"));
                return;
            }

            var stagingRoot = Path.GetFullPath(job.StagingDir);
            Directory.CreateDirectory(stagingRoot);

            var pages = job.SourceKind switch
            {
                LearnFastDomainConstants.SourceKinds.Pdf => IngestPdf(req.JobId, job, stagingRoot, output, ocrQueue),
                LearnFastDomainConstants.SourceKinds.Pptx => IngestOffice(req.JobId, job, isPptx: true, output),
                LearnFastDomainConstants.SourceKinds.Docx => IngestOffice(req.JobId, job, isPptx: false, output),
                LearnFastDomainConstants.SourceKinds.Image => IngestImage(req.JobId, job, stagingRoot, output, ocrQueue),
                LearnFastDomainConstants.SourceKinds.Subtitle => IngestSubtitle(req.JobId, job, output),
                _ => throw new InvalidDataException($"unsupported_source_kind:{job.SourceKind}")
            };

            var resultJson = JsonSerializer.Serialize(new IngestSourceJobResult(pages), IngestIpcJsonContext.Default.IngestSourceJobResult);
            Write(output, new IngestWorkerResponse(req.JobId, "result", pages.Count, pages.Count, resultJson));
        }
        catch (Exception ex)
        {
            Write(output, new IngestWorkerResponse(req.JobId, "error", Message: $"ingest_failed:{ex.GetType().Name}:{ex.Message}"));
        }
    }

    private static IReadOnlyList<SourcePagePayload> IngestPdf(
        string jobId,
        IngestSourceJobPayload job,
        string stagingRoot,
        TextWriter output,
        OcrEngineQueue ocrQueue)
    {
        var bytes = File.ReadAllBytes(job.SourceFilePath);
        var rawPages = PdfReader.ReadAllPages(bytes, dpi: job.PdfDpi, renderImages: job.RenderPdfImages || job.EnableOcr);
        var reordered = PdfLayoutReorderer.ReorderPages(
            rawPages.Select(p => new RawPdfPageText(p.PageNumber, p.Lines)).ToList());

        var result = new List<SourcePagePayload>(rawPages.Count);
        for (var i = 0; i < rawPages.Count; i++)
        {
            var raw = rawPages[i];
            var lines = reordered[i];
            Write(output, new IngestWorkerResponse(jobId, "progress", i + 1, rawPages.Count, "pdf_page"));

            string? relImage = null;
            if (raw.Bgr24Pixels.Length > 0 && raw.WidthPx > 0 && raw.HeightPx > 0)
            {
                relImage = $"page-{raw.PageNumber:D4}.png";
                var imgPath = PathSandbox.ResolveSafePath(stagingRoot, relImage);
                BgrImageEncoder.SaveBgr24AsPng(raw.Bgr24Pixels, raw.WidthPx, raw.HeightPx, raw.Stride, imgPath);
            }

            var text = string.Join('\n', lines.Select(l => l.Text));
            var nonWsCount = text.Count(c => !char.IsWhiteSpace(c));
            var status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck;

            // 文本层稀疏的扫描页自动触发 OCR；未开启或失败时标为 pending_ocr 而非静默跳过。
            if (nonWsCount < 10)
            {
                if (job.EnableOcr && raw.Bgr24Pixels.Length > 0)
                {
                    try
                    {
                        var ocrLines = ocrQueue
                            .RecognizeBgr24Async(raw.Bgr24Pixels, raw.WidthPx, raw.HeightPx, raw.Stride)
                            .GetAwaiter()
                            .GetResult();
                        if (ocrLines.Count > 0)
                        {
                            lines = ocrLines;
                            text = string.Join('\n', lines.Select(l => l.Text));
                        }
                        else
                        {
                            status = LearnFastDomainConstants.SourcePageStatuses.PendingOcr;
                        }
                    }
                    catch
                    {
                        status = LearnFastDomainConstants.SourcePageStatuses.PendingOcr;
                    }
                }
                else
                {
                    status = LearnFastDomainConstants.SourcePageStatuses.PendingOcr;
                }
            }

            result.Add(new SourcePagePayload
            {
                PageNumber = raw.PageNumber,
                Status = status,
                Text = text,
                ImagePath = relImage,
                Lines = lines
            });
        }

        return result;
    }

    private static IReadOnlyList<SourcePagePayload> IngestOffice(
        string jobId,
        IngestSourceJobPayload job,
        bool isPptx,
        TextWriter output)
    {
        using var fs = File.OpenRead(job.SourceFilePath);
        var officePages = isPptx ? OfficeDocumentReader.ReadPptx(fs) : OfficeDocumentReader.ReadDocx(fs);
        var pages = new List<SourcePagePayload>(officePages.Count);

        for (var i = 0; i < officePages.Count; i++)
        {
            var p = officePages[i];
            Write(output, new IngestWorkerResponse(jobId, "progress", i + 1, officePages.Count, isPptx ? "pptx_slide" : "docx_doc"));

            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(p.Text)) parts.Add(p.Text);
            if (p.TableRows.Count > 0) parts.Add(string.Join('\n', p.TableRows));
            if (!string.IsNullOrWhiteSpace(p.SpeakerNotes)) parts.Add($"[讲者备注]\n{p.SpeakerNotes}");

            pages.Add(new SourcePagePayload
            {
                PageNumber = p.PageNumber > 0 ? p.PageNumber : i + 1,
                Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck,
                Text = string.Join("\n\n", parts)
            });
        }

        return pages;
    }

    private static IReadOnlyList<SourcePagePayload> IngestImage(
        string jobId,
        IngestSourceJobPayload job,
        string stagingRoot,
        TextWriter output,
        OcrEngineQueue ocrQueue)
    {
        var bytes = File.ReadAllBytes(job.SourceFilePath);
        Write(output, new IngestWorkerResponse(jobId, "progress", 0, 1, "image_decode"));

        var relImage = "page-0001.png";
        var imgPath = PathSandbox.ResolveSafePath(stagingRoot, relImage);
        OcrEngineQueue.TranscodeToPng(bytes, imgPath);

        if (!job.EnableOcr)
        {
            Write(output, new IngestWorkerResponse(jobId, "progress", 1, 1, "image_pending_ocr"));
            return
            [
                new SourcePagePayload
                {
                    PageNumber = 1,
                    Status = LearnFastDomainConstants.SourcePageStatuses.PendingOcr,
                    ImagePath = relImage
                }
            ];
        }

        var (lines, _, _) = ocrQueue.RecognizeImageBytesAsync(bytes).GetAwaiter().GetResult();
        Write(output, new IngestWorkerResponse(jobId, "progress", 1, 1, "image_ocr_done"));

        var status = lines.Count > 0
            ? LearnFastDomainConstants.SourcePageStatuses.PendingCheck
            : LearnFastDomainConstants.SourcePageStatuses.PendingOcr;

        return
        [
            new SourcePagePayload
            {
                PageNumber = 1,
                Status = status,
                Text = string.Join('\n', lines.Select(l => l.Text)),
                ImagePath = relImage,
                Lines = lines
            }
        ];
    }

    private static IReadOnlyList<SourcePagePayload> IngestSubtitle(
        string jobId,
        IngestSourceJobPayload job,
        TextWriter output)
    {
        var content = File.ReadAllText(job.SourceFilePath, Encoding.UTF8);
        var segments = SubtitleParser.Parse(content);
        Write(output, new IngestWorkerResponse(jobId, "progress", segments.Count, Math.Max(1, segments.Count), "subtitle_parsed"));
        return segments;
    }

    private static void HandleOcrRegion(IngestWorkerRequest req, TextWriter output, OcrEngineQueue ocrQueue)
    {
        try
        {
            var job = req.Payload is null
                ? null
                : JsonSerializer.Deserialize(req.Payload, IngestIpcJsonContext.Default.OcrRegionJobPayload);
            if (job is null || !File.Exists(job.ImageFilePath))
            {
                Write(output, new IngestWorkerResponse(req.JobId, "error", Message: "invalid_ocr_region_payload"));
                return;
            }

            var bytes = File.ReadAllBytes(job.ImageFilePath);
            var (lines, _, _) = ocrQueue.RecognizeImageBytesAsync(bytes, job.NormalizedBox).GetAwaiter().GetResult();
            var json = JsonSerializer.Serialize(new OcrRegionJobResult(lines), IngestIpcJsonContext.Default.OcrRegionJobResult);
            Write(output, new IngestWorkerResponse(req.JobId, "result", 1, 1, json));
        }
        catch (Exception ex)
        {
            Write(output, new IngestWorkerResponse(req.JobId, "error", Message: $"ocr_region_failed:{ex.GetType().Name}:{ex.Message}"));
        }
    }

    private static void Write(TextWriter output, IngestWorkerResponse response)
    {
        output.WriteLine(JsonSerializer.Serialize(response, IngestIpcJsonContext.Default.IngestWorkerResponse));
        output.Flush();
    }
}

/// <summary>资料读取作业执行器抽象：桌面端走 <see cref="IngestWorkerClient"/> 子进程隔离，Android 等受限平台走 <see cref="InProcessIngestJobRunner"/> 或隔离 Service。</summary>
public interface IIngestJobRunner
{
    Task<(bool Succeeded, IReadOnlyList<IngestWorkerResponse> Responses, int? ExitCode)> RunSingleJobAsync(
        IngestWorkerRequest request,
        TimeSpan timeout,
        Action<IngestWorkerResponse>? onProgress = null,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 进程内受控资料读取执行器：供 Android 等受 SELinux/W^X 限制、无法拉起任意子进程可执行文件的平台使用，
/// 完整复用 <see cref="IngestWorkerHost"/> 的解析、暂存与 JSON-Lines 协议。
/// </summary>
public sealed class InProcessIngestJobRunner : IIngestJobRunner, IDisposable
{
    private readonly OcrEngineQueue _sharedOcrQueue = new();

    public async Task<(bool Succeeded, IReadOnlyList<IngestWorkerResponse> Responses, int? ExitCode)> RunSingleJobAsync(
        IngestWorkerRequest request,
        TimeSpan timeout,
        Action<IngestWorkerResponse>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        var inputJson = JsonSerializer.Serialize(request, IngestIpcJsonContext.Default.IngestWorkerRequest);
        var responses = new List<IngestWorkerResponse>();

        try
        {
            var exitCode = await Task.Run(() =>
            {
                using var reader = new StringReader(inputJson + "\n");
                using var writer = new StringWriter();
                var code = IngestWorkerHost.Run(reader, writer, _sharedOcrQueue);
                foreach (var line in writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = line.Trim();
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    var resp = JsonSerializer.Deserialize(trimmed, IngestIpcJsonContext.Default.IngestWorkerResponse);
                    if (resp is not null)
                    {
                        responses.Add(resp);
                        if (resp.Kind == "progress")
                        {
                            onProgress?.Invoke(resp);
                        }
                    }
                }

                return code;
            }, timeoutCts.Token).ConfigureAwait(false);

            var ok = exitCode == 0 && responses.Any(r => r.Kind == "result");
            return (ok, responses, exitCode);
        }
        catch (OperationCanceledException)
        {
            return (false, responses, null);
        }
    }

    public void Dispose() => _sharedOcrQueue.Dispose();
}

/// <summary>
/// 管理 <c>--ingest-worker</c> 子进程生命周期，保证故障或崩溃只影响当前任务而不拖垮桌面主进程（V7）。
/// </summary>
public sealed class IngestWorkerClient : IIngestJobRunner
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private readonly string _executablePath;
    private readonly string[] _baseArgs;

    public IngestWorkerClient(string executablePath, params string[] baseArgs)
    {
        _executablePath = executablePath;
        _baseArgs = baseArgs;
    }

    public Task<(bool Succeeded, IReadOnlyList<IngestWorkerResponse> Responses, int? ExitCode)> RunSingleJobAsync(
        IngestWorkerRequest request,
        TimeSpan timeout,
        CancellationToken cancellationToken) =>
        RunSingleJobAsync(request, timeout, onProgress: null, cancellationToken);

    public async Task<(bool Succeeded, IReadOnlyList<IngestWorkerResponse> Responses, int? ExitCode)> RunSingleJobAsync(
        IngestWorkerRequest request,
        TimeSpan timeout,
        Action<IngestWorkerResponse>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var psi = new ProcessStartInfo
        {
            FileName = _executablePath,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardInputEncoding = Utf8NoBom,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom
        };

        foreach (var arg in _baseArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        psi.ArgumentList.Add("--ingest-worker");

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 --ingest-worker 子进程。");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        // 异步排空 stderr，防止子进程输出诊断信息填满管道导致死锁。
        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);

        var responses = new List<IngestWorkerResponse>();
        try
        {
            var json = JsonSerializer.Serialize(request, IngestIpcJsonContext.Default.IngestWorkerRequest);
            await process.StandardInput.WriteLineAsync(json.AsMemory(), timeoutCts.Token).ConfigureAwait(false);
            await process.StandardInput.FlushAsync(timeoutCts.Token).ConfigureAwait(false);
            process.StandardInput.Close();

            while (await process.StandardOutput.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                var resp = JsonSerializer.Deserialize(line, IngestIpcJsonContext.Default.IngestWorkerResponse);
                if (resp is not null)
                {
                    responses.Add(resp);
                    if (resp.Kind == "progress")
                    {
                        onProgress?.Invoke(resp);
                    }
                }
            }

            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            var ok = process.ExitCode == 0 && responses.Any(r => r.Kind == "result");
            return (ok, responses, process.ExitCode);
        }
        catch (OperationCanceledException)
        {
            return (false, responses, null);
        }
        finally
        {
            // 任何异常/取消退出路径均确保清理存活子进程并安全观察 stderr 任务，防止僵尸进程与未观察异常。
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
                // 进程可能已退出。
            }

            try
            {
                _ = await stderrTask.ConfigureAwait(false);
            }
            catch
            {
                // 忽略异常退出期间的 stderr 管道关闭错误。
            }
        }
    }
}
