using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>读取期间独占的课程目录。读取失败或取消时只回收本次生成的目录，不影响已存在的课程。</summary>
/// <remarks>新课在进入检查后接管整个目录。追加资料则从这里预览，批准后一次移动单个资料目录，
/// 避免未同意的原件随目标课程导出，也不会让检索看到尚未写完的清单。</remarks>
public sealed class MaterialDraft : IDisposable
{
    private const string CoursePrefix = "c-";
    private const string RunPrefix = "run-";
    private readonly FileSystemCourseRepository _repository;
    private bool _released;
    private string? _reviewPath;

    public MaterialDraft(FileSystemCourseRepository repository)
    {
        _repository = repository;
        var directory = _repository.GetCourseDirectory(Id);
        if (Directory.Exists(directory)) throw new IOException("资料暂存目录已存在。");
        Directory.CreateDirectory(directory);
    }

    public string Id { get; } = $"{CoursePrefix}{Guid.NewGuid():N}";
    /// <summary>随新课检查入口交给界面。旧课追加不建立独立的检查版本。</summary>
    public SourceFileVersions? ReviewVersions { get; private set; }

    internal static bool OwnsIdentifiers(CookRunRecordPayload run)
    {
        return Generated(run.CourseId, CoursePrefix) && Generated(run.RunId, RunPrefix);

        static bool Generated(string? id, string prefix) =>
            id?.StartsWith(prefix, StringComparison.Ordinal) == true && Guid.TryParseExact(id.AsSpan(prefix.Length), "N", out _);
    }

    /// <summary>所有资料已写完后才发布检查入口。界面接收前仍由本次读取负责清理，追加录音不创建独立入口。</summary>
    public async Task<CookRunRecordPayload> PrepareReviewAsync(IReadOnlyList<SourceManifestPayload> sources,
        string scaleTier, DateOnly? examDate, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_released, this);
        if (_reviewPath is not null || sources.Count == 0 || sources.Any(s => !SourceEvidence.IsReadable(s)))
            throw new InvalidOperationException("检查草稿已建立或资料不可用。");
        var first = sources.First();
        var run = new CookRunRecordPayload
        {
            CourseId = Id, RunId = $"{RunPrefix}{Guid.NewGuid():N}", ScaleTier = scaleTier, ExamDate = examDate,
            EndReason = LearnFastDomainConstants.RunEndReasons.AwaitingSourceReview,
            SourceIds = sources.Select(s => s.SourceId).ToArray(),
            SourceReview = new(first.Title, first.SourceId, first.Pages.FirstOrDefault()?.PageNumber ?? 1, DateTimeOffset.UtcNow)
        };
        if (!SourceReviewStore.IsConsistent(run)) throw new InvalidDataException("读取检查记录无效。");
        ReviewVersions = SourceFileVersions.Created(sources);
        foreach (var id in run.SourceIds)
            if (!File.Exists(PathSandbox.ResolveSafePath(_repository.GetCourseDirectory(Id), $"sources/{id}/source.json")))
                throw new InvalidDataException("资料尚未保存。");
        run = run with
        {
            ReviewFileHashes = ReviewVersions.Snapshot(),
            ReviewAttachments = await SourceReviewStore.CaptureAttachmentsAsync(
                _repository.GetCourseDirectory(Id), sources, ct).ConfigureAwait(false)
        };
        // 接收前只写临时文件，库枚举不会看到取消中的资料。接收时只需一次同目录重命名。
        _reviewPath = CookRunSnapshot.RecordPath(_repository, run);
        await AtomicJsonStore.CreateAsync(_reviewPath + ".pending", run,
            ContractsJsonContext.Default.CookRunRecordPayload, ct).ConfigureAwait(false);
        return run;
    }

    /// <summary>新课接管本次读取的文件。所有权转交后不能再追加到其他课程。</summary>
    public void KeepAsNewCourse()
    {
        ObjectDisposedException.ThrowIf(_released, this);
        if (_reviewPath is null) throw new InvalidOperationException("读取检查尚未准备完成。");
        File.Move(_reviewPath + ".pending", _reviewPath);
        _released = true;
    }

    /// <summary>只追加已确认的独立资料。原件及其同名字幕在转交前由仓储复核，目标下已有同名资料则拒绝覆盖。</summary>
    public async Task AttachAsync(string courseId, SourceManifestPayload source, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_released, this);
        if (_reviewPath is not null || courseId == Id || !SourceEvidence.IsReadable(source) || !SourceEvidence.ConfirmedPages(source, ct).Any())
            throw new InvalidDataException("课程或已确认资料不可用。");
        PathSandbox.ValidateSafeIdentifier(source.SourceId, nameof(source.SourceId));
        var path = $"sources/{source.SourceId}";
        var from = PathSandbox.ResolveSafePath(_repository.GetCourseDirectory(Id), path);
        var to = PathSandbox.ResolveSafePath(_repository.GetCourseDirectory(courseId), path);
        if (!Directory.Exists(from)) throw new DirectoryNotFoundException(source.SourceId);
        await _repository.SaveSourceAsync(Id, source, ct).ConfigureAwait(false);
        // 用户校对录音期间，目标课程可能已在新版应用中升级。原件复核结束后再检查目标清单。
        var course = await _repository.LoadManifestAsync(courseId, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException("找不到要追加资料的课程。");
        if (course.SchemaVersion > LearnFastDomainConstants.CurrentCourseSchemaVersion)
            throw new SchemaVersionMismatchException(Path.Combine(_repository.GetCourseDirectory(courseId), "course.json"),
                course.SchemaVersion, LearnFastDomainConstants.CurrentCourseSchemaVersion);
        ct.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        Directory.Move(from, to);
        Dispose();
    }

    public void Dispose()
    {
        if (_released) return;
        _released = true;
        try { Directory.Delete(_repository.GetCourseDirectory(Id), recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            // 清理失败不掩盖读取错误。没有 course.json 的暂存目录不会被当作课程枚举。
        }
    }
}
