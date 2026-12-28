using System.Security.Cryptography;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Chunking;
using LearnFast.Core.Security;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Ingest;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>一次保存的实际检查点。原件变化的资料已保留校对、撤销确认，界面须同步撤销并阻止本次规划。</summary>
public sealed record SourceReviewSave(CookRunRecordPayload Record, IReadOnlyList<string> ChangedOriginals);

/// <summary>管理只读入资料、尚未开始规划的新课。生成流程接管同一运行号后，旧的保存和放弃操作均失效。</summary>
public static class SourceReviewStore
{
    private static ContractsJsonContext Json => ContractsJsonContext.Default;

    internal static bool IsConsistent(CookRunRecordPayload run)
    {
        if (run.EndReason != EndReasons.AwaitingSourceReview) return run.SourceReview is null && run.ReviewAttachments is null && run.ReviewFileHashes is null &&
            (run.SourceEdits is null || run.SourceEdits is { PageNumber: > 0, SourceId.Length: > 0, Revision: >= 0 } edit &&
                run.SourceIds.Contains(edit.SourceId, StringComparer.Ordinal) && !run.OutlineApproved);
        if (run.SourceEdits is not null) return false;
        if (run is not { SchemaVersion: LearnFastDomainConstants.CurrentCourseSchemaVersion, ApprovedOutline: null, OutlineEdits: null,
                OutlineApproved: false, CoverSha256: null, UnitReuseKeys.Count: 0, UnitStatuses.Count: 0, SourceIds.Count: > 0,
                SourceReview: { Title: not null, SourceId.Length: > 0, PageNumber: > 0, Revision: >= 0 } cursor } ||
            !MaterialDraft.OwnsIdentifiers(run) || cursor.SavedAtUtc == default ||
            !CourseScaleProfile.All.Any(profile => profile.Tier == run.ScaleTier)) return false;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in run.SourceIds)
        {
            try { PathSandbox.ValidateSafeIdentifier(id, nameof(id)); }
            catch (ArgumentException) { return false; }
            if (!ids.Add(id)) return false;
        }
        return ids.Contains(cursor.SourceId) && (run.ReviewFileHashes is null || ids.SetEquals(run.ReviewFileHashes.Keys)) &&
            (run.ReviewAttachments is null ||
            run.ReviewAttachments.All(entry => ids.Contains(entry.Key) && entry.Value?.CropHashes is not null));
    }

    /// <summary>页图随页保留。只有原件、伴随字幕和图示可被解除引用，原件和字幕已有摘要。</summary>
    internal static async Task<IReadOnlyDictionary<string, SourceReviewAttachments>?> CaptureAttachmentsAsync(
        string directory, IReadOnlyList<SourceManifestPayload> sources, CancellationToken ct)
    {
        var result = new Dictionary<string, SourceReviewAttachments>(StringComparer.Ordinal);
        foreach (var source in sources)
        {
            var crops = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var figure in source.Pages.SelectMany(page => page.FigureRegions))
            {
                if (figure.CropPath is not { } crop || crops.ContainsKey(crop)) continue;
                var relative = FileSystemIngestService.RelativePageImage(source.SourceId, crop, crop: true);
                crops.Add(crop, await DigestAsync(PathSandbox.ResolveSafePath(directory, relative), ct).ConfigureAwait(false));
            }
            if (source.Original is not null || crops.Count > 0)
                result.Add(source.SourceId, new(source.Original, source.CompanionSubtitle, crops));
        }
        return result.Count > 0 ? result : null;
    }

    private static async Task<string> DigestAsync(string path, CancellationToken ct)
    {
        await using var stream = LocalFile.OpenRead(path);
        return $"sha256:{Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, ct).ConfigureAwait(false))}";
    }

    internal static bool HasCourse(string directory) =>
        File.Exists(Path.Combine(directory, "course.json")) || File.Exists(Path.Combine(directory, "course.json.bak"));

    /// <summary>规划与草稿保存共用版本检查。主文件必须仍属于调用者刚才确认的检查会话。</summary>
    internal static bool Matches(AtomicReadResult<CookRunRecordPayload> read, string directory,
        string courseId, string runId, SourceReviewBookmark? expected, IEnumerable<string> ids) =>
        expected is not null && read is { RecoveredFromBackup: false, ContentHash: not null, Value: { } stored } &&
        stored.CourseId == courseId && stored.RunId == runId && stored.SourceReview == expected &&
        stored.EndReason == EndReasons.AwaitingSourceReview && IsConsistent(stored) &&
        stored.SourceIds.SequenceEqual(ids, StringComparer.Ordinal) && !HasCourse(directory);

    /// <summary>只写本次改动的资料，最后提交位置和修订号。规划在移交时独立复核所有已确认的原件。</summary>
    public static async Task<SourceReviewSave> SaveAsync(FileSystemCourseRepository repository, CookRunRecordPayload expected,
        IReadOnlyList<SourceManifestPayload> changes, string sourceId, int pageNumber, CancellationToken ct = default,
        SourceFileVersions? versions = null)
    {
        using var mutation = CourseMutation.Enter(repository.GetCourseDirectory(expected.CourseId));
        var (path, stored, hash) = await CheckDraftAsync(repository, expected, ct).ConfigureAwait(false);
        var cursor = stored.SourceReview!;
        var next = stored with
        {
            SourceReview = cursor with
            {
                SourceId = sourceId, PageNumber = pageNumber, SavedAtUtc = DateTimeOffset.UtcNow, Revision = checked(cursor.Revision + 1)
            }
        };
        if (!IsConsistent(next)) throw new InvalidDataException("资料不属于本次检查。");
        var hashes = stored.ReviewFileHashes is null ? null : new Dictionary<string, string>(stored.ReviewFileHashes, StringComparer.Ordinal);
        var unavailable = await SaveSourcesAsync(repository, next, changes, versions, ct, hashes).ConfigureAwait(false);
        next = next with { ReviewFileHashes = hashes };
        await AtomicJsonStore.WriteAsync(path, next, Json.CookRunRecordPayload, LearnFastDomainConstants.CurrentCourseSchemaVersion,
            stored.SchemaVersion, hash, ct).ConfigureAwait(false);
        return new(next, unavailable);
    }

    /// <summary>已经开始过规划后，校对仍须保存。保留原规划和大纲输入，但已有批准不能跨越资料变更。</summary>
    public static async Task<(CookRunSnapshot Snapshot, IReadOnlyList<string> Unavailable)> SaveCorrectionsAsync(
        FileSystemCourseRepository repository, CookRunSnapshot expected, SourceFileVersions versions,
        IReadOnlyList<SourceManifestPayload> changes, string sourceId, int pageNumber, CancellationToken ct = default)
    {
        var run = expected.Record;
        using var mutation = CourseMutation.Enter(repository.GetCourseDirectory(run.CourseId));
        var path = CookRunSnapshot.RecordPath(repository, run);
        var read = await AtomicJsonStore.ReadAsync(path, Json.CookRunRecordPayload, ct).ConfigureAwait(false);
        CookRunSnapshot.AssertCurrent(read, run.CourseId, run.RunId, expected.ContentHash);
        var stored = read.Value!;
        if (stored.SourceReview is not null || !stored.SourceIds.Contains(sourceId, StringComparer.Ordinal) || pageNumber < 1)
            throw new CookRunChangedException();
        var next = stored with
        {
            OutlineApproved = false,
            SourceEdits = new(stored.ApprovedOutline?.CourseTitle ?? "", sourceId, pageNumber, DateTimeOffset.UtcNow,
                checked((stored.SourceEdits?.Revision ?? 0) + 1))
        };
        var unavailable = await SaveSourcesAsync(repository, next, changes, versions, ct).ConfigureAwait(false);
        var hash = await AtomicJsonStore.WriteAsync(path, next, Json.CookRunRecordPayload,
            LearnFastDomainConstants.CurrentCourseSchemaVersion, stored.SchemaVersion, expected.ContentHash, ct).ConfigureAwait(false);
        return (new(next, hash), unavailable);
    }

    private static async Task<IReadOnlyList<string>> SaveSourcesAsync(FileSystemCourseRepository repository, CookRunRecordPayload stored,
        IReadOnlyList<SourceManifestPayload> changes, SourceFileVersions? versions, CancellationToken ct,
        Dictionary<string, string>? reviewHashes = null)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        if (changes.Any(s => !SourceEvidence.IsReadable(s) || !changed.Add(s.SourceId)
            || !stored.SourceIds.Contains(s.SourceId, StringComparer.Ordinal)))
            throw new InvalidDataException("资料不属于本次检查。");

        // 先检查整批清单，再写任何一份。不能用旧窗口的内存快照重建已经丢失、损坏或升级的资料主文件。
        var directory = repository.GetCourseDirectory(stored.CourseId);
        var baselines = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var source in changes)
        {
            var (_, baseline) = await CheckSourceAsync(directory, source.SourceId, backup: false, ct).ConfigureAwait(false);
            versions?.AssertCurrent(source.SourceId, baseline);
            if (versions is null && reviewHashes is not null && reviewHashes[source.SourceId] != baseline)
                throw new CookRunChangedException();
            baselines.Add(source.SourceId, baseline);
        }
        List<string> unavailable = [];
        foreach (var source in changes)
        {
            var baseline = baselines[source.SourceId];
            string hash;
            try { hash = await repository.SaveSourceAsync(stored.CourseId, source, baseline, ct).ConfigureAwait(false); }
            catch (SourceOriginalChangedException)
            {
                // 同一批其余资料也可能包含尚未保存的输入。放回原件后仍须重新确认，不能恢复此前的批准。
                hash = await repository.SaveSourceAsync(stored.CourseId, SourceEvidence.RequireReview(source), baseline, ct).ConfigureAwait(false);
                unavailable.Add(source.SourceId);
            }
            versions?.Record(source.SourceId, hash);
            if (reviewHashes is not null) reviewHashes[source.SourceId] = hash;
        }
        return unavailable;
    }

    /// <summary>只在明确确认后丢弃本次新建的资料副本。已开始规划、有额外文件或归属不明的目录不得删除。</summary>
    public static async Task DiscardAsync(FileSystemCourseRepository repository, CookRunRecordPayload expected,
        CancellationToken ct = default)
    {
        var directory = repository.GetCourseDirectory(expected.CourseId);
        using var mutation = CourseMutation.Enter(directory);
        var (path, stored, _) = await CheckDraftAsync(repository, expected, ct).ConfigureAwait(false);
        var files = new HashSet<string>(StringComparer.Ordinal) { $"runs/{stored.RunId}/run.json" };
        var digests = new Dictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(path + ".bak"))
        {
            var backup = await AtomicJsonStore.ReadAsync(path + ".bak", Json.CookRunRecordPayload, ct).ConfigureAwait(false);
            if (backup.Value is not { SourceReview: not null } prior || !IsConsistent(prior) ||
                prior.CourseId != stored.CourseId || prior.RunId != stored.RunId ||
                !prior.SourceIds.SequenceEqual(stored.SourceIds, StringComparer.Ordinal)) throw Unexpected();
            files.Add($"runs/{stored.RunId}/run.json.bak");
        }
        foreach (var id in stored.SourceIds)
        {
            var primary = $"sources/{id}/source.json";
            var (source, hash) = await CheckSourceAsync(directory, id, backup: false, ct).ConfigureAwait(false);
            if (stored.ReviewFileHashes is { } known && known[id] != hash) throw new CookRunChangedException();
            Include(primary, source);
            if (File.Exists(PathSandbox.ResolveSafePath(directory, primary + ".bak")))
                Include(primary + ".bak", (await CheckSourceAsync(directory, id, backup: true, ct).ConfigureAwait(false)).Source);
            if (stored.ReviewAttachments?.GetValueOrDefault(id) is not { } initial) continue;
            // 编辑可能已轮换掉主清单和备份中的最后一个引用。仍用原件和裁剪图各自的路径规则解析。
            IncludeOriginals(source with { Original = initial.Original, CompanionSubtitle = initial.CompanionSubtitle });
            foreach (var (crop, digest) in initial.CropHashes)
            {
                var relative = FileSystemIngestService.RelativePageImage(id, crop, crop: true);
                files.Add(relative);
                digests.Add(relative, digest);
            }
        }

        // 自顶向下核对每层，禁止跟随链接。目录名也必须来自清单，不能把任意子目录当作应用数据回收。
        var folders = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
            for (var i = file.IndexOf('/'); i >= 0; i = file.IndexOf('/', i + 1))
                folders.Add(file[..i]);
        var identities = new Dictionary<string, LocalFile.Identity>(StringComparer.Ordinal);
        VerifyDirectory(directory, "");
        foreach (var (file, digest) in digests)
        {
            if (!identities.ContainsKey(file)) continue;
            var actual = await DigestAsync(PathSandbox.ResolveSafePath(directory, file), ct).ConfigureAwait(false);
            if (actual != digest) throw Unexpected();
        }
        ct.ThrowIfCancellationRequested();
        // 同卷移出课程库后只删已核对的文件，末尾禁止递归删除，以免误删核对之后新放入的文件。
        var removed = PathSandbox.ResolveSafePath(repository.CoursesDirectory, $".staging-{Guid.NewGuid():N}");
        Directory.Move(directory, removed);
        foreach (var (file, identity) in identities)
        {
            var target = PathSandbox.ResolveSafePath(removed, file);
            if (!LocalFile.TryIdentify(target, out var actual) || actual != identity) throw Unexpected();
            File.Delete(target);
        }
        foreach (var folder in folders.OrderByDescending(name => name.Length))
        {
            var target = PathSandbox.ResolveSafePath(removed, folder);
            if (Directory.Exists(target)) Directory.Delete(target);
        }
        Directory.Delete(removed);

        void Include(string relative, SourceManifestPayload source)
        {
            files.Add(relative);
            IncludeOriginals(source);
            files.UnionWith(FileSystemIngestService.ReferencedImages(source));
        }

        void IncludeOriginals(SourceManifestPayload source)
        {
            foreach (var (raw, original) in SourceOriginalStore.Files(source))
            {
                files.Add(raw);
                digests[raw] = original.Sha256;
            }
        }

        void VerifyDirectory(string current, string prefix)
        {
            foreach (var item in Directory.EnumerateFileSystemEntries(current))
            {
                ct.ThrowIfCancellationRequested();
                var name = prefix + Path.GetFileName(item);
                var attributes = File.GetAttributes(item);
                if ((attributes & FileAttributes.ReparsePoint) != 0) throw Unexpected();
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    if (!files.Contains(name) || !LocalFile.TryIdentify(item, out var identity)) throw Unexpected();
                    identities.Add(name, identity);
                }
                else if (folders.Contains(name)) VerifyDirectory(item, name + "/");
                else throw Unexpected();
            }
        }

        static InvalidOperationException Unexpected() => new("草稿目录已有其他内容，已保留。");
    }

    internal static async Task<(SourceManifestPayload Source, string Hash)> CheckSourceAsync(string directory, string id, bool backup, CancellationToken ct)
    {
        var name = $"sources/{id}/source.json";
        var file = PathSandbox.ResolveSafePath(directory, backup ? name + ".bak" : name);
        if (!LocalFile.IsRegular(file)) throw new InvalidOperationException("找不到资料清单。");
        var read = await AtomicJsonStore.ReadAsync(file, Json.SourceManifestPayload, ct).ConfigureAwait(false);
        if (read is not { RecoveredFromBackup: false, Value: { } source, ContentHash: { } hash } ||
            source.SchemaVersion != LearnFastDomainConstants.CurrentCourseSchemaVersion ||
            source.SourceId != id || !SourceEvidence.IsReadable(source))
            throw new InvalidOperationException("资料清单已更改或版本不兼容。");
        return (source, hash);
    }

    // 库中按钮和延迟写入都可能持有旧记录。必须在课程写入锁内重读主文件，不能用备份证明仍拥有该目录。
    private static async Task<(string Path, CookRunRecordPayload Run, string Hash)> CheckDraftAsync(
        FileSystemCourseRepository repository, CookRunRecordPayload run, CancellationToken ct)
    {
        var path = CookRunSnapshot.RecordPath(repository, run);
        PathSandbox.ResolveSafePath(repository.GetCourseDirectory(run.CourseId), $"runs/{run.RunId}/run.json.bak");
        var read = await AtomicJsonStore.ReadAsync(path, Json.CookRunRecordPayload, ct).ConfigureAwait(false);
        if (!IsConsistent(run) || !Matches(read, repository.GetCourseDirectory(run.CourseId),
                run.CourseId, run.RunId, run.SourceReview, run.SourceIds))
            throw new CookRunChangedException();
        return (path, read.Value!, read.ContentHash!);
    }
}
