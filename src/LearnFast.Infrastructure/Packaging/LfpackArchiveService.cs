using System.IO.Compression;
using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using LearnFast.Core.Grading;
using LearnFast.Infrastructure.Persistence;

namespace LearnFast.Infrastructure.Packaging;

/// <summary>只交换课程清单可达的教学数据及用户选定的附加数据。索引在本机重建。</summary>
/// <remarks>导出先写同目录临时文件，导入先在课程根目录创建不可见的独立暂存区。只有全部校验和建索引成功才发布。</remarks>
public sealed class LfpackArchiveService
{
    public const string ManifestEntryName = "lfpack_manifest.json";
    public const int DefaultMaxEntries = 1000;
    public const long DefaultMaxManifestBytes = 2L * 1024 * 1024;
    public const long DefaultMaxSingleEntryBytes = 50L * 1024 * 1024;
    public const long DefaultMaxTotalBytes = 200L * 1024 * 1024;

    private readonly ICourseRepository _repository;
    private readonly IRetrievalService? _retrievalService;

    private readonly ExportFileStore _exports;
    private readonly CourseValidator _validator;

    public LfpackArchiveService(ICourseRepository repository, IRetrievalService? retrievalService = null,
        ExportFileStore? exports = null, CourseValidator? validator = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
        _validator = validator?.ForExistingCourses() ?? new(new GradingEngine(), CourseScaleLimits.Existing);
        _exports = exports ?? new ExportFileStore(repository);
        _retrievalService = retrievalService;
    }

    /// <summary>兼容首版调用方的完整课程包。桌面分享显式传入用户选择的范围。</summary>
    public Task<LfpackManifestPayload> ExportAsync(string courseId, string outputPath, bool includeProgress = false,
        DateTimeOffset? utcNow = null, CancellationToken cancellationToken = default) =>
        ExportAsync(courseId, outputPath, new LfpackExportOptions(true, includeProgress), utcNow, cancellationToken);

    /// <summary>逐文件校验并压缩，旧导出文件在最终替换前保持完整。</summary>
    public async Task<LfpackManifestPayload> ExportAsync(string courseId, string outputPath, LfpackExportOptions options,
        DateTimeOffset? utcNow = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var directory = _repository.GetCourseDirectory(courseId);
        return await _exports.WriteAsync(outputPath, async (stream, token) =>
        {
            LfpackManifestPayload pack;
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
            {
                var writer = new LfpackWriter(zip, new(DefaultMaxEntries, DefaultMaxSingleEntryBytes, DefaultMaxTotalBytes));
                var content = new LfpackContent(directory, options, writer);
                var manifest = await content.ProcessAsync(courseId, courseId, _validator, token).ConfigureAwait(false);
                pack = new()
                {
                    CourseId = manifest.Id, Title = manifest.Title, IncludesProgress = options.IncludeProgress,
                    IncludesSources = options.IncludeSources, CreatedAtUtc = utcNow ?? DateTimeOffset.UtcNow, Entries = writer.Entries
                };
                await writer.AddBytesAsync(ManifestEntryName,
                    JsonSerializer.SerializeToUtf8Bytes(pack, ContractsJsonContext.Default.LfpackManifestPayload), token)
                    .ConfigureAwait(false);
            }
            return pack;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>校验清单和文件，标记外部来源并映射新课程编号。失败或中途取消不覆盖既有课程。</summary>
    public async Task<CourseManifestPayload> ImportAsync(string lfpackPath, string? newCourseId = null,
        int maxEntries = DefaultMaxEntries, long maxSingleEntryBytes = DefaultMaxSingleEntryBytes,
        long maxTotalBytes = DefaultMaxTotalBytes, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await using var fs = File.OpenRead(lfpackPath);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Read);
        if (zip.Entries.Count == 0 || zip.Entries.Count > maxEntries)
            throw new InvalidOperationException($"课程包条目数量越界（{zip.Entries.Count}，上限 {maxEntries}）。");
        var manifestEntry = zip.GetEntry(ManifestEntryName) ?? throw new InvalidOperationException("课程包缺少封闭清单。");
        ValidateFile(manifestEntry);
        var transfer = new LfpackTransfer(maxEntries, maxSingleEntryBytes, maxTotalBytes);
        var pack = await transfer.ReadManifestAsync(manifestEntry, cancellationToken).ConfigureAwait(false);
        LfpackContent.CheckSchema(lfpackPath, pack.SchemaVersion);
        if (pack.FormatVersion != 1 || string.IsNullOrWhiteSpace(pack.CourseId) || pack.Title is null ||
            pack.Entries is null || pack.Entries.Count != zip.Entries.Count - 1)
            throw new InvalidOperationException("课程包清单格式、课程信息或条目数无效。");
        PathSandbox.ValidateSafeIdentifier(pack.CourseId, nameof(pack.CourseId));
        var options = new LfpackExportOptions(pack.IncludesSources ?? true, pack.IncludesProgress);
        var declared = new Dictionary<string, LfpackEntryPayload>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in pack.Entries)
        {
            if (item is null || string.IsNullOrWhiteSpace(item.RelativePath) || !LfpackContent.Allowed(item.RelativePath, options) ||
                item.SizeBytes < 0 || item.Sha256 is not { Length: 71 } hash || !hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                || hash.AsSpan(7).ContainsAnyExcept("0123456789abcdefABCDEF") || !declared.TryAdd(item.RelativePath, item))
                throw new InvalidOperationException("课程包存在非法或重复的条目声明。");
        }
        if (!declared.ContainsKey("course.json")) throw new InvalidOperationException("课程包缺少 course.json。");

        var targetId = BuildSafeImportedCourseId(pack.CourseId, newCourseId);
        var targetDir = _repository.GetCourseDirectory(targetId);
        if (Directory.Exists(targetDir)) throw new InvalidOperationException("目标课程已存在，已拒绝覆盖。");
        var stagingId = $".staging-{Guid.NewGuid():N}";
        var staging = _repository.GetCourseDirectory(stagingId);
        Directory.CreateDirectory(staging);
        try
        {
            foreach (var entry in zip.Entries)
            {
                if (entry == manifestEntry) continue;
                ValidateFile(entry);
                var name = entry.FullName;
                if (!declared.TryGetValue(name, out var expected) || expected.RelativePath != name || expected.SizeBytes != entry.Length)
                    throw new InvalidOperationException($"文件路径或大小与声明不一致：{name}");
                transfer.Check(name, entry.Length);
                var file = PathSandbox.ResolveSafePath(staging, name);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                if (File.Exists(file)) throw new InvalidOperationException($"课程包内有重复文件：{name}");
                await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true);
                await using var input = entry.Open();
                await transfer.CopyAsync(name, input, output, entry.Length, expected.Sha256, cancellationToken).ConfigureAwait(false);
            }

            var content = new LfpackContent(staging, options, declared);
            var manifest = await content.ProcessAsync(pack.CourseId, targetId, _validator, cancellationToken).ConfigureAwait(false);
            if (manifest.Title != pack.Title) throw new InvalidOperationException("清单与课程名称不一致。");
            if (_retrievalService is not null && content.Sources.Count != 0)
                await _retrievalService.RebuildCourseIndexAsync(stagingId, content.Sources, cancellationToken: cancellationToken)
                    .ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            Directory.Move(staging, targetDir);
            return manifest;
        }
        catch
        {
            try { Directory.Delete(staging, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* 不掩盖校验或索引失败。 */ }
            throw;
        }
    }

    private static void ValidateFile(ZipArchiveEntry entry)
    {
        // ZIP 仅允许普通文件。DOS 目录/重解析点和 Unix 特殊文件均不映射到课程目录。
        var unixType = (entry.ExternalAttributes >> 16) & 0xF000;
        if (unixType is not (0 or 0x8000) ||
            (entry.ExternalAttributes & (int)(FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidOperationException($"拒绝非普通文件：{entry.FullName}");
    }

    private static string BuildSafeImportedCourseId(string rawId, string? requestedId)
    {
        if (!string.IsNullOrWhiteSpace(requestedId)) return requestedId.Trim();
        var prefix = new string(rawId.Where(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_').Take(20).ToArray());
        if (prefix.Length == 0) prefix = "course";
        return $"{prefix}-imp-{Guid.NewGuid():N}"[..(prefix.Length + 13)];
    }
}
