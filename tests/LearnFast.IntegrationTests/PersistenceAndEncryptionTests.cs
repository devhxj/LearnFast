using System.Security.Cryptography;
using System.Text;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class PersistenceAndEncryptionTests
{
    [Fact]
    public async Task AtomicJsonStoreHandlesBackupRecoveryUnknownKeysHighSchemaAndBaselineHash()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-m11-json-");
        try
        {
            var path = Path.Combine(dir.FullName, "course.json");
            var manifest = new CourseManifestPayload { Id = "c1", Title = "原课程" };
            var hash1 = await AtomicJsonStore.WriteAsync(
                path, manifest, ContractsJsonContext.Default.CourseManifestPayload, 1, manifest.SchemaVersion,
                cancellationToken: TestContext.Current.CancellationToken);

            // 基线哈希不匹配必须拒绝覆盖。
            await Assert.ThrowsAsync<BaselineHashMismatchException>(() =>
                AtomicJsonStore.WriteAsync(
                    path, manifest with { Title = "冲突" }, ContractsJsonContext.Default.CourseManifestPayload,
                    1, 1, expectedBaselineHash: "sha256:wrong", cancellationToken: TestContext.Current.CancellationToken));

            // 正常更新产生 .bak 副本；随后破坏主文件必须回退读取 .bak。
            await AtomicJsonStore.WriteAsync(
                path, manifest with { Title = "新版课程" }, ContractsJsonContext.Default.CourseManifestPayload,
                1, 1, expectedBaselineHash: hash1, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(File.Exists(path + ".bak"));

            await File.WriteAllTextAsync(path, "{ broken json", TestContext.Current.CancellationToken);
            var recovered = await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.CourseManifestPayload, TestContext.Current.CancellationToken);
            Assert.True(recovered.RecoveredFromBackup);
            Assert.Equal("原课程", recovered.Value?.Title);

            // 未知键无损保留 + 未知未来块透传。
            var futurePath = Path.Combine(dir.FullName, "future-topic.json");
            const string withUnknown = """
                {
                  "schema_version": 1,
                  "topic_id": "t01",
                  "future_top_key": "keep_me",
                  "lessons": [
                    {
                      "id": "l1", "title": "课1",
                      "steps": [[{ "type": "future_block", "custom_field": 42 }]]
                    }
                  ]
                }
                """;
            await File.WriteAllTextAsync(futurePath, withUnknown, TestContext.Current.CancellationToken);
            var readTopic = await AtomicJsonStore.ReadAsync(futurePath, ContractsJsonContext.Default.TopicFilePayload, TestContext.Current.CancellationToken);
            Assert.NotNull(readTopic.Value);
            Assert.True(readTopic.Value.ExtraFields?.ContainsKey("future_top_key"));
            Assert.Equal("future_block", readTopic.Value.Lessons[0].Steps[0][0].Type);

            await AtomicJsonStore.WriteAsync(futurePath, readTopic.Value, ContractsJsonContext.Default.TopicFilePayload, 1, 1, cancellationToken: TestContext.Current.CancellationToken);
            var savedText = await File.ReadAllTextAsync(futurePath, TestContext.Current.CancellationToken);
            Assert.Contains("\"future_top_key\":\"keep_me\"", savedText, StringComparison.Ordinal);
            Assert.Contains("\"custom_field\":42", savedText, StringComparison.Ordinal);

            // 高于当前支持版本的 schema_version 必须拒绝保存。
            var highVerPath = Path.Combine(dir.FullName, "high-ver.json");
            await File.WriteAllTextAsync(highVerPath, """{"schema_version":999,"id":"c1","title":"未来"}""", TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<SchemaVersionMismatchException>(() =>
                AtomicJsonStore.WriteAsync(highVerPath, manifest, ContractsJsonContext.Default.CourseManifestPayload, 1, 1, cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task EncryptedConfigStoreRoundTripsWithAesGcmAndRejectsTampering()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-m11-enc-");
        try
        {
            var encPath = Path.Combine(dir.FullName, "config.enc");
            var store = new EncryptedConfigStore(new InMemoryMasterKeyProvider());
            var secret = Encoding.UTF8.GetBytes("{\"api_key\":\"sk-test-never-log\"}");

            await store.SaveEncryptedAsync(encPath, secret, TestContext.Current.CancellationToken);
            var rawBytes = await File.ReadAllBytesAsync(encPath, TestContext.Current.CancellationToken);
            Assert.Equal("LFEC", Encoding.ASCII.GetString(rawBytes, 0, 4));
            Assert.DoesNotContain("sk-test-never-log", Encoding.UTF8.GetString(rawBytes), StringComparison.Ordinal);

            var decrypted = await store.LoadDecryptedAsync(encPath, TestContext.Current.CancellationToken);
            Assert.Equal(secret, decrypted);

            // 篡改密文最后一个字节必须抛出认证失败异常。
            rawBytes[^1] ^= 0xFF;
            await File.WriteAllBytesAsync(encPath, rawBytes, TestContext.Current.CancellationToken);
            await Assert.ThrowsAnyAsync<CryptographicException>(() =>
                store.LoadDecryptedAsync(encPath, TestContext.Current.CancellationToken));

            // Windows DPAPI 主密钥往返验证。
            if (OperatingSystem.IsWindows())
            {
                var dpapiStore = new EncryptedConfigStore(new WindowsDpapiMasterKeyProvider(Path.Combine(dir.FullName, "master.dpapi")));
                var dpapiEnc = Path.Combine(dir.FullName, "win.enc");
                await dpapiStore.SaveEncryptedAsync(dpapiEnc, secret, TestContext.Current.CancellationToken);
                Assert.Equal(secret, await dpapiStore.LoadDecryptedAsync(dpapiEnc, TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task CourseRepositoryInvalidatesConfirmedSourcePagesOnRawHashChange()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-m11-repo-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var source = new SourceManifestPayload
            {
                SourceId = "s01",
                Title = "讲义.pdf",
                SourceKind = "pdf",
                RawSha256 = "sha256:old",
                ConfirmedRawSha256 = "sha256:old",
                Pages = [new SourcePagePayload { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "页 1" }]
            };

            await repo.SaveSourceAsync("c1", source, TestContext.Current.CancellationToken);
            var intact = await repo.LoadSourceAsync("c1", "s01", TestContext.Current.CancellationToken);
            Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.Confirmed, intact!.Pages[0].Status);

            // 原文件字节哈希变化后，已确认页必须自动退回待检查（不变量 3）。
            await repo.SaveSourceAsync("c1", source with { RawSha256 = "sha256:changed" }, TestContext.Current.CancellationToken);
            var invalidated = await repo.LoadSourceAsync("c1", "s01", TestContext.Current.CancellationToken);
            Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.PendingCheck, invalidated!.Pages[0].Status);
            Assert.Null(invalidated.ConfirmedRawSha256);

            // 追加复习日志验证。
            var card = new FsrsCardStatePayload { CardId = "k1", DueUtc = DateTimeOffset.UtcNow };
            var log = new ReviewLogEntryPayload { EntryId = "r1", CardId = "k1", Rating = 3, ReviewedAtUtc = DateTimeOffset.UtcNow, Before = card, After = card };
            await repo.SaveReviewsAsync("c1", new ReviewsSnapshotPayload { Cards = new() { ["k1"] = card } }, log, TestContext.Current.CancellationToken);
            Assert.True(File.Exists(Path.Combine(repo.GetCourseDirectory("c1"), "reviews.jsonl")));
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }
}
