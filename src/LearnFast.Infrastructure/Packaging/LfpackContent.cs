using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Enhancers;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Persistence;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;

namespace LearnFast.Infrastructure.Packaging;

/// <summary>按清单解析可分享文件。导出只写解析结果，导入则要求压缩包与同一解析结果一一对应。</summary>
/// <remarks>交换只读主文件，不能用历史 .bak 补齐已删除的个人资料。仅导入时改写私有暂存区的身份与信任标记。</remarks>
internal sealed class LfpackContent
{
    private static ContractsJsonContext Json => ContractsJsonContext.Default;
    private static readonly EnumerationOptions Files = new() { AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = false };
    private readonly string _root;
    private readonly LfpackExportOptions _scope;
    private readonly LfpackWriter? _writer;
    private readonly Dictionary<string, LfpackEntryPayload>? _remaining;

    public LfpackContent(string root, LfpackExportOptions scope, LfpackWriter writer) =>
        (_root, _scope, _writer) = (root, scope, writer);

    public LfpackContent(string root, LfpackExportOptions scope, Dictionary<string, LfpackEntryPayload> declarations) =>
        (_root, _scope, _remaining) = (root, scope, declarations);

    public List<SourceManifestPayload> Sources { get; } = [];

    /// <summary>暂存前的路径形状检查。原件、页图和主题还须在读取实际清单后逐一核对引用。</summary>
    public static bool Allowed(string path, LfpackExportOptions scope)
    {
        var parts = path.Split('/');
        try
        {
            foreach (var part in parts) PathSandbox.ValidateSafeIdentifier(part, nameof(path));
        }
        catch (ArgumentException) { return false; }

        return parts switch
        {
            ["course.json"] => true,
            ["topics", var file] => file.EndsWith(".json", StringComparison.Ordinal),
            ["assets", var file] => IsAsset(file),
            ["sources", _, "source.json"] => scope.IncludeSources,
            ["sources", _, "pages" or "crops", var file] => scope.IncludeSources && file.EndsWith(".png", StringComparison.OrdinalIgnoreCase),
            ["sources", _, "raw", var file] => scope.IncludeSources && SourceFileFormats.Extensions.Contains(SourceFileFormats.Extension(file)),
            ["progress.json" or "reviews.json" or "reviews.jsonl"] => scope.IncludeProgress,
            ["exams", var file] => scope.IncludeProgress && file.EndsWith(".json", StringComparison.Ordinal),
            _ => false
        };
    }

    public static void CheckSchema(string path, int version)
    {
        if (version > LearnFastDomainConstants.CurrentCourseSchemaVersion)
            throw new SchemaVersionMismatchException(path, version, LearnFastDomainConstants.CurrentCourseSchemaVersion);
        if (version <= 0) throw new InvalidOperationException($"课程文件版本无效：{path}");
    }

    public async Task<CourseManifestPayload> ProcessAsync(string originalId, string targetId, CourseValidator validator, CancellationToken ct)
    {
        var manifest = await ProcessJsonAsync("course.json", Json.CourseManifestPayload, m => m.SchemaVersion, m =>
        {
            if (m.Id != originalId || !CourseValidator.IsReadableManifest(m))
                throw new InvalidDataException("课程清单结构或编号无效。");
            return m with { Id = targetId, Origin = _writer is null ? LearnFastDomainConstants.CourseOrigins.External : LearnFastDomainConstants.CourseOrigins.Local };
        }, ct).ConfigureAwait(false);

        foreach (var citation in manifest.Citations.Values)
            PathSandbox.ValidateSafeIdentifier(citation.SourceId, nameof(citation.SourceId));
        var evidence = manifest.Citations.Keys.ToHashSet(StringComparer.Ordinal);
        var ids = new CourseValidator.CourseIds();
        foreach (var summary in manifest.Topics)
        {
            ct.ThrowIfCancellationRequested();
            if (summary.File != $"topics/{summary.Id}.json") throw new InvalidOperationException("主题文件名与编号不符。");
            if (summary.Status == LearnFastDomainConstants.TopicStatuses.NeedsReview && !Exists(summary.File)) continue;
            var topic = await ProcessJsonAsync(summary.File, Json.TopicFilePayload, t => t.SchemaVersion, null, ct).ConfigureAwait(false);
            if (topic.TopicId != summary.Id) throw new InvalidOperationException("主题内容与编号不符。");
            var result = validator.ValidateNextTopic(manifest, topic, evidence, ids, preserveUnknownBlocks: true);
            if (!result.IsValid) throw new InvalidOperationException(result.Issues[0].Message);
        }
        if (_scope.IncludeSources) await ProcessSourcesAsync(ct).ConfigureAwait(false);
        if (_scope.IncludeProgress) await ProcessProgressAsync(originalId, targetId, ct).ConfigureAwait(false);
        if (manifest.CoverSha256 is { } cover)
            await ProcessBinaryAsync(CourseArtwork.RelativePath(cover), cover,
                (input, token) => CourseArtwork.ReadAsync(input, cover, token), ct).ConfigureAwait(false);
        foreach (var file in Names("assets").Where(file => IsAsset(file) && !CourseArtwork.IsCoverFile(file)))
            await ProcessBinaryAsync($"assets/{file}", null, ValidateAssetAsync, ct).ConfigureAwait(false);
        if (_remaining is { Count: > 0 })
            throw new InvalidOperationException($"课程包包含未引用的文件：{_remaining.Keys.First()}");
        return manifest;
    }

    private async Task ProcessSourcesAsync(CancellationToken ct)
    {
        foreach (var id in Names("sources", directories: true))
        {
            var relative = $"sources/{id}/source.json";
            if (!Exists(relative)) continue;
            var source = await ProcessJsonAsync(relative, Json.SourceManifestPayload, s => s.SchemaVersion, s =>
            {
                if (s.SourceId != id) throw new InvalidOperationException("资料编号与目录不一致。");
                s = SourceEvidence.InvalidateChangedSource(s);
                return _writer is null ? s with { TrustLevel = LearnFastDomainConstants.TrustLevels.ExternalUntrusted } : s;
            }, ct).ConfigureAwait(false);
            foreach (var (path, raw) in SourceOriginalStore.Files(source))
                await ProcessBinaryAsync(path, raw.Sha256, null, ct).ConfigureAwait(false);

            // 多个区域可能共享同一裁剪图。只复制实际被当前资料引用的图像。
            var images = new HashSet<string>(StringComparer.Ordinal);
            foreach (var page in source.Pages)
            {
                if (page.ImagePath is { } image)
                    images.Add(FileSystemIngestService.RelativePageImage(id, image));
                foreach (var figure in page.FigureRegions)
                    if (figure.CropPath is { } crop)
                        images.Add(FileSystemIngestService.RelativePageImage(id, crop, crop: true));
            }
            foreach (var image in images.Order(StringComparer.Ordinal))
                await ProcessBinaryAsync(image, null, static (stream, _) =>
                {
                    FileSystemIngestService.ValidatePageHeader(stream);
                    return Task.CompletedTask;
                }, ct).ConfigureAwait(false);
            if (_writer is null) Sources.Add(source);
        }
    }

    private async Task ProcessProgressAsync(string originalId, string targetId, CancellationToken ct)
    {
        if (Exists("progress.json"))
        {
            var progress = await ProcessJsonAsync("progress.json", Json.ProgressPayload, p => p.SchemaVersion, null, ct).ConfigureAwait(false);
            if (!LearningSnapshot.IsReadable(progress)) throw new InvalidDataException("学习进度结构无效。");
        }
        if (Exists("reviews.json"))
        {
            var reviews = await ProcessJsonAsync("reviews.json", Json.ReviewsSnapshotPayload, r => r.SchemaVersion, null, ct).ConfigureAwait(false);
            if (!LearningSnapshot.IsReadable(reviews)) throw new InvalidDataException("复习快照结构无效。");
        }
        if (Exists("reviews.jsonl"))
            await ProcessBinaryAsync("reviews.jsonl", null, static (stream, token) => ReviewLogReader.ReadAsync(stream, null, token), ct).ConfigureAwait(false);
        foreach (var name in Names("exams").Where(file => file.EndsWith(".json", StringComparison.Ordinal)))
        {
            await ProcessJsonAsync($"exams/{name}", Json.ExamInstancePayload, e => e.SchemaVersion, e =>
            {
                if (e.CourseId != originalId || e.ExamId != Path.GetFileNameWithoutExtension(name) || !LearningSnapshot.IsReadable(e))
                    throw new InvalidDataException("考试记录结构或编号无效。");
                return e with { CourseId = targetId };
            }, ct).ConfigureAwait(false);
        }
    }

    private IEnumerable<string> Names(string folder, bool directories = false)
    {
        var path = Path.Combine(_root, folder);
        if (!Directory.Exists(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) yield break;
        var paths = directories ? Directory.EnumerateDirectories(path, "*", Files) : Directory.EnumerateFiles(path, "*", Files);
        foreach (var item in paths.Order(StringComparer.Ordinal))
            yield return Path.GetFileName(item);
    }

    private bool Exists(string path) => File.Exists(PathSandbox.ResolveSafePath(_root, path));

    private FileStream Open(string path, string? sha = null)
    {
        if (!Allowed(path, _scope)) throw new InvalidOperationException($"不支持的课程文件路径：{path}");
        if (_remaining is not null && (!_remaining.Remove(path, out var entry) || entry.RelativePath != path ||
            (sha is not null && !sha.Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase))))
            throw new InvalidOperationException($"清单引用的文件缺失或摘要不符：{path}");
        var file = PathSandbox.ResolveSafePath(_root, path);
        if (!File.Exists(file)) throw new InvalidOperationException($"清单引用的文件缺失：{path}");
        var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (_writer is not null && stream.Length > LfpackArchiveService.DefaultMaxSingleEntryBytes)
        {
            stream.Dispose();
            throw new InvalidOperationException($"文件超过课程包单项上限，可关闭附带资料或学习进度后重试：{path}");
        }
        return stream;
    }

    private async Task<T> ProcessJsonAsync<T>(string path, JsonTypeInfo<T> info, Func<T, int> schema, Func<T, T>? project,
        CancellationToken ct) where T : class
    {
        T value;
        await using (var stream = Open(path))
        {
            value = await JsonSerializer.DeserializeAsync(stream, info, ct).ConfigureAwait(false)
                ?? throw new InvalidDataException($"课程包内 JSON 为空：{path}");
            CheckSchema(path, schema(value));
            if (project is null && _writer is not null)
            {
                // 未改写的文件从同一打开句柄归档，保留将来版本的扩展数据及原始序列化。
                stream.Position = 0;
                await _writer.AddAsync(path, stream, null, ct).ConfigureAwait(false);
            }
        }
        if (project is null) return value;
        value = project(value);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(value, info);
        if (_writer is not null) await _writer.AddBytesAsync(path, bytes, ct).ConfigureAwait(false);
        // 暂存目录尚未公开。直接写入可避免把外部包自报的本地信任等级留在 .bak 中。
        else await File.WriteAllBytesAsync(PathSandbox.ResolveSafePath(_root, path), bytes, ct).ConfigureAwait(false);
        return value;
    }

    private async Task ProcessBinaryAsync(string path, string? sha, Func<FileStream, CancellationToken, Task>? validate,
        CancellationToken ct)
    {
        await using var input = Open(path, sha);
        if (validate is not null) await validate(input, ct).ConfigureAwait(false);
        if (_writer is null) return;
        input.Position = 0;
        await _writer.AddAsync(path, input, sha, ct).ConfigureAwait(false);
    }

    private static bool IsAsset(string name) => SourceFileFormats.Extension(name) == "svg" ||
        SourceFileFormats.Matches(SourceFileFormats.Extension(name), LearnFastDomainConstants.SourceKinds.Image);

    private static async Task ValidateAssetAsync(FileStream stream, CancellationToken ct)
    {
        if (SourceFileFormats.Extension(stream.Name) == "svg")
        {
            if (stream.Length > SvgProfileLimits.Default.MaxInputBytes) throw new InvalidOperationException("SVG 素材超过大小上限。");
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, leaveOpen: true);
            var svg = SvgProfileValidator.Validate((await reader.ReadToEndAsync(ct).ConfigureAwait(false)).TrimStart('\uFEFF'));
            if (!svg.IsValid) throw new InvalidOperationException(svg.Issues[0].Message);
            return;
        }
        // 仅解读图像头，导入时不分配像素缓冲区。
        var header = new byte[Math.Min(stream.Length, 1024 * 1024)];
        await stream.ReadExactlyAsync(header, ct).ConfigureAwait(false);
        var extension = SourceFileFormats.Extension(stream.Name);
        // 共享格式白名单负责允许哪些扩展名，编解码器负责实际格式。仅 JPEG 的短后缀与原生枚举名称不同。
        if (!ImageCodecs.TryReadInfo(header, out var info) ||
            !Enum.TryParse<ImageFormat>(extension == "jpg" ? "jpeg" : extension, ignoreCase: true, out var expected)
            || info.Format != expected)
            throw new InvalidDataException("课程位图素材格式无效或与扩展名不符。");
        FileSystemIngestService.ValidatePageSize(info.Width, info.Height);
    }
}
