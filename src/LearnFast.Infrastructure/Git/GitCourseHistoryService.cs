using LearnFast.Core.Abstractions;
using LibGit2Sharp;

namespace LearnFast.Infrastructure.Git;

/// <summary>
/// 基于 <c>LibGit2Sharp</c> 的课程包本地版本历史服务（`.git` 位于 <c>Courses/&lt;courseId&gt;/</c>）。
/// </summary>
/// <remarks>
/// 每次做熟定稿或增量改课各提交一次；仅纳入课程包内容与引用元数据，
/// 自动忽略运行日志（<c>runs/</c>）、检索库（<c>index.sqlite*</c>）、语音缓存与敏感加密文件。
/// </remarks>
public sealed class GitCourseHistoryService : ICourseGitService
{
    private const string DefaultGitIgnore = """
        runs/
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
        """;

    public bool HasRepository(string courseDirectory) =>
        Directory.Exists(Path.Combine(courseDirectory, ".git")) || Repository.IsValid(courseDirectory);

    public string? CommitCourseSnapshot(string courseDirectory, string message, string authorName = "LearnFast")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(courseDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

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
}
