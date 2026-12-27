using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Security;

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

    public FileSystemCourseRepository(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _coursesRoot = Path.Combine(Path.GetFullPath(dataDirectory), "Courses");
    }

    /// <summary>枚举已定稿或渐进可用的课程，排除尚未产生清单的暂存目录和目录链接。</summary>
    public IEnumerable<string> ListCourseIds() =>
        ListDirectories().Where(id => File.Exists(ResolveCourseFile(id, "course.json")));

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
                    if (run is { SourceIds.Count: > 0 } && run.EndReason != LearnFastDomainConstants.RunEndReasons.Completed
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

    private IEnumerable<string> ListDirectories()
    {
        if (!Directory.Exists(_coursesRoot)) yield break;
        var options = new EnumerationOptions { AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var directory in Directory.EnumerateDirectories(_coursesRoot, "*", options))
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

        // 若原文件哈希相对确认时刻已发生变化，自动把已确认页退回待检查（不变量 3）。
        if (source.ConfirmedRawSha256 is not null
            && !string.Equals(source.RawSha256, source.ConfirmedRawSha256, StringComparison.OrdinalIgnoreCase))
        {
            var invalidatedPages = source.Pages.Select(p =>
                p.Status == LearnFastDomainConstants.SourcePageStatuses.Confirmed
                    ? p with { Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck }
                    : p).ToList();
            return source with { Pages = invalidatedPages, ConfirmedRawSha256 = null };
        }

        return source;
    }

    public async Task SaveSourceAsync(string courseId, SourceManifestPayload source, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        PathSandbox.ValidateSafeIdentifier(source.SourceId, nameof(source.SourceId));
        var path = ResolveCourseFile(courseId, $"sources/{source.SourceId}/source.json");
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
        return res.Value ?? new ReviewsSnapshotPayload();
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
