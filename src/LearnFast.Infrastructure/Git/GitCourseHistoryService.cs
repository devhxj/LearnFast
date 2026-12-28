using LearnFast.Contracts.Editing;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Persistence;
using LibGit2Sharp;

namespace LearnFast.Infrastructure.Git;

/// <summary>
/// 基于 <c>LibGit2Sharp</c> 的课程包本地版本历史服务（`.git` 位于 <c>Courses/&lt;courseId&gt;/</c>）。
/// </summary>
/// <remarks>
/// 每次课程生成完毕或增量改课各提交一次；仅纳入课程包内容与引用元数据，
/// 自动忽略运行日志（<c>runs/</c>）、检索库（<c>index.sqlite*</c>）、语音缓存与敏感加密文件。
/// </remarks>
public sealed class GitCourseHistoryService : ICourseGitService, ICourseHistoryReader
{
    private const string DefaultGitIgnore = """
        .snapshots/
        runs/
        edits/
        index.sqlite
        index.sqlite-wal
        index.sqlite-shm
        tts-cache/
        *.enc
        *.tmp
        *.bak
        progress.json
        reviews.json
        reviews.jsonl
        sources/*/raw/
        exams/
        tutor/
        """;

    public bool HasRepository(string courseDirectory) =>
        Directory.Exists(Path.Combine(courseDirectory, ".git")) || Repository.IsValid(courseDirectory);

    public string? CommitCourseSnapshot(string courseDirectory, string message, string authorName = "LearnFast")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(courseDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        // 串行化同课程目录并发 Git 提交，防止 LibGit2Sharp index.lock 冲突。
        var courseGate = AtomicJsonStore.GetPathGate(Path.Combine(courseDirectory, ".git"));
        courseGate.Wait();
        try
        {
            Directory.CreateDirectory(courseDirectory);
            var gitIgnorePath = Path.Combine(courseDirectory, ".gitignore");
            if (!File.Exists(gitIgnorePath))
            {
                File.WriteAllText(gitIgnorePath, DefaultGitIgnore);
            }

            if (!Repository.IsValid(courseDirectory))
            {
                Repository.Init(courseDirectory);
            }

            using var repo = new Repository(courseDirectory);
            // 旧课程可能已有自定义 .gitignore，不能覆盖。运行时同时保护新引入的原件目录和作答草稿。
            repo.Ignore.AddTemporaryRules(["sources/*/raw/", "exams/", "tutor/"]);
            Commands.Stage(repo, "*");

            var status = repo.RetrieveStatus(new StatusOptions { IncludeIgnored = false });
            if (!status.IsDirty)
            {
                return repo.Head?.Tip?.Sha;
            }

            var now = DateTimeOffset.UtcNow;
            var sig = new Signature(authorName, "local@learnfast.app", now);
            var commit = repo.Commit(message, sig, sig);
            return commit.Sha;
        }
        finally
        {
            courseGate.Release();
        }
    }

    public IReadOnlyList<CourseCommitSummaryPayload> ListCommits(string courseDirectory, int maxCount = 30)
    {
        if (!HasRepository(courseDirectory))
        {
            return [];
        }

        using var repo = new Repository(courseDirectory);
        if (repo.Head?.Tip is null)
        {
            return [];
        }

        var limit = Math.Clamp(maxCount, 1, 200);
        return repo.Commits
            .QueryBy(new CommitFilter { IncludeReachableFrom = repo.Head.Tip })
            .Take(limit)
            .Select(c => new CourseCommitSummaryPayload(
                c.Sha,
                c.Sha.Length >= 7 ? c.Sha[..7] : c.Sha,
                c.MessageShort,
                c.Author.Name,
                c.Author.When))
            .ToList();
    }

    public CourseCommitDiffPayload? GetCommitDiff(string courseDirectory, string sha, int maxLines = 200)
    {
        if (!HasRepository(courseDirectory) || string.IsNullOrWhiteSpace(sha))
        {
            return null;
        }

        using var repo = new Repository(courseDirectory);
        var commit = repo.Lookup<Commit>(sha);
        if (commit is null)
        {
            return null;
        }

        var parentTree = commit.Parents.FirstOrDefault()?.Tree;
        using var patch = repo.Diff.Compare<Patch>(parentTree, commit.Tree);
        var lines = patch.Content
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n');
        var limited = lines.Length > maxLines
            ? [.. lines.Take(maxLines), "... (差异已截断)"]
            : lines;
        return new CourseCommitDiffPayload(commit.Sha, commit.MessageShort, limited);
    }
}
