using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Ingest;

/// <summary>
/// 主进程侧资料读取协调器：调度 <c>--ingest-worker</c> 子进程解析资料，核验暂存图后独占写入课程包。
/// </summary>
public sealed partial class FileSystemIngestService : IIngestService
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private const long MaxStagedImageBytes = 32 * 1024 * 1024;

    private readonly ICourseRepository _repository;
    private readonly IIngestJobRunner _worker;
    private readonly TimeSpan _jobTimeout;
    private readonly bool _enableOcr;
    private readonly bool _renderPdfImages;
    private readonly Func<(string Mode, OcrEngineProfile Engine)> _ocr;

    public FileSystemIngestService(
        ICourseRepository repository,
        IIngestJobRunner worker,
        TimeSpan? jobTimeout = null,
        bool enableOcr = true,
        bool renderPdfImages = true,
        Func<(string Mode, OcrEngineProfile Engine)>? ocr = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(worker);
        _repository = repository;
        _worker = worker;
        _jobTimeout = jobTimeout ?? TimeSpan.FromMinutes(2);
        _enableOcr = enableOcr;
        _renderPdfImages = renderPdfImages;
        _ocr = ocr ?? (() => (LearnFastDomainConstants.OcrModes.Fast, new()));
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

        var (mode, engine) = _ocr();
        var sourceKind = DetectSourceKind(sourceFilePath);
        var courseDir = _repository.GetCourseDirectory(courseId);
        using var original = await SourceOriginalStore.StageAsync(courseDir, sourceId, sourceFilePath, sourceKind,
            cancellationToken).ConfigureAwait(false);
        var jobId = $"job-{Guid.NewGuid():N}";
        var stagingDir = PathSandbox.ResolveSafePath(courseDir, $"runs/tmp-ingest/{jobId}");
        Directory.CreateDirectory(stagingDir);

        try
        {
            var payloadJson = JsonSerializer.Serialize(
                new IngestSourceJobPayload(original.FilePath, sourceKind, stagingDir, EnableOcr: _enableOcr,
                    RenderPdfImages: _renderPdfImages, OcrMode: mode, Engine: engine),
                IngestIpcJsonContext.Default.IngestSourceJobPayload);

            var (ok, responses, exitCode) = await _worker.RunSingleJobAsync(
                new IngestWorkerRequest(jobId, "ingest_source", payloadJson),
                _jobTimeout,
                prog => onProgress?.Invoke(prog.CurrentPage, prog.TotalPages, prog.Message ?? string.Empty),
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();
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
                    RawSha256 = original.Reference.Sha256,
                    Original = original.Reference,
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
                var committed = new Dictionary<string, string>(StringComparer.Ordinal);
                var committedPages = new List<SourcePagePayload>(jobResult.Pages.Count);
                foreach (var page in jobResult.Pages)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string? Commit(string? name, string folder)
                    {
                        if (string.IsNullOrEmpty(name)) return null;
                        var relative = $"{folder}/{name}";
                        if (committed.TryGetValue(relative, out var previous)) return previous;
                        var saved = CommitStagedImage(stagingDir, sourceDir, folder, name);
                        committed[relative] = saved;
                        return saved;
                    }
                    committedPages.Add(page with
                    {
                        ImagePath = Commit(page.ImagePath, "pages"),
                        FigureRegions = page.FigureRegions.Select(f => f with { CropPath = Commit(f.CropPath, "crops") }).ToArray()
                    });
                }

                manifest = new SourceManifestPayload
                {
                    SourceId = sourceId,
                    Title = title ?? Path.GetFileNameWithoutExtension(sourceFilePath),
                    SourceKind = sourceKind,
                    RawSha256 = original.Reference.Sha256,
                    Original = original.Reference,
                    RawFileName = Path.GetFileName(sourceFilePath),
                    Pages = committedPages
                };
            }

            if (!SourceEvidence.IsReadable(manifest)) throw new InvalidDataException("读取进程返回的资料结构无效。");
            cancellationToken.ThrowIfCancellationRequested();
            original.Commit();
            await _repository.SaveSourceAsync(courseId, manifest, cancellationToken).ConfigureAwait(false);
            return manifest;
        }
        finally
        {
            CleanupDirectoryQuietly(stagingDir);
            // 只回收空的暂存根。并行任务可能仍在此创建文件，不得递归删除其他任务的目录。
            try { Directory.Delete(Path.GetDirectoryName(stagingDir)!); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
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

        var imageFullPath = ResolvePageImage(new(courseId, sourceId, page.ImagePath));
        using (var stream = File.OpenRead(imageFullPath)) ValidatePageHeader(stream);

        var jobId = $"ocr-{Guid.NewGuid():N}";
        var payloadJson = JsonSerializer.Serialize(
            new OcrRegionJobPayload(imageFullPath, normalizedBox, _ocr().Engine),
            IngestIpcJsonContext.Default.OcrRegionJobPayload);

        var (ok, responses, exitCode) = await _worker.RunSingleJobAsync(
            new IngestWorkerRequest(jobId, "ocr_region", payloadJson),
            _jobTimeout,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        if (!ok)
        {
            var errMsg = responses.LastOrDefault(r => r.Kind == "error")?.Message ?? $"worker_exited:{exitCode}";
            throw new InvalidOperationException($"区域重识别失败：{errMsg}");
        }

        var resultMsg = responses.Last(r => r.Kind == "result").Message ?? "{}";
        var parsed = JsonSerializer.Deserialize(resultMsg, IngestIpcJsonContext.Default.OcrRegionJobResult);
        return parsed?.Lines ?? [];
    }

    public Task<SourceManifestPayload> CreateTopicSeedAsync(string courseId, string sourceId, string title,
        string goalDescription, string? syllabusText = null, CancellationToken cancellationToken = default) =>
        CreateTopicSeedWithDifficultyAsync(courseId, sourceId, title, goalDescription, null, syllabusText, cancellationToken);

    /// <summary>目标难度属于用户明确提供的教学要求，须随初始页一同审阅并参与资料摘要。考期属于本地计划。</summary>
    public async Task<SourceManifestPayload> CreateTopicSeedWithDifficultyAsync(string courseId, string sourceId, string title,
        string goalDescription, int? targetDifficulty, string? syllabusText = null, CancellationToken cancellationToken = default)
    {
        PathSandbox.ValidateSafeIdentifier(courseId, nameof(courseId));
        PathSandbox.ValidateSafeIdentifier(sourceId, nameof(sourceId));
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        ArgumentException.ThrowIfNullOrWhiteSpace(goalDescription);

        if (targetDifficulty is < 1 or > 5) throw new ArgumentOutOfRangeException(nameof(targetDifficulty));
        if (targetDifficulty is { } difficulty) goalDescription = $"{goalDescription.Trim()}\n目标难度：{difficulty}/5";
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

    public static string DetectSourceKind(string filePath)
    {
        var kind = SourceFileFormats.KindForPath(filePath);
        return kind == LearnFastDomainConstants.SourceKinds.Audio
            ? throw new NotSupportedException("音视频资料应使用转写服务读取。") : kind;
    }

    private static string CommitStagedImage(string stagingDir, string sourceDir, string folder, string stagedRelName)
    {
        // 只允许单段安全文件名，杜绝子进程返回穿越路径。
        var fileName = Path.GetFileName(stagedRelName);
        PathSandbox.ValidateSafeIdentifier(fileName, nameof(stagedRelName));
        if (!string.Equals(fileName, stagedRelName, StringComparison.Ordinal) || !fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"拒绝非法的暂存图像路径：{stagedRelName}");
        }

        var stagedPath = PathSandbox.ResolveSafePath(stagingDir, fileName);
        using (var fs = File.OpenRead(stagedPath)) ValidatePageHeader(fs);

        var relative = $"{folder}/{fileName}";
        var dstPath = PathSandbox.ResolveSafePath(sourceDir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(dstPath)!);
        File.Move(stagedPath, dstPath, overwrite: true);
        return relative;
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
