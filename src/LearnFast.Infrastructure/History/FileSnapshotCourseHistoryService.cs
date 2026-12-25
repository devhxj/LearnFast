using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts.Editing;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Editing;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Serialization;

namespace LearnFast.Infrastructure.History;

/// <summary>纯托管课程包快照记录（供 Android/iOS 等无 <c>LibGit2Sharp</c> 原生库平台替代 `.git` 历史）。</summary>
public sealed record FileSnapshotCommitRecord(
    string Sha,
    string Message,
    string AuthorName,
    DateTimeOffset CommittedAtUtc,
    string? ParentSha,
    Dictionary<string, string> FileBlobs);

/// <summary>纯托管快照清单（<c>.snapshots/commits.json</c>）。</summary>
public sealed record FileSnapshotHistoryManifest(IReadOnlyList<FileSnapshotCommitRecord> Commits);

/// <summary>
/// 无原生依赖的纯托管课程包版本历史实现（实现 <see cref="ICourseGitService"/> 与 <see cref="ICourseHistoryReader"/>）。
/// </summary>
/// <remarks>
/// 桌面端默认使用 <c>LibGit2Sharp</c> 的 <c>GitCourseHistoryService</c>；Android/iOS 等平台因
/// <c>LibGit2Sharp.NativeBinaries</c> 不提供移动端原生二进制，通过本类型在课程包 <c>.snapshots/</c> 下
/// 按内容寻址 SHA-256 持久化只读历史快照与行级差异，与桌面端遵循完全一致的忽略清单与契约。
/// </remarks>
public sealed class FileSnapshotCourseHistoryService : ICourseGitService, ICourseHistoryReader
{
    private const string SnapshotDirName = ".snapshots";
    private const string ObjectsDirName = "objects";
    private const string ManifestFileName = "commits.json";

    private static readonly string[] IgnoredPrefixes =
    [
        ".git/",
        ".snapshots/",
        "runs/",
        "edits/",
        "tts-cache/"
    ];

    private static readonly HashSet<string> IgnoredFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "index.sqlite",
        "index.sqlite-wal",
        "index.sqlite-shm",
        "progress.json",
        "reviews.json",
        "reviews.jsonl"
    };

    private static readonly HashSet<string> IgnoredExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".enc", ".tmp", ".bak"
    };

    public bool HasRepository(string courseDirectory) =>
        File.Exists(Path.Combine(courseDirectory, SnapshotDirName, ManifestFileName));

    public string? CommitCourseSnapshot(string courseDirectory, string message, string authorName = "LearnFast")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(courseDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        Directory.CreateDirectory(courseDirectory);
        var snapDir = Path.Combine(courseDirectory, SnapshotDirName);
        var objectsDir = Path.Combine(snapDir, ObjectsDirName);
        Directory.CreateDirectory(objectsDir);

        var manifest = LoadManifest(courseDirectory);
        var prev = manifest.Commits.Count > 0 ? manifest.Commits[^1] : null;

        var currentBlobs = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in Directory.EnumerateFiles(courseDirectory, "*", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(courseDirectory, file).Replace('\\', '/');
            if (IsIgnored(rel))
            {
                continue;
            }

            var bytes = File.ReadAllBytes(file);
            var blobSha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            var objPath = Path.Combine(objectsDir, blobSha);
            if (!File.Exists(objPath))
            {
                var tmp = $"{objPath}.{Guid.NewGuid():N}.tmp";
                File.WriteAllBytes(tmp, bytes);
                File.Move(tmp, objPath, overwrite: true);
            }

            currentBlobs[rel] = blobSha;
        }

        if (prev is not null && BlobsEqual(prev.FileBlobs, currentBlobs))
        {
            return prev.Sha;
        }

        var committedAt = DateTimeOffset.UtcNow;
        var treeCanonical = string.Join('\n', currentBlobs.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}:{kv.Value}"));
        var commitSeed = $"{prev?.Sha ?? "root"}\n{authorName}\n{message}\n{committedAt:O}\n{treeCanonical}";
        var sha = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(commitSeed)));

        var commit = new FileSnapshotCommitRecord(sha, message, authorName, committedAt, prev?.Sha, currentBlobs);
        var nextCommits = new List<FileSnapshotCommitRecord>(manifest.Commits.Count + 1);
        nextCommits.AddRange(manifest.Commits);
        nextCommits.Add(commit);

        var manifestPath = Path.Combine(snapDir, ManifestFileName);
        AtomicJsonStore.WriteAsync(
            manifestPath,
            new FileSnapshotHistoryManifest(nextCommits),
            InfrastructureJsonContext.Default.FileSnapshotHistoryManifest,
            1,
            1).GetAwaiter().GetResult();

        return sha;
    }

    public IReadOnlyList<CourseCommitSummaryPayload> ListCommits(string courseDirectory, int maxCount = 30)
    {
        if (!HasRepository(courseDirectory))
        {
            return [];
        }

        var limit = Math.Clamp(maxCount, 1, 200);
        var manifest = LoadManifest(courseDirectory);
        return manifest.Commits
            .Reverse()
            .Take(limit)
            .Select(c => new CourseCommitSummaryPayload(
                c.Sha,
                c.Sha.Length >= 7 ? c.Sha[..7] : c.Sha,
                c.Message,
                c.AuthorName,
                c.CommittedAtUtc))
            .ToList();
    }

    public CourseCommitDiffPayload? GetCommitDiff(string courseDirectory, string sha, int maxLines = 200)
    {
        if (!HasRepository(courseDirectory) || string.IsNullOrWhiteSpace(sha))
        {
            return null;
        }

        var manifest = LoadManifest(courseDirectory);
        var commit = manifest.Commits.FirstOrDefault(c => string.Equals(c.Sha, sha, StringComparison.OrdinalIgnoreCase));
        if (commit is null)
        {
            return null;
        }

        var parent = commit.ParentSha is null
            ? null
            : manifest.Commits.FirstOrDefault(c => string.Equals(c.Sha, commit.ParentSha, StringComparison.OrdinalIgnoreCase));
        var parentBlobs = parent?.FileBlobs ?? new Dictionary<string, string>(StringComparer.Ordinal);
        var objectsDir = Path.Combine(courseDirectory, SnapshotDirName, ObjectsDirName);

        var allKeys = parentBlobs.Keys.Union(commit.FileBlobs.Keys, StringComparer.Ordinal)
            .OrderBy(k => k, StringComparer.Ordinal);

        var diffLines = new List<string>();
        foreach (var rel in allKeys)
        {
            parentBlobs.TryGetValue(rel, out var oldSha);
            commit.FileBlobs.TryGetValue(rel, out var newSha);
            if (string.Equals(oldSha, newSha, StringComparison.Ordinal))
            {
                continue;
            }

            var oldText = oldSha is not null ? ReadBlobText(objectsDir, oldSha) : string.Empty;
            var newText = newSha is not null ? ReadBlobText(objectsDir, newSha) : string.Empty;
            diffLines.Add($"--- a/{rel}");
            diffLines.Add($"+++ b/{rel}");
            diffLines.AddRange(ThreeWayMergeEngine.BuildLineDiff(oldText, newText, maxLines: Math.Max(10, maxLines)));
            if (diffLines.Count >= maxLines)
            {
                break;
            }
        }

        var limited = diffLines.Count > maxLines
            ? [.. diffLines.Take(maxLines), "... (diff truncated)"]
            : diffLines;

        return new CourseCommitDiffPayload(commit.Sha, commit.Message, limited);
    }

    private static FileSnapshotHistoryManifest LoadManifest(string courseDirectory)
    {
        var path = Path.Combine(courseDirectory, SnapshotDirName, ManifestFileName);
        if (!File.Exists(path))
        {
            return new FileSnapshotHistoryManifest([]);
        }

        var json = File.ReadAllText(path, Encoding.UTF8);
        return JsonSerializer.Deserialize(json, InfrastructureJsonContext.Default.FileSnapshotHistoryManifest)
            ?? new FileSnapshotHistoryManifest([]);
    }

    private static string ReadBlobText(string objectsDir, string blobSha)
    {
        var path = Path.Combine(objectsDir, blobSha);
        return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
    }

    private static bool BlobsEqual(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
        {
            if (!b.TryGetValue(k, out var bv) || !string.Equals(v, bv, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsIgnored(string relativePath)
    {
        foreach (var prefix in IgnoredPrefixes)
        {
            if (relativePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var fileName = Path.GetFileName(relativePath);
        if (IgnoredFiles.Contains(fileName))
        {
            return true;
        }

        var ext = Path.GetExtension(fileName);
        return IgnoredExtensions.Contains(ext);
    }
}
