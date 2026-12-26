using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>
/// 主进程侧资料读取协调器：调度 <c>--ingest-worker</c> 子进程解析资料，核验暂存图后独占写入课程包。
/// </summary>
public sealed class FileSystemIngestService : IIngestService
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private const long MaxStagedImageBytes = 32 * 1024 * 1024;

    private readonly ICourseRepository _repository;
    private readonly IIngestJobRunner _worker;
    private readonly TimeSpan _jobTimeout;
    private readonly bool _enableOcr;
    private readonly bool _renderPdfImages;

    public FileSystemIngestService(
        ICourseRepository repository,
        IIngestJobRunner worker,
        TimeSpan? jobTimeout = null,
        bool enableOcr = true,
        bool renderPdfImages = true)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(worker);
        _repository = repository;
        _worker = worker;
        _jobTimeout = jobTimeout ?? TimeSpan.FromMinutes(2);
        _enableOcr = enableOcr;
        _renderPdfImages = renderPdfImages;
    }

    public async Task<SourceManifestPayload> IngestSourceAsync(
        string courseId,
        string sourceId,
        string sourceFilePath,
        string? title = null,
        Action<int, int, string>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        PathSandbox.ValidateSafeIdentifier(courseId, nameof(courseId));
        PathSandbox.ValidateSafeIdentifier(sourceId, nameof(sourceId));
        if (!File.Exists(sourceFilePath))
        {
            throw new FileNotFoundException("找不到待读取的资料文件。", sourceFilePath);
        }

        var sourceKind = DetectSourceKind(sourceFilePath);
        var rawSha = await ComputeFileSha256Async(sourceFilePath, cancellationToken).ConfigureAwait(false);
        var courseDir = _repository.GetCourseDirectory(courseId);
        var jobId = $"job-{Guid.NewGuid():N}";
        var stagingDir = PathSandbox.ResolveSafePath(courseDir, $"runs/tmp-ingest/{jobId}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            var payloadJson = JsonSerializer.Serialize(
                new IngestSourceJobPayload(sourceFilePath, sourceKind, stagingDir, EnableOcr: _enableOcr, RenderPdfImages: _renderPdfImages),
                IngestIpcJsonContext.Default.IngestSourceJobPayload);

            var (ok, responses, exitCode) = await _worker.RunSingleJobAsync(
                new IngestWorkerRequest(jobId, "ingest_source", payloadJson),
                _jobTimeout,
                prog => onProgress?.Invoke(prog.CurrentPage, prog.TotalPages, prog.Message ?? string.Empty),
                cancellationToken).ConfigureAwait(false);

            SourceManifestPayload manifest;
            if (!ok)
            {
                var errMsg = responses.LastOrDefault(r => r.Kind == "error")?.Message
                    ?? $"worker_exited:{exitCode?.ToString() ?? "timeout"}";
                manifest = new SourceManifestPayload
                {
                    SourceId = sourceId,
                    Title = title ?? Path.GetFileNameWithoutExtension(sourceFilePath),
                    SourceKind = sourceKind,
                    RawSha256 = rawSha,
                    RawFileName = Path.GetFileName(sourceFilePath),
                    Pages =
                    [
                        new SourcePagePayload
                        {
                            PageNumber = 1,
                            Status = LearnFastDomainConstants.SourcePageStatuses.Failed,
                            Text = $"读取失败：{errMsg}"
                        }
                    ]
                };
            }
            else
            {
                var resultMsg = responses.Last(r => r.Kind == "result").Message ?? "{}";
                var jobResult = JsonSerializer.Deserialize(resultMsg, IngestIpcJsonContext.Default.IngestSourceJobResult)
                    ?? new IngestSourceJobResult([]);

                var sourceDir = PathSandbox.ResolveSafePath(courseDir, $"sources/{sourceId}");
                var pagesDir = PathSandbox.ResolveSafePath(sourceDir, "pages");
                Directory.CreateDirectory(pagesDir);

                var committedPages = new List<SourcePagePayload>(jobResult.Pages.Count);
                foreach (var page in jobResult.Pages)
                {
                    string? committedRelPath = null;
                    if (!string.IsNullOrWhiteSpace(page.ImagePath))
                    {
                        committedRelPath = CommitStagedImage(stagingDir, pagesDir, page.ImagePath);
                    }

                    committedPages.Add(page with { ImagePath = committedRelPath });
                }

                manifest = new SourceManifestPayload
                {
                    SourceId = sourceId,
                    Title = title ?? Path.GetFileNameWithoutExtension(sourceFilePath),
                    SourceKind = sourceKind,
                    RawSha256 = rawSha,
                    RawFileName = Path.GetFileName(sourceFilePath),
                    Pages = committedPages
                };
            }

            await _repository.SaveSourceAsync(courseId, manifest, cancellationToken).ConfigureAwait(false);
            return manifest;
        }
        finally
        {
            CleanupDirectoryQuietly(stagingDir);
        }
    }

    public async Task<IReadOnlyList<OcrLinePayload>> ReOcrRegionAsync(
        string courseId,
        string sourceId,
        int pageNumber,
        double[]? normalizedBox = null,
        CancellationToken cancellationToken = default)
    {
        var source = await _repository.LoadSourceAsync(courseId, sourceId, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"找不到资料清单：{sourceId}");

        var page = source.Pages.FirstOrDefault(p => p.PageNumber == pageNumber)
            ?? throw new ArgumentOutOfRangeException(nameof(pageNumber), $"资料 {sourceId} 不存在第 {pageNumber} 页。");

        if (string.IsNullOrWhiteSpace(page.ImagePath))
        {
            throw new InvalidOperationException($"资料 {sourceId} 第 {pageNumber} 页无可用页图。");
        }

        var courseDir = _repository.GetCourseDirectory(courseId);
        var imageFullPath = PathSandbox.ResolveSafePath(courseDir, $"sources/{sourceId}/{page.ImagePath}");
        if (!File.Exists(imageFullPath))
        {
            throw new FileNotFoundException("找不到页图文件。", imageFullPath);
        }

        var jobId = $"ocr-{Guid.NewGuid():N}";
        var payloadJson = JsonSerializer.Serialize(
            new OcrRegionJobPayload(imageFullPath, normalizedBox),
            IngestIpcJsonContext.Default.OcrRegionJobPayload);

        var (ok, responses, exitCode) = await _worker.RunSingleJobAsync(
            new IngestWorkerRequest(jobId, "ocr_region", payloadJson),
            _jobTimeout,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!ok)
        {
            var errMsg = responses.LastOrDefault(r => r.Kind == "error")?.Message ?? $"worker_exited:{exitCode}";
            throw new InvalidOperationException($"区域重识别失败：{errMsg}");
        }

        var resultMsg = responses.Last(r => r.Kind == "result").Message ?? "{}";
        var parsed = JsonSerializer.Deserialize(resultMsg, IngestIpcJsonContext.Default.OcrRegionJobResult);
        return parsed?.Lines ?? [];
    }

    public async Task<SourceManifestPayload> CreateTopicSeedAsync(
        string courseId,
        string sourceId,
        string title,
        string goalDescription,
        string? syllabusText = null,
        CancellationToken cancellationToken = default)
    {
        PathSandbox.ValidateSafeIdentifier(courseId, nameof(courseId));
        PathSandbox.ValidateSafeIdentifier(sourceId, nameof(sourceId));
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(goalDescription);

        var text = string.IsNullOrWhiteSpace(syllabusText)
            ? $"学习目标：{goalDescription.Trim()}"
            : $"学习目标：{goalDescription.Trim()}\n\n参考大纲：\n{syllabusText.Trim()}";
        var sha = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))}";

        var manifest = new SourceManifestPayload
        {
            SourceId = sourceId,
            Title = title.Trim(),
            SourceKind = LearnFastDomainConstants.SourceKinds.TopicSeed,
            TrustLevel = "user",
            RawSha256 = sha,
            ConfirmedRawSha256 = sha,
            Pages =
            [
                new SourcePagePayload
                {
                    PageNumber = 1,
                    Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed,
                    Text = text
                }
            ]
        };

        await _repository.SaveSourceAsync(courseId, manifest, cancellationToken).ConfigureAwait(false);
        return manifest;
    }

    public static string DetectSourceKind(string filePath) => Path.GetExtension(filePath).ToLowerInvariant() switch
    {
        ".pdf" => LearnFastDomainConstants.SourceKinds.Pdf,
        ".pptx" => LearnFastDomainConstants.SourceKinds.Pptx,
        ".docx" => LearnFastDomainConstants.SourceKinds.Docx,
        ".jpg" or ".jpeg" or ".png" or ".webp" or ".bmp" => LearnFastDomainConstants.SourceKinds.Image,
        ".srt" or ".vtt" => LearnFastDomainConstants.SourceKinds.Subtitle,
        var ext => throw new NotSupportedException($"暂不支持的资料格式：{ext}")
    };

    private static string? CommitStagedImage(string stagingDir, string pagesDir, string stagedRelName)
    {
        // 只允许单段安全文件名，杜绝子进程返回穿越路径。
        var fileName = Path.GetFileName(stagedRelName);
        if (!string.Equals(fileName, stagedRelName, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"拒绝非法的暂存图像路径：{stagedRelName}");
        }

        var stagedPath = PathSandbox.ResolveSafePath(stagingDir, fileName);
        if (!File.Exists(stagedPath))
        {
            return null;
        }

        var info = new FileInfo(stagedPath);
        if (info.Length <= 0 || info.Length > MaxStagedImageBytes)
        {
            throw new InvalidDataException($"暂存页图大小超出允许范围：{info.Length} 字节。");
        }

        Span<byte> header = stackalloc byte[8];
        using (var fs = File.OpenRead(stagedPath))
        {
            if (fs.Read(header) < PngSignature.Length || !header.SequenceEqual(PngSignature))
            {
                throw new InvalidDataException($"暂存页图文件头校验失败（期望 PNG）：{fileName}");
            }
        }

        var dstPath = PathSandbox.ResolveSafePath(pagesDir, fileName);
        File.Move(stagedPath, dstPath, overwrite: true);
        return $"pages/{fileName}";
    }

    private static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken cancellationToken)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true);
        var hash = await SHA256.HashDataAsync(fs, cancellationToken).ConfigureAwait(false);
        return $"sha256:{Convert.ToHexStringLower(hash)}";
    }

    private static void CleanupDirectoryQuietly(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
        catch
        {
            // 暂存清理失败不影响主流程结果。
        }
    }
}
