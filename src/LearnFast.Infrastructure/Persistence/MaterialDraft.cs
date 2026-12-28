using LearnFast.Contracts;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>读取期间独占的课程目录。读取失败或取消时只回收本次生成的目录，不影响已存在的课程。</summary>
/// <remarks>新课在进入检查后接管整个目录。追加资料则从这里预览，批准后一次移动单个资料目录，
/// 避免未同意的原件随目标课程导出，也不会让检索看到尚未写完的清单。</remarks>
public sealed class MaterialDraft : IDisposable
{
    private readonly FileSystemCourseRepository _repository;
    private bool _released;

    public MaterialDraft(FileSystemCourseRepository repository)
    {
        _repository = repository;
        var directory = _repository.GetCourseDirectory(Id);
        if (Directory.Exists(directory)) throw new IOException("资料暂存目录已存在。");
        Directory.CreateDirectory(directory);
    }

    public string Id { get; } = $"c-{Guid.NewGuid():N}";

    /// <summary>新课接管本次读取的文件。所有权转交后不能再追加到其他课程。</summary>
    public void KeepAsNewCourse()
    {
        ObjectDisposedException.ThrowIf(_released, this);
        _released = true;
    }

    /// <summary>只追加已确认的独立资料。原件及其同名字幕在转交前由仓储复核，目标下已有同名资料则拒绝覆盖。</summary>
    public async Task AttachAsync(string courseId, SourceManifestPayload source, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_released, this);
        if (courseId == Id || !SourceEvidence.IsReadable(source) || !SourceEvidence.ConfirmedPages(source, ct).Any())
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
