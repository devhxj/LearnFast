using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>学习数据操作只处理应用拥有的文件。备份用于个人恢复，分享给他人仍使用独立的 .lfpack 白名单。</summary>
internal enum LearningDataOperation { Backup, Move, Clear }

/// <summary>按用途枚举相对于数据根的文件。半成品课程可能只有资料或运行目录，不能只按 course.json 枚举。</summary>
internal static class LearningDataInventory
{
    internal const string ManifestName = "learnfast-migration.json";
    private static readonly string[] PersonalFiles = ["memory.json", "library.json"];

    private static bool IsCourseDirectory(string name) =>
        name is "topics" or "sources" or "assets" or "runs" or "edits" or "tutor" or "exams" or ".snapshots" or ".git";

    /// <summary>恢复中的课程可能缺少已移动的 course.json，此时只按应用拥有的相对路径判定，不再要求目录完整。</summary>
    internal static bool IsLearningPath(string path)
    {
        if (path == ManifestName || PersonalFiles.Any(file => path == file || path == file + ".bak")) return true;
        var parts = path.Split('/');
        if (parts is ["tts-cache", var audio]) return Speech.TtsService.IsCacheFile(audio);
        if (parts is not ["Courses", var id, var item, ..]) return false;
        try { PathSandbox.ValidateSafeIdentifier(id, nameof(id)); }
        catch (ArgumentException) { return false; }
        return parts.Length == 3 ? IsCourseFile(item) : IsCourseDirectory(item);
    }

    internal readonly record struct Entry(string Name, long Size, DateTime Modified, LocalFile.Identity Identity);

    internal static Entry[] Read(string root, LearningDataOperation operation, CancellationToken ct)
    {
        var entries = new List<Entry>();
        foreach (var name in PersonalFiles)
        {
            FileIfPresent(name);
            FileIfPresent(name + ".bak");
        }
        if (operation == LearningDataOperation.Clear) FileIfPresent(ManifestName);
        if (operation == LearningDataOperation.Move) Tree("models");
        if (operation != LearningDataOperation.Backup)
        {
            foreach (var item in Children("tts-cache"))
            {
                // 此目录还可能包含用户临时放入的试听文件。仅处理 TtsService 按内容摘要生成的缓存。
                if (item is FileInfo file && Speech.TtsService.IsCacheFile(file.Name)) Add(file);
            }
        }

        foreach (var course in Children("Courses").OfType<DirectoryInfo>())
        {
            var id = course.Name;
            try { PathSandbox.ValidateSafeIdentifier(id, nameof(id)); }
            catch (ArgumentException) { continue; }

            var courseRoot = "Courses/" + id;
            var content = Children(courseRoot).ToArray();
            // 目录可能与用户原有项目共存。仅凭 .git 或 assets 不能认定它是课程。
            if (!content.Any(item => item is FileInfo && item.Name is "course.json" or "course.json.bak" ||
                    item is DirectoryInfo && item.Name is "sources" or "runs" &&
                    (id.StartsWith("c-", StringComparison.Ordinal) || id.StartsWith(".staging-", StringComparison.Ordinal) ||
                     Children(courseRoot + "/" + item.Name).OfType<DirectoryInfo>().Any(subdir =>
                         File.Exists(Path.Combine(subdir.FullName, item.Name == "sources" ? "source.json" : "run.json"))))))
                continue;
            foreach (var item in content)
            {
                if (item is DirectoryInfo)
                {
                    if (IsCourseDirectory(item.Name))
                        Tree(courseRoot + "/" + item.Name, item.Name == ".git" ? courseRoot + "/.git/" : null);
                }
                else if (item is FileInfo file && IsCourseFile(item.Name)) Add(file);
            }
        }
        ct.ThrowIfCancellationRequested();
        return entries.OrderBy(e => e.Name, StringComparer.Ordinal).ToArray();

        void FileIfPresent(string name)
        {
            var file = new FileInfo(Path.Combine(root, name));
            RejectLink(file);
            if (file.Exists) Add(file);
        }

        void Add(FileInfo file)
        {
            var name = Path.GetRelativePath(root, file.FullName).Replace(Path.DirectorySeparatorChar, '/');
            if (name.Contains('\\') || name.Any(char.IsControl) ||
                PathSandbox.ResolveSafePath(root, name) != file.FullName)
                throw new InvalidDataException("数据文件路径无效。");
            if (operation == LearningDataOperation.Backup && IsPrivateFile(file.Name)) return;
            if (!LocalFile.TryIdentify(file.FullName, out var identity)) throw new InvalidDataException("学习数据包含特殊文件。");
            entries.Add(new(name, file.Length, file.LastWriteTimeUtc, identity));
        }

        IEnumerable<FileSystemInfo> Children(string name)
        {
            ct.ThrowIfCancellationRequested();
            var folder = new DirectoryInfo(PathSandbox.ResolveSafePath(root, name));
            RejectLink(folder);
            if (!folder.Exists) yield break;
            foreach (var item in folder.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                RejectLink(item);
                yield return item;
            }
        }

        void Tree(string name, string? gitPrefix = null, int depth = 0)
        {
            if (depth > 64) throw new InvalidDataException("数据目录嵌套过深。");
            foreach (var item in Children(name))
            {
                var child = name + "/" + item.Name;
                if (operation == LearningDataOperation.Backup)
                {
                    // 历史只需要对象、分支引用和 HEAD。Git 远程地址、凭据配置与钩子均不得进入用户备份。
                    if (gitPrefix is not null && !IsGitHistory(child[gitPrefix.Length..])) continue;
                    if (item is DirectoryInfo && item.Name is "models" or "tts-cache") continue;
                }
                if (item is DirectoryInfo) Tree(child, gitPrefix, depth + 1);
                else if (item is FileInfo file) Add(file);
            }
        }
    }

    private static void RejectLink(FileSystemInfo item)
    {
        if (item.LinkTarget is not null || item.Exists && (item.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("学习数据中存在链接，请移除链接后重试。");
    }

    private static bool IsCourseFile(string name) =>
        (name.EndsWith(".bak", StringComparison.Ordinal) ? name[..^4] : name) is
            "course.json" or "progress.json" or "reviews.json" or "reviews.jsonl" or ".gitignore" or
            "index.sqlite" or "index.sqlite-wal" or "index.sqlite-shm" or "index.sqlite-journal";

    private static bool IsGitHistory(string path) =>
        path is "HEAD" or "packed-refs" or "objects" or "refs" ||
        path.StartsWith("objects/", StringComparison.Ordinal) && !path.StartsWith("objects/info", StringComparison.Ordinal) ||
        path.StartsWith("refs/heads", StringComparison.Ordinal) || path.StartsWith("refs/tags", StringComparison.Ordinal);

    private static bool IsPrivateFile(string name)
    {
        var file = name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
        return file.Equals("master.dpapi", StringComparison.OrdinalIgnoreCase) ||
         file.EndsWith(".enc", StringComparison.OrdinalIgnoreCase) ||
         file.EndsWith(".onnx", StringComparison.OrdinalIgnoreCase) ||
         file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
         file == "index.sqlite-shm";
    }
}
