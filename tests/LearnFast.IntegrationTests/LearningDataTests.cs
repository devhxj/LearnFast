using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.Contracts.Serialization;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Serialization;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>学习备份、迁移与删除只在独立的临时配置和课程库内执行。</summary>
public sealed class LearningDataTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lf-private-data-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private string Config => Path.Join(_root.FullName, "config");
    private string Data => Path.Join(_root.FullName, "data");
    private string Target => Path.Join(_root.FullName, "新目录");
    private string Zip => Path.Join(_root.FullName, "backup.zip");
    private DesktopAppRuntime Open() => new(Config, Data, new InMemoryMasterKeyProvider(), useFakeAi: true);
    private string Put(string name, string text = "original")
    {
        var path = Path.Combine(Data, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    public void Dispose() => _root.Delete(true);

    // 构造进程中止时留在磁盘的最小记录和已移走文件。测试走与正常启动相同的读取、校验与恢复路径。
    private (string Journal, string Saved, string Original) InterruptRemoval(bool committed, string name = "memory.json")
    {
        var id = Guid.NewGuid();
        var body = "old content"u8.ToArray();
        var saved = Put(".learnfast-removal-" + id.ToString("N") + "/" + name, "old content");
        var journal = Path.Join(Config, committed ? "committed-removal.json" : "pending-removal.json");
        var files = new[] { new LearningDataFile(name, body.Length, Convert.ToHexStringLower(SHA256.HashData(body))) };
        var record = new LearningDataRemoval(1, Data, id, files);
        File.WriteAllBytes(journal, JsonSerializer.SerializeToUtf8Bytes(record, InfrastructureJsonContext.Default.LearningDataRemoval));
        return (journal, saved, Path.Combine(Data, name));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RecoveryFollowsCommitPointAndCanRunTwice(bool committed)
    {
        using var runtime = Open();
        var (journal, saved, original) = InterruptRemoval(committed, "Courses/course/sources/a/raw/original.txt");
        if (committed) Put("Courses/course/sources/a/raw/original.txt", "fresh");
        Assert.Null(await runtime.LearningData.RecoverRemovalAsync(Ct));
        Assert.Null(await runtime.LearningData.RecoverRemovalAsync(Ct));
        Assert.Equal(committed ? "fresh" : "old content", await File.ReadAllTextAsync(original, Ct));
        Assert.False(File.Exists(journal));
        Assert.False(File.Exists(saved));
    }

    [Fact]
    public async Task RecoveryNeverClobbersNewerFilesAndKeepsTheConflictingOriginal()
    {
        using var runtime = Open();
        var (journal, saved, original) = InterruptRemoval(false);
        Put("memory.json", "new");
        var error = await Assert.ThrowsAsync<LearningDataRecoveryException>(() => runtime.LearningData.RecoverRemovalAsync(Ct));
        Assert.Equal(Path.GetDirectoryName(saved), error.DirectoryPath);
        Assert.True(File.Exists(journal));
        Assert.Equal("old content", await File.ReadAllTextAsync(saved, Ct));
        Assert.Equal("new", await File.ReadAllTextAsync(original, Ct));
        File.Move(original, original + ".new");
        using var reopened = Open();
        Assert.Null(await reopened.LearningData.RecoverRemovalAsync(Ct));
        Assert.Equal("old content", await File.ReadAllTextAsync(original, Ct));
        Assert.Equal("new", await File.ReadAllTextAsync(original + ".new", Ct));
    }

    [Fact]
    public async Task RecoveryHonorsTheLearningDataBoundaryAndDoesNotRestoreChangedBytes()
    {
        using var runtime = Open();
        var (journal, saved, original) = InterruptRemoval(false, "models/personal.txt");
        await Assert.ThrowsAsync<InvalidDataException>(() => runtime.LearningData.RecoverRemovalAsync(Ct));
        Assert.False(File.Exists(original));
        Assert.Equal("old content", await File.ReadAllTextAsync(saved, Ct));
        File.Delete(journal);
        var tampered = InterruptRemoval(false);
        await File.WriteAllTextAsync(tampered.Saved, "new content", Ct);
        await Assert.ThrowsAsync<LearningDataRecoveryException>(() => runtime.LearningData.RecoverRemovalAsync(Ct));
        Assert.False(File.Exists(tampered.Original));
        Assert.True(File.Exists(tampered.Journal));
        Assert.Equal("new content", await File.ReadAllTextAsync(tampered.Saved, Ct));
    }

    [Fact]
    public async Task NamedPipeCannotStallBackupsMigrationOrModelDiscovery()
    {
        if (!OperatingSystem.IsLinux()) return;
        using var runtime = Open();
        var pipe = Path.Combine(Data, "memory.json");
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("/usr/bin/mkfifo")
        {
            UseShellExecute = false, ArgumentList = { pipe }
        });
        await process!.WaitForExitAsync(Ct);
        Assert.Equal(0, process.ExitCode);
        await Assert.ThrowsAsync<InvalidDataException>(() => runtime.LearningData.PreviewDeletionAsync(Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => runtime.LearningData.BackupAsync(Zip, Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => runtime.LearningData.MigrateAsync(Target, Ct));
        Assert.Null(LearnFast.Infrastructure.Retrieval.LocalModelLocator.ResolveSileroVadModelPath(pipe, Data));
        Assert.True(File.Exists(pipe));
        Assert.False(File.Exists(Zip));
    }

    [Fact]
    public async Task PersonalBackupIncludesLearningHistoryButExcludesCredentialsWeightsAndCache()
    {
        using var runtime = Open();
        var sample = await runtime.OpenSampleCourseAsync(Ct);
        var prefix = "Courses/" + sample.Id + "/";
        Put(prefix + "tutor/chat.json");
        Put(prefix + "sources/s/raw/lesson.txt");
        Put(prefix + ".git/HEAD");
        Put(prefix + ".git/refs/heads/main");
        Put(prefix + ".git/objects/ab/hash");
        Put("memory.json");
        Put("memory.json.bak");
        Put("Courses/pending/runs/active/run.json");
        var excluded = new[]
        {
            "models/bge/model.onnx", "personal.txt", "tts-cache/" + new string('a', 64) + ".audio",
            prefix + ".git/config", prefix + ".git/hooks/update", prefix + "sources/source/key.enc.bak",
            prefix + "assets/weights.onnx", prefix + "runs/service.enc", "Courses/unrelated/.git/HEAD"
        };
        foreach (var name in excluded) Put(name, "excluded");
        await runtime.SaveLlmConfigAsync(runtime.LlmConfig with { ApiKey = "local-test-credential" }, Ct);
        var manifest = await runtime.LearningData.BackupAsync(Zip, Ct);
        var original = await File.ReadAllBytesAsync(Zip, Ct);
        await runtime.LearningData.BackupAsync(Zip, Ct);
        Assert.Equal(original, await File.ReadAllBytesAsync(Zip, Ct));
        if (OperatingSystem.IsLinux())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Zip));
        using var archive = ZipFile.OpenRead(Zip);
        var names = archive.Entries.Select(item => item.FullName).ToArray();
        Assert.Contains(prefix + "course.json", names);
        Assert.Contains(prefix + "sources/s/raw/lesson.txt", names);
        Assert.Contains(prefix + "tutor/chat.json", names);
        Assert.Contains(prefix + ".git/HEAD", names);
        Assert.Contains(prefix + ".git/objects/ab/hash", names);
        Assert.Contains("memory.json.bak", names);
        Assert.Contains("Courses/pending/runs/active/run.json", names);
        foreach (var name in excluded) Assert.DoesNotContain(name, names);
        Assert.DoesNotContain(names, name => name.Contains("config.enc", StringComparison.Ordinal));
        Assert.Equal(manifest.Files.Count + 1, names.Length);
        foreach (var file in manifest.Files)
        {
            var member = archive.GetEntry(file.Path)!;
            Assert.Equal(file.Bytes, member.Length);
            await using var body = member.Open();
            Assert.Equal(file.Sha256, Convert.ToHexStringLower(await SHA256.HashDataAsync(body, Ct)));
        }
    }

    [Fact]
    public async Task FailedPointerCommitCleansOnlyNewCopiesAndLeavesOriginalUsable()
    {
        using var runtime = Open();
        var sample = await runtime.OpenSampleCourseAsync(Ct);
        // 目录占用指针文件名，复制和回读可以完成，最后的原子改名必须失败。
        var occupied = Directory.CreateDirectory(Path.Combine(Config, "config.json"));
        var personal = Path.Combine(occupied.FullName, "keep.txt");
        await File.WriteAllTextAsync(personal, "keep", Ct);
        await Assert.ThrowsAnyAsync<IOException>(() => runtime.LearningData.MigrateAsync(Target, Ct));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Target));
        Assert.Equal("keep", await File.ReadAllTextAsync(personal, Ct));
        Assert.Equal(sample.Title, (await runtime.CourseRepository.LoadManifestAsync(sample.Id, Ct))!.Title);
        Assert.True((await runtime.LearningData.PreviewDeletionAsync(Ct)).FileCount > 0);
    }

    [Fact]
    public async Task MigrationDetectsAnExternalReplacementAndDoesNotDeleteItOnRollback()
    {
        using var runtime = Open();
        var memory = Put("memory.json");
        Put("models/model.onnx");
        var target = Path.Combine(Target, "memory.json");
        // 使用每个文件校验完毕后的进度回调制造一次外部替换，不依赖机器的磁盘速度或调度时序。
        await Assert.ThrowsAnyAsync<IOException>(() => runtime.LearningData.MigrateAsync(Target, Ct, progress =>
        {
            if (progress.Completed != 1) return;
            File.Move(target, Path.Combine(_root.FullName, "first-copy"));
            File.WriteAllText(target, "replacement");
        }));
        Assert.Equal("replacement", await File.ReadAllTextAsync(target, Ct));
        Assert.Equal("original", await File.ReadAllTextAsync(memory, Ct));
        Assert.False(File.Exists(Path.Combine(Target, "models/model.onnx")));
        Assert.False(File.Exists(Path.Combine(Config, "config.json")));
    }

    [Fact]
    public async Task MigrationCanReopenARealCourseRetainsOriginalAndPreservesUnknownConfigKeys()
    {
        Directory.CreateDirectory(Target);
        using var runtime = Open();
        var sample = await runtime.OpenSampleCourseAsync(Ct);
        var memory = Put("memory.json", "{}");
        Put("models/bge/model.onnx");
        Put("personal.txt");
        var pointer = Path.Combine(Config, "config.json");
        await File.WriteAllTextAsync(pointer, $$"""{"schema_version":1,"data_directory":{{JsonSerializer.Serialize(Data, ContractsJsonContext.Default.String)}},"future":7}""", Ct);
        var result = await runtime.LearningData.MigrateAsync(Target, Ct);
        var manifest = JsonSerializer.Deserialize(await File.ReadAllBytesAsync(Path.Join(Target, "learnfast-migration.json"), Ct),
            InfrastructureJsonContext.Default.LearningDataManifest);
        Assert.Equal(result.Files, manifest!.Files);
        Assert.True(File.Exists(memory));
        Assert.False(File.Exists(Path.Join(Target, "personal.txt")));
        Assert.True(File.Exists(Path.Join(Target, "models", "bge", "model.onnx")));
        foreach (var entry in result.Files)
        {
            var original = await File.ReadAllBytesAsync(Path.Join(Data, entry.Path), Ct);
            Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(original)), entry.Sha256);
            Assert.Equal(original, await File.ReadAllBytesAsync(Path.Join(Target, entry.Path), Ct));
        }
        var config = (await AtomicJsonStore.ReadAsync(pointer, ContractsJsonContext.Default.DataDirPointerPayload, Ct)).Value!;
        Assert.Equal(7, config.ExtraFields!["future"].GetInt32());
        Assert.Equal(Target, config.DataDirectory);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.LearningData.PreviewDeletionAsync(Ct));
        using var reopened = Open();
        Assert.Equal(Target, reopened.DataDirectory);
        Assert.Equal(sample.Title, (await reopened.CourseRepository.LoadManifestAsync(sample.Id, Ct))!.Title);
        Assert.Contains(sample.Id, reopened.CourseRepository.ListCourseIds());
    }

    [Fact]
    public async Task RejectsOverlapsNonemptyFoldersAndHigherSchemaBeforeSwitching()
    {
        using var runtime = Open();
        Put("memory.json");
        Directory.CreateDirectory(Target);
        var other = Path.Join(Target, "notes");
        await File.WriteAllTextAsync(other, "keep", Ct);
        foreach (var path in new[] { Target, Config, Path.Join(Config, "subdir"), Path.Join(Data, "subdir"), _root.FullName, Data })
            await Assert.ThrowsAsync<ArgumentException>(() => runtime.LearningData.MigrateAsync(path, Ct));
        Assert.Equal("keep", await File.ReadAllTextAsync(other, Ct));
        File.Delete(other);
        var config = Path.Join(Config, "config.json");
        await File.WriteAllTextAsync(config, """{"schema_version":999,"data_directory":"untouched"}""", Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => runtime.LearningData.MigrateAsync(Target, Ct));
        Assert.Empty(Directory.EnumerateFileSystemEntries(Target));
        Assert.Contains("untouched", await File.ReadAllTextAsync(config, Ct), StringComparison.Ordinal);
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.LearningData.BackupAsync(Path.Join(Data, "memory.json"), Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.LearningData.BackupAsync(Path.Join(Config, "file.zip"), Ct));
    }

    [Fact]
    public async Task CancellationAndLinksKeepOriginalAndExistingArchiveIntact()
    {
        using var runtime = Open();
        Put("Courses/example/course.json");
        await File.WriteAllTextAsync(Zip, "previous", Ct);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.LearningData.MigrateAsync(Target, stop.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => runtime.LearningData.BackupAsync(Zip, stop.Token));
        if (!OperatingSystem.IsWindows())
        {
            var link = Path.Join(Data, "Courses/example/sources");
            Directory.CreateSymbolicLink(link, Config);
            await Assert.ThrowsAsync<InvalidDataException>(() => runtime.LearningData.BackupAsync(Zip, Ct));
            await Assert.ThrowsAsync<InvalidDataException>(() => runtime.LearningData.MigrateAsync(Target, Ct));
            await Assert.ThrowsAsync<InvalidDataException>(() => runtime.LearningData.PreviewDeletionAsync(Ct));
            Directory.Delete(link);
            Directory.CreateSymbolicLink(Target, Data);
            await Assert.ThrowsAsync<ArgumentException>(() => runtime.LearningData.MigrateAsync(Target, Ct));
            await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.LearningData.BackupAsync(Path.Join(Target, "file.zip"), Ct));
        }
        Assert.Equal("previous", await File.ReadAllTextAsync(Zip, Ct));
        Assert.False(File.Exists(Path.Join(Config, "config.json")));
        Assert.True(File.Exists(Path.Join(Data, "Courses/example/course.json")));
    }

    [Fact]
    public async Task ConfirmationCannotDeleteNewWritesOrOtherUsersFiles()
    {
        using var runtime = Open();
        var course = Put("Courses/course/course.json");
        var memory = Put("memory.json");
        var cache = Put("tts-cache/" + new string('a', 64) + ".audio");
        var other = new[]
        {
            Put("models/voice.onnx"), Put("personal.txt"), Put("tts-cache/user.audio"),
            Put("Courses/notes.txt"), Put("Courses/unrelated/.git/HEAD"), Put("Courses/course/other.txt")
        };
        var plan = await runtime.LearningData.PreviewDeletionAsync(Ct);
        Assert.Equal(3, plan.FileCount);
        var later = Put("Courses/course/progress.json");
        await Assert.ThrowsAsync<IOException>(() => runtime.LearningData.ClearAsync(plan, Ct));
        Assert.True(File.Exists(later));
        Assert.True(File.Exists(memory));
        using var another = Open();
        await Assert.ThrowsAsync<ArgumentException>(() => another.LearningData.ClearAsync(plan, Ct));
        var refreshed = await runtime.LearningData.PreviewDeletionAsync(Ct);
        Assert.Null(await runtime.LearningData.ClearAsync(refreshed, Ct));
        foreach (var path in new[] { course, memory, later, cache }) Assert.False(File.Exists(path));
        foreach (var path in other) Assert.Equal("original", await File.ReadAllTextAsync(path, Ct));
        using var reopened = Open();
        Assert.Empty(reopened.CourseRepository.ListCourseIds());
        Assert.Equal(0, (await reopened.LearningData.PreviewDeletionAsync(Ct)).FileCount);
    }
}
