using System.IO.Compression;
using System.Net;
using System.Text;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Enhancers;
using LearnFast.Infrastructure.Grading;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Packaging;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using LearnFast.Infrastructure.Speech;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class M23AndM24EndToEndAndUiTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task OpenEndedGradingService_SupportsMultiGraderMedianJudgeAndSelfGrade()
    {
        var ct = TestContext.Current.CancellationToken;
        var ex = new ExercisePayload
        {
            Id = "oe1",
            Type = LearnFastDomainConstants.ExerciseTypes.OpenEnded,
            TopicId = "t01",
            Prompt = "解释参考角定义。",
            RubricCriteria =
            [
                new RubricCriterionPayload("c1", "定义准确", 6),
                new RubricCriterionPayload("c2", "象限举例", 4)
            ]
        };

        var idx = 0;
        string[] responses =
        [
            """{"score":0.40,"feedback":"缺例子"}""",
            """{"score":0.60,"feedback":"基本正确"}""",
            """{"score":0.90,"feedback":"完整"}""",
            """{"score":0.72,"feedback":"综合折中"}"""
        ];
        var service = new OpenEndedGradingService(() => new FakeChatClient([FakeChatTurn.Text(responses[idx++])]));
        var result = await service.GradeAsync(ex, "参考角是终边到 x 轴的锐角。", useMultiGrader: true, graderCount: 3, ct);

        Assert.True(result.UsedMultiGrader);
        Assert.True(result.UsedJudgeTieBreak);
        Assert.Equal(0.72, result.NormalizedScore, 2);

        var selfGraded = OpenEndedGradingService.CreateSelfGraded(ex, new Dictionary<string, double> { ["c1"] = 6, ["c2"] = 2 });
        Assert.True(selfGraded.SelfGraded);
        Assert.Equal(0.8, selfGraded.NormalizedScore, 4);
    }

    [Fact]
    public async Task TtsService_CachesAudioByKeySkipsMissingSpokenTextAndDegradesCleanly()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-m24-tts-");
        try
        {
            var disabled = new TtsService(() => new EnhancerProviderCardPayload { Enabled = false }, dir.FullName);
            await Assert.ThrowsAsync<TtsUnavailableException>(() => disabled.SynthesizeAsync("你好", "v1", 1.0, ct));

            var backend = new FakeLocalTtsBackend();
            var local = new TtsService(
                () => new EnhancerProviderCardPayload { Enabled = true, ProviderType = "local", Voice = "zh_1", Speed = 1.0 },
                dir.FullName,
                backend);

            using (var s1 = await local.SynthesizeAsync("单位圆半径为 1。", "zh_1", 1.0, ct))
            {
                Assert.True(s1.Length > 0);
            }

            using (var s2 = await local.SynthesizeAsync("单位圆半径为 1。", "zh_1", 1.0, ct))
            {
                Assert.True(s2.Length > 0);
            }

            Assert.Equal(1, backend.Calls);
            Assert.Equal(1, local.CacheMisses);
            Assert.Equal(1, local.CacheHits);
            Assert.NotEqual(local.ComputeCacheKey("你好", "zh_1", 1.0), local.ComputeCacheKey("你好", "zh_1", 1.5));

            // 公式块无 spoken_text 跳过朗读
            Assert.Null(TtsService.BuildSpeakableTextForBlock(new ContentBlockPayload { Type = "formula", Latex = "x^2" }));
            Assert.Equal("x 的平方", TtsService.BuildSpeakableTextForBlock(new ContentBlockPayload { Type = "formula", Latex = "x^2", SpokenText = "x 的平方" }));
            Assert.Equal(2, TtsService.SplitSentences("第一句。第二句！").Count);
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task AudioIngestTranscriber_CreatesPendingCheckTimestampedPagesWithHotwords()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-m24-asr-");
        try
        {
            var audioFile = Path.Combine(dir.FullName, "lecture.wav");
            await File.WriteAllBytesAsync(audioFile, [1, 2, 3, 4], ct);
            var repo = new FileSystemCourseRepository(dir.FullName);
            var fakeRec = new FakeAudioRecognizer();
            var transcriber = new AudioIngestTranscriber(fakeRec, repo);

            var src = await transcriber.TranscribeToSourceAsync(
                "c1",
                "s_audio",
                audioFile,
                "第一讲录音",
                "zh",
                [new GlossaryEntryPayload("参考角", "终边到 x 轴锐角", ["reference angle"])],
                ct);

            Assert.Equal(LearnFastDomainConstants.SourceKinds.Audio, src.SourceKind);
            Assert.All(src.Pages, p => Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.PendingCheck, p.Status));
            Assert.Equal(12.5, src.Pages[0].StartSeconds);
            Assert.Contains("参考角", fakeRec.LastHotwords!);
            Assert.Contains("reference angle", fakeRec.LastHotwords!);
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task EnhancerClients_EnforceConsentAndPublicHttps()
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = new StubHttpHandler("""{"choices":[{"message":{"content":"x^2 + 1"}}],"data":[{"b64_json":"AQID"}]}""");
        using var http = new HttpClient(handler);

        // 未同意或内网 HTTP 地址一律返回 null（基线回退）
        var blocked = new EnhancerClients(() => new EnhancersConfigPayload
        {
            Vision = new EnhancerProviderCardPayload { Enabled = true, OnlineConsent = false, Endpoint = "https://api.example.com", ApiKey = "k", Model = "v" },
            ImageGeneration = new EnhancerProviderCardPayload { Enabled = true, OnlineConsent = true, Endpoint = "http://127.0.0.1:8080", ApiKey = "k", Model = "img" }
        }, http);
        Assert.Null(await blocked.TranscribeImageWithVisionAsync([1], "image/png", "转写", ct));
        Assert.Null(await blocked.GenerateImageAsync("unit circle", ct));

        var ready = new EnhancerClients(() => new EnhancersConfigPayload
        {
            Vision = new EnhancerProviderCardPayload { Enabled = true, OnlineConsent = true, Endpoint = "https://api.example.com", ApiKey = "k", Model = "vision-1" },
            ImageGeneration = new EnhancerProviderCardPayload { Enabled = true, OnlineConsent = true, Endpoint = "https://api.example.com", ApiKey = "k", Model = "img-1" }
        }, http);
        Assert.Equal("x^2 + 1", await ready.TranscribeImageWithVisionAsync([1], "image/png", "转写", ct));
        Assert.Equal(new byte[] { 1, 2, 3 }, await ready.GenerateImageAsync("unit circle", ct));
    }

    [Fact]
    public async Task ImportPublishesOnlyAfterIndexCommitAndPreservesUnknownBlocks()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-import-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var (manifest, topics, source, _) = BuiltinSampleCourseFactory.Create();
            await repo.SaveManifestAsync(manifest, cancellationToken: ct);
            await repo.SaveSourceAsync(manifest.Id, source, ct);
            var lesson = topics[0].Lessons[0];
            ContentBlockPayload unknown = new() { Type = "future_block", ExtraFields = new() { ["future"] = System.Text.Json.JsonDocument.Parse("42").RootElement.Clone() } };
            var updated = lesson with { Steps = [.. lesson.Steps, new[] { unknown }] };
            await repo.SaveTopicAsync(manifest.Id, topics[0] with { Lessons = [updated, .. topics[0].Lessons.Skip(1)] }, cancellationToken: ct);
            foreach (var topic in topics.Skip(1)) await repo.SaveTopicAsync(manifest.Id, topic, cancellationToken: ct);
            var path = Path.Combine(dir.FullName, "course.lfpack");
            var pack = new LfpackArchiveService(repo);
            await pack.ExportAsync(manifest.Id, path, cancellationToken: ct);
            using var rerank = new RerankService(new RerankConfigPayload { Mode = "disabled" });
            var retrieval = new HybridRetrievalService(repo, new DisabledEmbeddingClient(), () =>
            {
                Assert.False(Directory.Exists(repo.GetCourseDirectory("imported")));
                throw new IOException("index failed");
            }, rerank);
            var failing = new LfpackArchiveService(repo, retrieval);
            var error = await Assert.ThrowsAsync<IOException>(() => failing.ImportAsync(path, "imported", cancellationToken: ct));
            Assert.Equal("index failed", error.Message);
            Assert.Single(Directory.GetDirectories(Path.Combine(dir.FullName, "Courses")));
            await pack.ImportAsync(path, "imported", cancellationToken: ct);
            Assert.Equal(LearnFastDomainConstants.TrustLevels.ExternalUntrusted, (await repo.LoadSourceAsync("imported", source.SourceId, ct))!.TrustLevel);
            var block = (await repo.LoadTopicAsync("imported", topics[0].TopicId, ct))!.Lessons[0].Steps[^1][0];
            Assert.Equal("future_block", block.Type);
            Assert.Equal(42, block.ExtraFields!["future"].GetInt32());

            using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
                zip.GetEntry($"sources/{source.SourceId}/source.json")!.Delete();
            await Assert.ThrowsAsync<InvalidOperationException>(() => pack.ImportAsync(path, "missing", cancellationToken: ct));
            Assert.False(Directory.Exists(repo.GetCourseDirectory("missing")));
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void CourseValidationRejectsCrossTopicCollisionsWithoutReservingRejectedIds()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var validator = new LearnFast.Core.Validation.CourseValidator(new LearnFast.Core.Grading.GradingEngine());
        var ids = new LearnFast.Core.Validation.CourseValidator.CourseIds();
        var evidence = manifest.Citations.Keys.ToHashSet(StringComparer.Ordinal);
        var first = topics[0];
        var next = topics[1];
        Assert.True(validator.ValidateNextTopic(manifest, first, evidence, ids).IsValid);
        var collision = next with
        {
            Lessons = [.. next.Lessons, first.Lessons[0]],
            Exercises = [.. next.Exercises, first.Exercises[0]],
            Cards = [.. next.Cards, first.Cards[0]]
        };
        var result = validator.ValidateNextTopic(manifest, collision, evidence, ids);
        Assert.False(result.IsValid);
        Assert.Contains(result.Issues, issue => issue.Code == "duplicate_lesson_id");
        Assert.Contains(result.Issues, issue => issue.Code == "duplicate_exercise_id");
        Assert.Contains(result.Issues, issue => issue.Code == "duplicate_card_id");
        Assert.True(validator.ValidateNextTopic(manifest, next, evidence, ids).IsValid);
    }

    [Fact]
    public async Task LfpackExportImport_StripsSecretsGitRebuildsIndexMarksExternalAndRejectsRedTeamZips()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-m24-pack-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var (manifest, topics, seedSource, _) = BuiltinSampleCourseFactory.Create();
            // 故意标记原课为 external，导出时不应传播 external。
            await repo.SaveManifestAsync(manifest with { Origin = LearnFastDomainConstants.CourseOrigins.External }, cancellationToken: ct);
            foreach (var t in topics) await repo.SaveTopicAsync(manifest.Id, t, cancellationToken: ct);
            await repo.SaveSourceAsync(manifest.Id, seedSource with { Pages = seedSource.Pages.Select(p => p with { Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed }).ToList() }, ct);
            await repo.SaveProgressAsync(manifest.Id, new ProgressPayload { DailyStudySeconds = new() { ["2026-12-25"] = 600 } }, ct);

            // 投放敏感与运行期目录，导出必须全部排除。
            var srcCourseDir = repo.GetCourseDirectory(manifest.Id);
            Directory.CreateDirectory(Path.Combine(srcCourseDir, ".git"));
            await File.WriteAllTextAsync(Path.Combine(srcCourseDir, ".git", "HEAD"), "ref: refs/heads/main", ct);
            Directory.CreateDirectory(Path.Combine(srcCourseDir, "runs"));
            await File.WriteAllTextAsync(Path.Combine(srcCourseDir, "runs", "log.txt"), "secret-run", ct);
            await File.WriteAllTextAsync(Path.Combine(srcCourseDir, "leak.enc"), "ciphertext", ct);

            var retrieval = new HybridRetrievalService(repo, new DisabledEmbeddingClient(), new EmbeddingRequestOptions { ProviderType = "disabled" }, new RerankService(new RerankConfigPayload { Mode = "disabled" }));
            var packer = new LfpackArchiveService(repo, retrieval);
            var packPath = Path.Combine(dir.FullName, "sample.lfpack");

            var exported = await packer.ExportAsync(manifest.Id, packPath, includeProgress: false, BaseNow, ct);
            Assert.DoesNotContain(exported.Entries, e => e.RelativePath.Contains(".git", StringComparison.OrdinalIgnoreCase)
                || e.RelativePath.Contains("runs/", StringComparison.OrdinalIgnoreCase)
                || e.RelativePath.EndsWith(".enc", StringComparison.OrdinalIgnoreCase)
                || e.RelativePath.Equals("progress.json", StringComparison.OrdinalIgnoreCase));

            // 验证包内 course.json 不传播 external
            using (var zip = ZipFile.OpenRead(packPath))
            await using (var s = zip.GetEntry("course.json")!.Open())
            using (var r = new StreamReader(s))
            {
                var exportedCourseText = await r.ReadToEndAsync(ct);
                Assert.DoesNotContain("\"origin\":\"external\"", exportedCourseText, StringComparison.OrdinalIgnoreCase);
            }

            // 正常导入必须强制打上 origin = external 并重建 index.sqlite
            var imported = await packer.ImportAsync(packPath, "imported-c1", cancellationToken: ct);
            Assert.Equal(LearnFastDomainConstants.CourseOrigins.External, imported.Origin);
            Assert.True(File.Exists(Path.Combine(repo.GetCourseDirectory("imported-c1"), "index.sqlite")));

            // 红队负面用例：路径穿越
            var travPath = Path.Combine(dir.FullName, "evil_trav.lfpack");
            CreateCraftedZip(travPath, "../escape.txt", "boom");
            await Assert.ThrowsAsync<InvalidOperationException>(() => packer.ImportAsync(travPath, cancellationToken: ct));

            // 红队负面用例：Unix 符号链接 (0xA000)
            var symPath = Path.Combine(dir.FullName, "evil_sym.lfpack");
            CreateCraftedZip(symPath, "assets/link.txt", "target", isSymlink: true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => packer.ImportAsync(symPath, cancellationToken: ct));

            // 红队负面用例：高 schema_version 拒绝
            var verPath = Path.Combine(dir.FullName, "evil_ver.lfpack");
            CreateCraftedZip(verPath, "course.json", """{"schema_version":999,"id":"x","title":"x"}""", manifestSchemaVersion: 999);
            await Assert.ThrowsAsync<SchemaVersionMismatchException>(() => packer.ImportAsync(verPath, cancellationToken: ct));

            // 红队负面用例：单文件超限解压拒绝
            var bombPath = Path.Combine(dir.FullName, "evil_bomb.lfpack");
            CreateCraftedZip(bombPath, "topics/t01.json", new string('A', 2048));
            await Assert.ThrowsAsync<InvalidOperationException>(() => packer.ImportAsync(bombPath, maxSingleEntryBytes: 128, cancellationToken: ct));
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(MainPage.TabMistakes, "warm_paper")]
    [InlineData(MainPage.TabStats, "pine_ink")]
    [InlineData(MainPage.TabShare, "warm_paper")]
    public void HeadlessRendersM23AndM24ViewsAcrossThemes(string tab, string themeMode)
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast M2.3/M2.4", Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        host.Mount(new MainPage
        {
            SoftwareMode = true,
            InitialTab = tab,
            InitialThemeMode = themeMode,
            MistakeItems = [new MistakeBookViewItemPayload("e01", "t01", 0, 1, 2, BaseNow, true, "150° 的参考角是多少？")],
            StatsSnapshot = new LearningStatsPayload(
                5400,
                4,
                0.82,
                3,
                1,
                [new TopicMasteryStatPayload("t01", "参考角", 0.78, "稳固")],
                [new StudyHeatmapDayPayload("2026-12-24", 1200, 2), new StudyHeatmapDayPayload("2026-12-25", 4200, 4)]),
            EnhancersConfig = new EnhancersConfigPayload()
        });
        host.RunFrame();

        var snapshot = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snapshot);
        Assert.Equal(1024, snapshot.Width);
        Assert.Equal(680, snapshot.Height);
        var px = snapshot.GetPixel(1000, 650);
        Assert.True(themeMode == "pine_ink" ? px.R < 0.35f && px.G < 0.35f : px.R > 0.75f && px.G > 0.70f);
    }

    private static void CreateCraftedZip(string path, string entryName, string content, bool isSymlink = false, int manifestSchemaVersion = 1)
    {
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var manifest = $$"""{"format_version":1,"schema_version":{{manifestSchemaVersion}},"course_id":"evil","title":"evil","includes_progress":false,"created_at_utc":"2026-12-25T10:00:00Z","entries":[{"relative_path":"{{entryName}}","size_bytes":{{content.Length}},"sha256":"sha256:00"}]}""";
        var mEntry = zip.CreateEntry(LfpackArchiveService.ManifestEntryName);
        using (var mw = new StreamWriter(mEntry.Open())) mw.Write(manifest);

        var e = zip.CreateEntry(entryName);
        if (isSymlink)
        {
            e.ExternalAttributes = unchecked((int)(0xA1FFu << 16));
        }

        using var ew = new StreamWriter(e.Open());
        ew.Write(content);
    }

    private sealed class FakeLocalTtsBackend : ILocalTtsBackend
    {
        public int Calls { get; private set; }
        public bool IsReady => true;
        public Task<byte[]> SynthesizeWavAsync(string text, string voice, double speed, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult(Encoding.UTF8.GetBytes($"WAV:{voice}:{speed:F2}:{text}"));
        }
    }

    private sealed class FakeAudioRecognizer : ISpeechRecognizer
    {
        public IReadOnlyList<string>? LastHotwords { get; private set; }
        public async IAsyncEnumerable<SpeechTranscriptSegment> StreamAsync(Stream pcm16kMonoStream, string language = "auto", IReadOnlyList<string>? hotwords = null, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }

        public Task<IReadOnlyList<SpeechTranscriptSegment>> TranscribeAsync(string mediaFilePath, string language = "auto", IReadOnlyList<string>? hotwords = null, CancellationToken cancellationToken = default)
        {
            LastHotwords = hotwords;
            return Task.FromResult<IReadOnlyList<SpeechTranscriptSegment>>([new SpeechTranscriptSegment("参考角定义讲解", true, 12.5, 25.0)]);
        }
    }

    private sealed class StubHttpHandler(string jsonResponse) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(jsonResponse, Encoding.UTF8, "application/json")
            });
    }

    private sealed class DisabledEmbeddingClient : IEmbeddingClient
    {
        public bool IsAvailable(EmbeddingRequestOptions options) => false;
        public Task<EmbeddingBatchResult?> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingRequestOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmbeddingBatchResult?>(null);
    }
}
