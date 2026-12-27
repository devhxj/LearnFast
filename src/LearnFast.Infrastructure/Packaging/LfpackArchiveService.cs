using System.Buffers;
using System.Collections.Frozen;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Packaging;

/// <summary>
/// <c>.lfpack</c> 封闭课程包导出与安全导入服务（二期 M2.4）。
/// </summary>
/// <remarks>
/// 导出严格按封闭清单打包，不含密钥、模型配置、<c>.git</c>、检索索引与 <c>tts-cache</c>，进度可选，且不传播 <c>origin: "external"</c>；
/// 导入强校验清单与各文件大小上限（防 ZIP 炸弹）、全部 JSON <c>schema_version</c>、全部 <c>.svg</c> 安全子集，拒绝路径穿越/符号链接/重名条目/覆盖已有课程，强制打上 <c>origin: "external"</c> 并原子落盘。
/// </remarks>
public sealed class LfpackArchiveService
{
    public const string ManifestEntryName = "lfpack_manifest.json";
    public const int DefaultMaxEntries = 1000;
    public const long DefaultMaxManifestBytes = 2L * 1024 * 1024;
    public const long DefaultMaxSingleEntryBytes = 50L * 1024 * 1024;
    public const long DefaultMaxTotalBytes = 200L * 1024 * 1024;

    private static readonly FrozenSet<string> ForbiddenExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".enc", ".dll", ".exe", ".ps1", ".bat", ".cmd", ".sh", ".js", ".vbs", ".tmp", ".bak", ".pdb"
    }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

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

        foreach (var file in Directory.EnumerateFiles(courseDir, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false
        }).OrderBy(f => f, StringComparer.Ordinal))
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
        try
        {
            await using (var fs = new FileStream(tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192, useAsync: true))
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
        }
        catch
        {
            if (File.Exists(tmpPath))
            {
                try { File.Delete(tmpPath); } catch { }
            }

            throw;
        }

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

        // 先对清单本身执行限流读取，防止恶意压缩炸弹在反序列化前耗尽内存。
        var manifestBytes = await ReadWithLimitAsync(manifestEntry, Math.Min(DefaultMaxManifestBytes, maxSingleEntryBytes), cancellationToken).ConfigureAwait(false);
        var packManifest = JsonSerializer.Deserialize(manifestBytes, ContractsJsonContext.Default.LfpackManifestPayload)
            ?? throw new InvalidOperationException("课程包清单损坏。");

        if (packManifest.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion)
        {
            throw new SchemaVersionMismatchException(lfpackPath, packManifest.SchemaVersion, LearnFastDomainConstants.CurrentCourseSchemaVersion);
        }

        ValidateArchiveEntrySafety(manifestEntry);
        var declared = new Dictionary<string, LfpackEntryPayload>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in packManifest.Entries)
        {
            if (!declared.TryAdd(item.RelativePath, item))
            {
                throw new InvalidOperationException($"课程包清单存在重复路径声明：{item.RelativePath}");
            }
        }

        var targetCourseId = BuildSafeImportedCourseId(packManifest.CourseId, newCourseId);
        PathSandbox.ValidateSafeIdentifier(targetCourseId, nameof(targetCourseId));
        var targetDir = _repository.GetCourseDirectory(targetCourseId);
        if (Directory.Exists(targetDir))
        {
            throw new InvalidOperationException($"目标课程目录已存在（{targetCourseId}），已拒绝覆盖现有本地课程。");
        }

        long totalBytesRead = manifestBytes.LongLength;
        var stagedFiles = new List<(string RelPath, byte[] Bytes)>();
        var seenZipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in zip.Entries)
        {
            if (string.Equals(entry.FullName, ManifestEntryName, StringComparison.OrdinalIgnoreCase))
            {
                if (!seenZipPaths.Add(ManifestEntryName))
                {
                    throw new InvalidOperationException("课程包包含重复清单条目 lfpack_manifest.json。");
                }

                continue;
            }

            ValidateArchiveEntrySafety(entry);
            var normalized = entry.FullName.Replace('\\', '/');
            if (!seenZipPaths.Add(normalized))
            {
                throw new InvalidOperationException($"课程包包含重复压缩条目：{normalized}");
            }

            if (!declared.Remove(normalized, out var expectedMeta) || expectedMeta.RelativePath != normalized)
            {
                throw new InvalidOperationException($"课程包包含未在封闭清单声明的文件：{normalized}");
            }

            if (!IsAllowedPackEntry(normalized, packManifest.IncludesProgress))
            {
                throw new InvalidOperationException($"课程包包含禁止导入的路径：{normalized}");
            }

            if (entry.Length != expectedMeta.SizeBytes)
                throw new InvalidOperationException($"课程包文件长度声明不一致：{normalized}");
            var bytes = await ReadWithLimitAsync(entry, Math.Min(maxSingleEntryBytes, maxTotalBytes - totalBytesRead), cancellationToken).ConfigureAwait(false);
            if (bytes.LongLength != expectedMeta.SizeBytes)
                throw new InvalidOperationException($"课程包文件实际长度不一致：{normalized}");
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

            if (normalized.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                var entrySchema = AtomicJsonStore.TryPeekSchemaVersion(bytes);
                if (entrySchema is { } ver && ver > LearnFastDomainConstants.CurrentCourseSchemaVersion)
                {
                    throw new SchemaVersionMismatchException(normalized, ver, LearnFastDomainConstants.CurrentCourseSchemaVersion);
                }
            }
            else if (normalized.EndsWith(".svg", StringComparison.OrdinalIgnoreCase))
            {
                var svgCheck = SvgProfileValidator.Validate(Encoding.UTF8.GetString(bytes));
                if (!svgCheck.IsValid)
                {
                    throw new InvalidOperationException($"课程包包含不安全的 SVG 资源 {normalized}：{svgCheck.Issues[0].Message}");
                }
            }

            stagedFiles.Add((normalized, bytes));
        }

        if (declared.Count != 0) throw new InvalidOperationException($"课程包缺少声明的文件：{declared.Keys.First()}");
        var courseFile = stagedFiles.FirstOrDefault(f => f.RelPath == "course.json");
        if (courseFile.Bytes is null)
        {
            throw new InvalidOperationException("课程包缺少 course.json。");
        }

        var rawManifest = JsonSerializer.Deserialize(courseFile.Bytes, ContractsJsonContext.Default.CourseManifestPayload)
            ?? throw new InvalidOperationException("course.json 解析失败。");

        if (rawManifest.Id != packManifest.CourseId) throw new InvalidOperationException("清单与课程编号不一致。");
        // 不变量 3：所有导入的课程包必须强制标记 origin = "external"。
        var importedManifest = rawManifest with
        {
            Id = targetCourseId,
            Origin = LearnFastDomainConstants.CourseOrigins.External
        };

        // 先落盘到临时暂存目录再整体原子移入目标课程目录，失败时彻底清理不留半成品目录。
        var parentRoot = Path.GetDirectoryName(targetDir)!;
        Directory.CreateDirectory(parentRoot);
        var stagingId = $".staging-{Guid.NewGuid():N}";
        var stagingDir = _repository.GetCourseDirectory(stagingId);
        Directory.CreateDirectory(stagingDir);
        try
        {
            foreach (var (rel, bytes) in stagedFiles)
            {
                if (string.Equals(rel, "course.json", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var absTarget = PathSandbox.ResolveSafePath(stagingDir, rel);
                var parent = Path.GetDirectoryName(absTarget);
                if (!string.IsNullOrEmpty(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                await File.WriteAllBytesAsync(absTarget, bytes, cancellationToken).ConfigureAwait(false);
            }

            // 所有可能失败的操作都在同一文件系统的暂存区完成。最终目录一旦可见就可直接打开。
            var sources = await ValidateStagingAsync(stagingId, importedManifest, cancellationToken).ConfigureAwait(false);
            if (_retrievalService is not null && sources.Count > 0)
                await _retrievalService.RebuildCourseIndexAsync(stagingId, sources, cancellationToken: cancellationToken).ConfigureAwait(false);
            await AtomicJsonStore.WriteAsync(Path.Combine(stagingDir, "course.json"), importedManifest,
                ContractsJsonContext.Default.CourseManifestPayload, LearnFastDomainConstants.CurrentCourseSchemaVersion,
                importedManifest.SchemaVersion, cancellationToken: cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(stagingDir, targetDir);
        }
        catch
        {
            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }

            throw;
        }

        return importedManifest;
    }

    /// <summary>使用正式仓储的加载规则读回暂存文件，外部来源不能沿用原机器的本地信任。</summary>
    private async Task<List<SourceManifestPayload>> ValidateStagingAsync(string stagingId, CourseManifestPayload manifest, CancellationToken ct)
    {
        var sources = new List<SourceManifestPayload>();
        var directory = Path.Combine(_repository.GetCourseDirectory(stagingId), "sources");
        if (Directory.Exists(directory))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "source.json", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
            {
                var id = Path.GetFileName(Path.GetDirectoryName(file))!;
                var source = await _repository.LoadSourceAsync(stagingId, id, ct).ConfigureAwait(false);
                if (file != Path.Combine(directory, id, "source.json") || source?.SourceId != id)
                    throw new InvalidOperationException($"资料路径与编号不一致：{id}");
                source = source with { TrustLevel = LearnFastDomainConstants.TrustLevels.ExternalUntrusted };
                await _repository.SaveSourceAsync(stagingId, source, ct).ConfigureAwait(false);
                sources.Add(source);
            }
        }

        // 分享包可以只带摘录而不带原始资料。引用必须在清单登记并有可用的来源编号和 quote。
        foreach (var citation in manifest.Citations.Values)
            PathSandbox.ValidateSafeIdentifier(citation.SourceId, nameof(citation.SourceId));
        var evidence = manifest.Citations.Keys.ToHashSet(StringComparer.Ordinal);
        var ids = new CourseValidator.CourseIds();
        var topics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // 共享包可以是只有闪卡的卡组。教学内容仍通过与做熟阶段相同的引用、题目和 SVG 校验。
        var validator = new CourseValidator(new GradingEngine(), CourseScaleLimits.Default with { MinExercises = 0, MinCards = 0 });
        foreach (var item in manifest.Topics)
        {
            if (!topics.Add(item.Id) || item.File != $"topics/{item.Id}.json")
                throw new InvalidOperationException($"主题路径或编号重复：{item.Id}");
            var topic = await _repository.LoadTopicAsync(stagingId, item.Id, ct).ConfigureAwait(false);
            if (topic is null && item.Status == LearnFastDomainConstants.TopicStatuses.NeedsReview) continue;
            if (topic is null || topic.TopicId != item.Id) throw new InvalidOperationException($"主题文件缺失或编号不一致：{item.Id}");
            var result = validator.ValidateNextTopic(manifest, topic, evidence, ids, preserveUnknownBlocks: true);
            if (!result.IsValid) throw new InvalidOperationException(result.Issues[0].Message);
        }
        return sources;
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

    private static string BuildSafeImportedCourseId(string? rawCourseId, string? explicitCourseId)
    {
        if (!string.IsNullOrWhiteSpace(explicitCourseId))
        {
            return explicitCourseId.Trim();
        }

        // 先截断前缀再拼接随机后缀，确保长 CourseId 绝不会截掉随机段导致与已有本地课程冲突。
        var cleaned = new string((rawCourseId ?? "course").Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_').ToArray());
        if (string.IsNullOrEmpty(cleaned))
        {
            cleaned = "course";
        }

        var prefix = cleaned.Length > 20 ? cleaned[..20] : cleaned;
        return $"{prefix}-imp-{Guid.NewGuid():N}"[..(prefix.Length + 13)];
    }

    private static async Task<byte[]> ReadWithLimitAsync(ZipArchiveEntry entry, long maxBytes, CancellationToken ct)
    {
        await using var es = entry.Open();
        using var ms = new MemoryStream();
        var buffer = ArrayPool<byte>.Shared.Rent(8192);
        try
        {
            long total = 0;
            int read;
            while ((read = await es.ReadAsync(buffer.AsMemory(0, 8192), ct).ConfigureAwait(false)) > 0)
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
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    private static string ComputeSha256(byte[] bytes) =>
        $"sha256:{Convert.ToHexStringLower(SHA256.HashData(bytes))}";
}
