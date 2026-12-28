using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using LearnFast.Core.Scheduling;
using LearnFast.Contracts.Phase3;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>
/// 基于数据目录 <c>Courses/&lt;courseId&gt;/</c> 的课程包仓储实现。
/// </summary>
/// <remarks>
/// 所有路径先经 <see cref="PathSandbox"/> 规范化防越界，所有 JSON 写入走 <see cref="AtomicJsonStore"/>
/// 并受 <c>schema_version</c> 防降级与基线哈希并发校验保护。
/// </remarks>
public sealed class FileSystemCourseRepository : ICourseRepository
{
    private readonly string _coursesRoot;
    private readonly SourceOriginalStore _originals = new();

    public FileSystemCourseRepository(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _coursesRoot = Path.Combine(Path.GetFullPath(dataDirectory), "Courses");
    }

    /// <summary>枚举已定稿或渐进可用的课程，排除尚未产生清单的暂存目录和目录链接。</summary>
    public IEnumerable<string> ListCourseIds() =>
        ListDirectories().Where(id => File.Exists(ResolveCourseFile(id, "course.json")));

    public IEnumerable<string> ListSourceIds(string courseId) =>
        ListDirectories(ResolveCourseFile(courseId, "sources"));

    /// <summary>只枚举宿主运行目录。半成品不作为正式课程打开，恢复必须由用户选择并重新批准。</summary>
    public async Task<IReadOnlyList<CookRunRecordPayload>> ListPendingRunsAsync(CancellationToken ct = default)
    {
        var pending = new List<CookRunRecordPayload>();
        foreach (var id in ListDirectories())
        {
            var path = ResolveCourseFile(id, "runs");
            if (!Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var directory in Directory.EnumerateDirectories(path, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                ct.ThrowIfCancellationRequested();
                var file = Path.Combine(directory, "run.json");
                if (!File.Exists(file) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) continue;
                try
                {
                    var run = (await AtomicJsonStore.ReadAsync(file, ContractsJsonContext.Default.CookRunRecordPayload, ct).ConfigureAwait(false)).Value;
                    if (run is { SourceIds.Count: > 0 } && !LearnFastDomainConstants.RunEndReasons.IsTerminal(run.EndReason)
                        && run.CourseId == id && run.RunId == Path.GetFileName(directory) && run.SchemaVersion <= LearnFastDomainConstants.CurrentCourseSchemaVersion)
                        pending.Add(run);
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException)
                {
                    // 已损坏的检查点不可恢复，不影响其余课程和运行记录的可见性。
                }
            }
        }
        return pending;
    }

    /// <summary>跨课程读取当日已知开销，包含尚未定稿的运行。调用方另从当前运行自身的账本恢复其开销。</summary>
    public async Task<decimal> ReadOtherRunCostsAsync(string date, string courseId, string runId, CancellationToken ct)
    {
        decimal sum = 0;
        foreach (var id in ListDirectories())
        {
            var path = ResolveCourseFile(id, "runs");
            if (!Directory.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) continue;
            foreach (var dir in Directory.EnumerateDirectories(path, "*", new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                if (id == courseId && Path.GetFileName(dir) == runId) continue;
                var file = Path.Combine(dir, "usage.json");
                if (!File.Exists(file) || File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint)) continue;
                var usage = (await AtomicJsonStore.ReadAsync(file, ContractsJsonContext.Default.CookUsageSummaryPayload, ct).ConfigureAwait(false)).Value;
                sum += usage?.DailyCosts.GetValueOrDefault(date) ?? 0;
            }
        }
        return sum;
    }

    private IEnumerable<string> ListDirectories(string? root = null)
    {
        root ??= _coursesRoot;
        if (!Directory.Exists(root)) yield break;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var directory in Directory.EnumerateDirectories(root, "*", options))
        {
            var id = Path.GetFileName(directory);
            if (id.StartsWith(".staging-", StringComparison.Ordinal) && Guid.TryParseExact(id.AsSpan(9), "N", out _)) continue;
            try { PathSandbox.ValidateSafeIdentifier(id, nameof(id)); }
            catch (ArgumentException) { continue; }
            yield return id;
        }
    }

    public async Task<CourseManifestPayload?> LoadManifestAsync(string courseId, CancellationToken cancellationToken = default)
    {
        var path = ResolveCourseFile(courseId, "course.json");
        var res = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.CourseManifestPayload, cancellationToken).ConfigureAwait(false);
        if (res.Value is { } manifest && (manifest.Id != courseId || !CourseValidator.IsReadableManifest(manifest)))
            throw new InvalidDataException("课程清单结构无效。");
        return res.Value;
    }

    public async Task SaveManifestAsync(CourseManifestPayload manifest, string? expectedBaselineHash = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var path = ResolveCourseFile(manifest.Id, "course.json");
        await AtomicJsonStore.WriteAsync(
            path,
            manifest,
            ContractsJsonContext.Default.CourseManifestPayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion,
            manifest.SchemaVersion,
            expectedBaselineHash,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<TopicFilePayload?> LoadTopicAsync(string courseId, string topicId, CancellationToken cancellationToken = default)
    {
        PathSandbox.ValidateSafeIdentifier(topicId, nameof(topicId));
        var path = ResolveCourseFile(courseId, $"topics/{topicId}.json");
        var res = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.TopicFilePayload, cancellationToken).ConfigureAwait(false);
        if (res.Value is { } topic && (topic.TopicId != topicId || !CourseValidator.IsReadableTopic(topic)))
            throw new InvalidDataException("主题文件结构无效。");
        return res.Value;
    }

    public async Task SaveTopicAsync(string courseId, TopicFilePayload topic, string? expectedBaselineHash = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(topic);
        PathSandbox.ValidateSafeIdentifier(topic.TopicId, nameof(topic.TopicId));
        var path = ResolveCourseFile(courseId, $"topics/{topic.TopicId}.json");
        await AtomicJsonStore.WriteAsync(
            path,
            topic,
            ContractsJsonContext.Default.TopicFilePayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion,
            topic.SchemaVersion,
            expectedBaselineHash,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<SourceManifestPayload?> LoadSourceAsync(string courseId, string sourceId, CancellationToken cancellationToken = default)
    {
        PathSandbox.ValidateSafeIdentifier(sourceId, nameof(sourceId));
        var path = ResolveCourseFile(courseId, $"sources/{sourceId}/source.json");
        var res = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.SourceManifestPayload, cancellationToken).ConfigureAwait(false);
        var source = res.Value;
        if (source is null)
        {
            return null;
        }

        if (source.SourceId != sourceId) throw new InvalidDataException("资料标识与目录不一致。");
        if (!await _originals.MatchesAsync(GetCourseDirectory(courseId), source, false, cancellationToken).ConfigureAwait(false))
            source = source with { OriginalUnavailable = true };
        source = Core.Chunking.SourceEvidence.InvalidateChangedSource(source);
        // 上一版可能包含后来撤销确认或删除的页面。允许用户恢复校对内容，绝不自动授权给检索和代理。
        return res.RecoveredFromBackup ? Core.Chunking.SourceEvidence.RequireReview(source) : source;
    }

    public async Task SaveSourceAsync(string courseId, SourceManifestPayload source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        PathSandbox.ValidateSafeIdentifier(source.SourceId, nameof(source.SourceId));
        var path = ResolveCourseFile(courseId, $"sources/{source.SourceId}/source.json");
        // 读取面板可能已打开很久。确认提交时绕开大文件缓存，避免刚换掉的原件得到旧页面的批准。
        if (source.OriginalUnavailable && source.Pages.Any(p => p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed))
            throw new SourceOriginalChangedException(source.SourceId);
        if ((source.Original is not null || source.CompanionSubtitle is not null) &&
            Core.Chunking.SourceEvidence.ConfirmedPages(source).Any() &&
            !await _originals.MatchesAsync(GetCourseDirectory(courseId), source, true, cancellationToken).ConfigureAwait(false))
            throw new SourceOriginalChangedException(source.SourceId);
        await AtomicJsonStore.WriteAsync(
            path,
            source,
            ContractsJsonContext.Default.SourceManifestPayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion,
            source.SchemaVersion,
            expectedBaselineHash: null,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ProgressPayload> LoadProgressAsync(string courseId, CancellationToken cancellationToken = default)
    {
        var path = ResolveCourseFile(courseId, "progress.json");
        var res = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.ProgressPayload, cancellationToken).ConfigureAwait(false);
        if (res.Value is not null && !LearningSnapshot.IsReadable(res.Value)) throw new InvalidDataException("学习进度结构无效。");
        return res.Value ?? new ProgressPayload();
    }

    public async Task SaveProgressAsync(string courseId, ProgressPayload progress, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(progress);
        var path = ResolveCourseFile(courseId, "progress.json");
        await AtomicJsonStore.WriteAsync(
            path,
            progress,
            ContractsJsonContext.Default.ProgressPayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion,
            progress.SchemaVersion,
            expectedBaselineHash: null,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<ReviewsSnapshotPayload> LoadReviewsAsync(string courseId, CancellationToken cancellationToken = default)
    {
        var path = ResolveCourseFile(courseId, "reviews.json");
        var res = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.ReviewsSnapshotPayload, cancellationToken).ConfigureAwait(false);
        if (res.Value is not null && !LearningSnapshot.IsReadable(res.Value)) throw new InvalidDataException("复习快照结构无效。");
        return res.Value ?? new ReviewsSnapshotPayload();
    }

    /// <summary>在调用方排空本课待写操作后读取日志。拟合不改写既有复习时间或日志。</summary>
    public async Task<FsrsFitResultPayload> FitReviewsAsync(string courseId, CancellationToken cancellationToken = default)
    {
        var path = ResolveCourseFile(courseId, "reviews.jsonl");
        var training = new FsrsParameterFitter.TrainingSet();
        if (File.Exists(path))
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await ReviewLogReader.ReadAsync(input, training.Add, cancellationToken).ConfigureAwait(false);
        }
        return training.Fit();
    }

    public async Task SaveReviewsAsync(
        string courseId,
        ReviewsSnapshotPayload reviews,
        ReviewLogEntryPayload? appendLog = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reviews);
        var snapshotPath = ResolveCourseFile(courseId, "reviews.json");
        await AtomicJsonStore.WriteAsync(
            snapshotPath,
            reviews,
            ContractsJsonContext.Default.ReviewsSnapshotPayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion,
            reviews.SchemaVersion,
            expectedBaselineHash: null,
            cancellationToken).ConfigureAwait(false);

        if (appendLog is not null)
        {
            var logPath = ResolveCourseFile(courseId, "reviews.jsonl");
            await AtomicJsonStore.AppendLineAsync(logPath, appendLog, ContractsJsonContext.Default.ReviewLogEntryPayload, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<ExamInstancePayload?> LoadExamAsync(string courseId, string examId, CancellationToken cancellationToken = default)
    {
        PathSandbox.ValidateSafeIdentifier(examId, nameof(examId));
        var path = ResolveCourseFile(courseId, $"exams/{examId}.json");
        var res = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.ExamInstancePayload, cancellationToken).ConfigureAwait(false);
        if (res.Value is { } exam && (exam.ExamId != examId || exam.CourseId != courseId || !LearningSnapshot.IsReadable(exam)))
            throw new InvalidDataException("模考编号与路径不一致或记录结构无效。");
        return res.Value;
    }

    public async Task SaveExamAsync(string courseId, ExamInstancePayload exam, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(exam);
        PathSandbox.ValidateSafeIdentifier(exam.ExamId, nameof(exam.ExamId));
        var path = ResolveCourseFile(courseId, $"exams/{exam.ExamId}.json");
        await AtomicJsonStore.WriteAsync(
            path,
            exam,
            ContractsJsonContext.Default.ExamInstancePayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion,
            exam.SchemaVersion,
            expectedBaselineHash: null,
            cancellationToken).ConfigureAwait(false);
    }

    public string CoursesDirectory => _coursesRoot;

    public string GetCourseDirectory(string courseId)
    {
        PathSandbox.ValidateSafeIdentifier(courseId, nameof(courseId));
        return PathSandbox.ResolveSafePath(_coursesRoot, courseId);
    }

    private string ResolveCourseFile(string courseId, string relativePath)
    {
        var courseDir = GetCourseDirectory(courseId);
        return PathSandbox.ResolveSafePath(courseDir, relativePath);
    }
}
