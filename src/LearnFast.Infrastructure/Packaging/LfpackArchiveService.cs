using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Packaging;

/// <summary>
/// <c>.lfpack</c> 封闭课程包导出与安全导入服务（二期 M2.4）。
/// </summary>
/// <remarks>
/// 导出严格按封闭清单打包，不含密钥、模型配置、<c>.git</c>、检索索引与 <c>tts-cache</c>，进度可选，且不传播 <c>origin: "external"</c>；
/// 导入强校验 <c>schema_version</c>、拒绝路径穿越/符号链接/超限解压/未授权扩展名，强制打上 <c>origin: "external"</c> 并在本机重建索引。
/// </remarks>
public sealed class LfpackArchiveService
{
    public const string ManifestEntryName = "lfpack_manifest.json";
    public const int DefaultMaxEntries = 1000;
    public const long DefaultMaxSingleEntryBytes = 50L * 1024 * 1024;
    public const long DefaultMaxTotalBytes = 200L * 1024 * 1024;

    private static readonly HashSet<string> ForbiddenExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".enc", ".dll", ".exe", ".ps1", ".bat", ".cmd", ".sh", ".js", ".vbs", ".tmp", ".bak", ".pdb"
    };

    private readonly ICourseRepository _repository;
    private readonly IRetrievalService? _retrievalService;

    public LfpackArchiveService(ICourseRepository repository, IRetrievalService? retrievalService = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
        _retrievalService = retrievalService;
    }

    public async Task<LfpackManifestPayload> ExportAsync(
        string courseId,
        string outputPath,
        bool includeProgress = false,
        DateTimeOffset? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var manifest = await _repository.LoadManifestAsync(courseId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"课程 {courseId} 不存在。");

        var courseDir = _repository.GetCourseDirectory(courseId);
        var collected = new List<(string RelPath, byte[] Bytes)>();

        // 导出时重置 origin 为 local，确保「来自外部」标记不随再次导出传播。
        var exportManifest = manifest with { Origin = LearnFastDomainConstants.CourseOrigins.Local };
        collected.Add(("course.json", JsonSerializer.SerializeToUtf8Bytes(exportManifest, ContractsJsonContext.Default.CourseManifestPayload)));

        foreach (var file in Directory.EnumerateFiles(courseDir, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(courseDir, file).Replace('\\', '/');
            if (string.Equals(rel, "course.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!IsAllowedPackEntry(rel, includeProgress))
            {
                continue;
            }

            var bytes = await File.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
            collected.Add((rel, bytes));
        }

        var entries = collected
            .Select(item => new LfpackEntryPayload(item.RelPath, item.Bytes.LongLength, ComputeSha256(item.Bytes)))
            .ToList();
        var packManifest = new LfpackManifestPayload
        {
            CourseId = manifest.Id,
            Title = manifest.Title,
            IncludesProgress = includeProgress,
            CreatedAtUtc = utcNow ?? DateTimeOffset.UtcNow,
            Entries = entries
        };

        var outDir = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        var tmpPath = $"{outputPath}.{Guid.NewGuid():N}.tmp";
        await using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
        {
            var manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
            await using (var ms = manifestEntry.Open())
            {
                await JsonSerializer.SerializeAsync(ms, packManifest, ContractsJsonContext.Default.LfpackManifestPayload, cancellationToken).ConfigureAwait(false);
            }

            foreach (var (rel, bytes) in collected)
            {
                var entry = zip.CreateEntry(rel, CompressionLevel.Optimal);
                await using var es = entry.Open();
                await es.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            }
        }

        File.Move(tmpPath, outputPath, overwrite: true);
        return packManifest;
    }

    public async Task<CourseManifestPayload> ImportAsync(
        string lfpackPath,
        string? newCourseId = null,
        int maxEntries = DefaultMaxEntries,
        long maxSingleEntryBytes = DefaultMaxSingleEntryBytes,
        long maxTotalBytes = DefaultMaxTotalBytes,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(lfpackPath))
        {
            throw new FileNotFoundException("找不到课程包文件。", lfpackPath);
        }

        await using var fs = File.OpenRead(lfpackPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        if (zip.Entries.Count == 0 || zip.Entries.Count > maxEntries)
        {
            throw new InvalidOperationException($"课程包条目数量越界（{zip.Entries.Count}，上限 {maxEntries}）。");
        }

        var manifestEntry = zip.GetEntry(ManifestEntryName)
            ?? throw new InvalidOperationException("课程包缺少封闭清单 lfpack_manifest.json。");

        LfpackManifestPayload packManifest;
        await using (var ms = manifestEntry.Open())
        {
            var parsed = await JsonSerializer.DeserializeAsync(
                ms,
                ContractsJsonContext.Default.LfpackManifestPayload,
                cancellationToken).ConfigureAwait(false);
            packManifest = parsed ?? throw new InvalidOperationException("课程包清单损坏。");
        }

        if (packManifest.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion)
        {
            throw new SchemaVersionMismatchException(lfpackPath, packManifest.SchemaVersion, LearnFastDomainConstants.CurrentCourseSchemaVersion);
        }

        var declared = packManifest.Entries.ToDictionary(e => e.RelativePath, StringComparer.OrdinalIgnoreCase);
        var targetCourseId = !string.IsNullOrWhiteSpace(newCourseId) ? newCourseId : $"{packManifest.CourseId}-imp-{Guid.NewGuid():N}"[..Math.Min(32, packManifest.CourseId.Length + 12)];
        PathSandbox.ValidateSafeIdentifier(targetCourseId, nameof(targetCourseId));
        var targetDir = _repository.GetCourseDirectory(targetCourseId);

        long totalBytesRead = 0;
        var stagedFiles = new List<(string RelPath, byte[] Bytes)>();

        foreach (var entry in zip.Entries)
        {
            if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ValidateArchiveEntrySafety(entry);
            var normalized = entry.FullName.Replace('\\', '/');
            if (!declared.TryGetValue(normalized, out var expectedMeta))
            {
                throw new InvalidOperationException($"课程包包含未在封闭清单声明的文件：{normalized}");
            }

            if (!IsAllowedPackEntry(normalized, includeProgress: true))
            {
                throw new InvalidOperationException($"课程包包含禁止导入的路径：{normalized}");
            }

            var bytes = await ReadWithLimitAsync(entry, maxSingleEntryBytes, cancellationToken).ConfigureAwait(false);
            totalBytesRead += bytes.LongLength;
            if (totalBytesRead > maxTotalBytes)
            {
                throw new InvalidOperationException($"课程包解压总字节超过安全上限（{maxTotalBytes}）。");
            }

            var actualSha = ComputeSha256(bytes);
            if (!string.Equals(actualSha, expectedMeta.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"课程包文件校验和不一致：{normalized}");
            }

            stagedFiles.Add((normalized, bytes));
        }

        var courseFile = stagedFiles.FirstOrDefault(f => string.Equals(f.RelPath, "course.json", StringComparison.OrdinalIgnoreCase));
        if (courseFile.Bytes is null)
        {
            throw new InvalidOperationException("课程包缺少 course.json。");
        }

        var onDiskSchema = AtomicJsonStore.TryPeekSchemaVersion(courseFile.Bytes);
        if (onDiskSchema is { } ver && ver > LearnFastDomainConstants.CurrentCourseSchemaVersion)
        {
            throw new SchemaVersionMismatchException("course.json", ver, LearnFastDomainConstants.CurrentCourseSchemaVersion);
        }

        var rawManifest = JsonSerializer.Deserialize(courseFile.Bytes, ContractsJsonContext.Default.CourseManifestPayload)
            ?? throw new InvalidOperationException("course.json 解析失败。");

        // 不变量 3：所有导入的课程包必须强制标记 origin = "external"。
        var importedManifest = rawManifest with
        {
            Id = targetCourseId,
            Origin = LearnFastDomainConstants.CourseOrigins.External
        };

        Directory.CreateDirectory(targetDir);
        foreach (var (rel, bytes) in stagedFiles)
        {
            if (string.Equals(rel, "course.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var absTarget = PathSandbox.ResolveSafePath(targetDir, rel);
            var parent = Path.GetDirectoryName(absTarget);
            if (!string.IsNullOrEmpty(parent))
            {
                Directory.CreateDirectory(parent);
            }

            await File.WriteAllBytesAsync(absTarget, bytes, cancellationToken).ConfigureAwait(false);
        }

        await _repository.SaveManifestAsync(importedManifest, cancellationToken: cancellationToken).ConfigureAwait(false);

        // 导入后在本机重建检索索引。
        if (_retrievalService is not null)
        {
            var sourcesDir = Path.Combine(targetDir, "sources");
            var loadedSources = new List<SourceManifestPayload>();
            if (Directory.Exists(sourcesDir))
            {
                foreach (var srcJson in Directory.EnumerateFiles(sourcesDir, "source.json", SearchOption.AllDirectories))
                {
                    var res = await AtomicJsonStore.ReadAsync(srcJson, ContractsJsonContext.Default.SourceManifestPayload, cancellationToken).ConfigureAwait(false);
                    if (res.Value is not null)
                    {
                        loadedSources.Add(res.Value);
                    }
                }
            }

            if (loadedSources.Count > 0)
            {
                await _retrievalService.RebuildCourseIndexAsync(targetCourseId, loadedSources, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
        }

        return importedManifest;
    }

    private static bool IsAllowedPackEntry(string relPath, bool includeProgress)
    {
        var ext = Path.GetExtension(relPath);
        if (ForbiddenExtensions.Contains(ext))
        {
            return false;
        }

        if (relPath.StartsWith(".git/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("runs/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("edits/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("tts-cache/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("index.sqlite", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(relPath, "course.json", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("topics/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("sources/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("assets/", StringComparison.OrdinalIgnoreCase)
            || relPath.StartsWith("exams/", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (includeProgress
            && relPath is "progress.json" or "reviews.json" or "reviews.jsonl")
        {
            return true;
        }

        return false;
    }

    private static void ValidateArchiveEntrySafety(ZipArchiveEntry entry)
    {
        var raw = entry.FullName;
        if (string.IsNullOrWhiteSpace(raw)
            || raw.StartsWith('/')
            || raw.StartsWith('\\')
            || raw.Contains(':')
            || raw.Contains("..", StringComparison.Ordinal)
            || raw.EndsWith('/'))
        {
            throw new InvalidOperationException($"拒绝不安全的课程包路径：{raw}");
        }

        // 检查 Unix 符号链接标志位（S_IFLNK = 0xA000）。
        var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixMode == 0xA000)
        {
            throw new InvalidOperationException($"拒绝包含符号链接的课程包条目：{raw}");
        }
    }

    private static async Task<byte[]> ReadWithLimitAsync(ZipArchiveEntry entry, long maxBytes, CancellationToken ct)
    {
        await using var es = entry.Open();
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        long total = 0;
        int read;
        while ((read = await es.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidOperationException($"单个文件解压超过安全上限（{maxBytes} 字节）：{entry.FullName}");
            }

            ms.Write(buffer, 0, read);
        }

        return ms.ToArray();
    }

    private static string ComputeSha256(byte[] bytes) =>
        $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}";
}
