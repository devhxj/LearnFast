using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using LearnFast.Infrastructure.Speech;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>
/// 验证本地嵌入/重排/Silero VAD 运行时接线、加密配置持久化、旧词法库安全切换、动态窗口标题同步以及真实本地 ONNX 权重端到端验收。
/// </summary>
// 本组包含实权重计时，并会短暂改变进程的语言。避免同时运行渲染测试，让帧和断言读到不同语言。
[Collection("G5")]
public sealed class LocalModelsAndWiringTests(ITestOutputHelper output)
{
    [Fact]
    public async Task RuntimePersistsEmbeddingAndRerankConfigsDynamicallyAndHandlesLexicalIndexSafely()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-local-wiring-");
        try
        {
            var cfgDir = Path.Combine(dir.FullName, "cfg");
            var dataDir = Path.Combine(dir.FullName, "data");
            var sharedKeyProvider = new InMemoryMasterKeyProvider();

            using (var runtime = new DesktopAppRuntime(cfgDir, dataDir, sharedKeyProvider))
            {
                // 默认关闭以守护 G7 基线（纯词法 FTS5）
                Assert.Equal("disabled", runtime.EmbeddingConfig.ProviderType);
                Assert.Equal("disabled", runtime.RerankConfig.Mode);
                Assert.False(runtime.BuildCapabilitySnapshot().EmbeddingAvailable);
                Assert.False(runtime.BuildCapabilitySnapshot().RerankAvailable);

                // 先以纯词法模式建索引
                const string courseId = "c-switch";
                await runtime.CourseRepository.SaveManifestAsync(new CourseManifestPayload { Id = courseId, Title = "SwitchTest" }, cancellationToken: ct);
                var source = new SourceManifestPayload
                {
                    SourceId = "s1",
                    Title = "trig.pdf",
                    SourceKind = LearnFastDomainConstants.SourceKinds.Pdf,
                    RawSha256 = "h1",
                    ConfirmedRawSha256 = "h1",
                    Pages =
                    [
                        new SourcePagePayload { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "单位圆半径为 1，用于定义任意角的正弦与余弦。" },
                        new SourcePagePayload { PageNumber = 2, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "光合作用将光能转化为化学能储存在有机物中。" }
                    ]
                };
                await runtime.CourseRepository.SaveSourceAsync(courseId, source, ct);
                await runtime.RetrievalService.RebuildCourseIndexAsync(courseId, [source], cancellationToken: ct);

                // 保存含密钥的在线配置（落盘必须加密且不含明文密钥）
                await runtime.SaveEmbeddingConfigAsync(new EmbeddingConfigPayload
                {
                    ProviderType = "online",
                    Endpoint = "https://api.example.com/v1",
                    ApiKey = "sk-emb-secret-999",
                    OnlineConsent = false
                }, ct);
                await runtime.SaveRerankConfigAsync(new RerankConfigPayload
                {
                    Mode = "online",
                    Endpoint = "https://api.example.com/v1/rerank",
                    Model = "gte-rerank",
                    ApiKey = "sk-rerank-secret-888",
                    OnlineConsent = false
                }, ct);

                var embRaw = await File.ReadAllBytesAsync(Path.Combine(cfgDir, "embedding", "config.enc"), ct);
                var rerankRaw = await File.ReadAllBytesAsync(Path.Combine(cfgDir, "rerank", "config.enc"), ct);
                Assert.DoesNotContain("sk-emb-secret-999", Encoding.UTF8.GetString(embRaw), StringComparison.Ordinal);
                Assert.DoesNotContain("sk-rerank-secret-888", Encoding.UTF8.GetString(rerankRaw), StringComparison.Ordinal);

                // 未勾选 OnlineConsent 时仍安全降级，检索旧词法库不报错。
                Assert.False(runtime.BuildCapabilitySnapshot().EmbeddingAvailable);
                Assert.False(runtime.BuildCapabilitySnapshot().RerankAvailable);
                var hits = await runtime.RetrievalService.SearchAsync(courseId, "单位圆", topK: 2, cancellationToken: ct);
                Assert.NotEmpty(hits);
                Assert.False(hits[0].UsedVector);
                Assert.False(hits[0].UsedRerank);

                // 触发低内存回调不得抛异常（覆盖水彩背景、嵌入、重排、VAD 会话清理）
                runtime.Lifecycle.OnLowMemory();
            }

            // 重启组合根后（复用同一主密钥）能正确恢复已加密保存的嵌入与重排配置
            using (var reloaded = new DesktopAppRuntime(cfgDir, dataDir, sharedKeyProvider))
            {
                Assert.Equal("online", reloaded.EmbeddingConfig.ProviderType);
                Assert.Equal("sk-emb-secret-999", reloaded.EmbeddingConfig.ApiKey);
                Assert.Equal("online", reloaded.RerankConfig.Mode);
                Assert.Equal("sk-rerank-secret-888", reloaded.RerankConfig.ApiKey);
            }
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void MissingLocalWeightsDegradeGracefullyForRerankerAndSileroVad()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-missing-models-");
        try
        {
            // 1. LocalBgeRerankClient 缺文件与 SHA-256 篡改校验
            using var localRerank = new LocalBgeRerankClient();
            Assert.False(localRerank.IsAvailable(new RerankConfigPayload { Mode = "local", LocalModelDir = dir.FullName }));

            using var rerankService = new RerankService(new RerankConfigPayload { Mode = "local", LocalModelDir = dir.FullName });
            Assert.False(rerankService.IsAvailable);

            // 2. SileroVadService 缺文件时静默不可用，TrimSilence 原样保留音频不阻断业务
            using var vad = new SileroVadService(Path.Combine(dir.FullName, "missing_silero.onnx"));
            Assert.False(vad.IsAvailable);
            var pcm = new float[1024];
            pcm[10] = 0.25f;
            Assert.Equal(0f, vad.EvaluateFrame(pcm.AsSpan(0, 512)));
            Assert.Empty(vad.DetectSegments(pcm));
            var preserved = vad.TrimSilence(pcm);
            Assert.Equal(pcm.Length, preserved.Length);
            Assert.Equal(0.25f, preserved[10]);
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("settings.provider", null)]
    [InlineData("settings.local_dir", "settings.retrieval.mode_local_bge")]
    [InlineData("speech.zipformer", null)]
    public void LanguageChangesKeepTheSettingsDraftCaretAndScrollPosition(string fieldKey, string? enable)
    {
        var previous = AppStrings.CurrentCulture;
        using var ui = new InteractionWindow(1280, 800);
        try
        {
            AppStrings.SetCulture("zh-Hans");
            var page = new MainPage
            {
                InitialTab = MainPage.TabSettings, SoftwareMode = true, SystemPrefersReducedMotion = true
            };
            ui.Mount(page);
            if (enable is not null)
            {
                ui.Reveal(AppStrings.Get(enable), "button");
                ui.Click(AppStrings.Get(enable));
            }
            var scroll = ui.Reveal(AppStrings.Get(fieldKey), "textbox");
            ui.Type(AppStrings.Get(fieldKey), "draft");
            var field = Assert.IsType<InputElement>(ui.Host.Root.FocusManager.FocusedElement);
            var value = field.Value;
            var caret = field.SelectionStart;
            Assert.Contains("draft", value);
            scroll.JumpTo(0, scroll.OffsetY + 64);
            ui.Frame();
            var offset = scroll.OffsetY;
            Assert.True(offset > 0);
            foreach (var language in new[] { "ja", "ko", "en", "zh-Hans" })
            {
                page.SetLanguage(language);
                ui.Frame();
                var name = AppStrings.GetForCulture(fieldKey, language);
                var editor = ui.Host.Root.Accessibility.FindByName(name).First(n => n.Role == "textbox");
                Assert.Same(field, editor.Element);
                Assert.Same(field, ui.Host.Root.FocusManager.FocusedElement);
                Assert.Equal(value, field.Value);
                Assert.Equal(caret, field.SelectionStart);
                Assert.Equal(offset, scroll.OffsetY);
                if (OperatingSystem.IsLinux())
                    Assert.Equal(["system-ui", "sans-serif"], field.ComputedStyle!.FontFamily.Families.Select(f => f.Name));
            }
        }
        finally { AppStrings.SetCulture(previous); }
    }

    [Fact]
    public void SwitchingLanguageUpdatesHostWindowTitleImmediatelyWithoutRestart()
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "Initial", Size = new Size(1024, 680) };
        var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var prevCulture = AppStrings.CurrentCulture;
        try
        {
            var observedTitles = new List<string>();
            var page = new MainPage
            {
                SoftwareMode = true,
                InitialTab = MainPage.TabSettings,
                InitialThemeMode = "warm_paper",
                OnWindowTitleChanged = title =>
                {
                    observedTitles.Add(title);
                    window.SetTitle(title);
                }
            };
            host.Mount(page);
            host.RunFrame();

            page.SetLanguage(LearnFastDomainConstants.UiLocales.En);
            host.RunFrame();
            Assert.Equal("LearnFast", window.Title);

            page.SetLanguage(LearnFastDomainConstants.UiLocales.ZhHans);
            host.RunFrame();
            Assert.Equal(AppStrings.ProductDisplayName, window.Title);

            page.SetLanguage(LearnFastDomainConstants.UiLocales.Ja);
            host.RunFrame();
            Assert.Equal("LearnFast", window.Title);
            Assert.Equal(["LearnFast", AppStrings.ProductDisplayName, "LearnFast"], observedTitles);
        }
        finally
        {
            AppStrings.SetCulture(prevCulture);
        }
    }

    [Fact]
    public async Task RealLocalModels_EndToEndHybridRetrievalAndRerankingAndSileroVad_WhenWeightsPresent()
    {
        var ct = TestContext.Current.CancellationToken;
        var embDir = LocalModelLocator.ResolveEmbeddingModelDir(null);
        var rerankDir = LocalModelLocator.ResolveRerankerModelDir(null);
        var vadPath = LocalModelLocator.ResolveSileroVadModelPath(null);

        if (embDir is null || rerankDir is null || vadPath is null)
        {
            Assert.NotEqual("1", Environment.GetEnvironmentVariable("LEARNFAST_REQUIRE_MODELS"));
            output.WriteLine("[SKIP-GUARD] 本地 models/ 权重目录在当前环境未安装，已跳过真实权重端到端推理（CI 仅走 G7 基线）。");
            return;
        }

        // 1. 真实权重本地重排 6/6 基准对拍 + SHA-256 篡改拒绝验证
        using (var localRerank = new LocalBgeRerankClient())
        {
            var tamperedCfg = new RerankConfigPayload
            {
                Mode = "local",
                LocalModelDir = rerankDir,
                ExpectedModelSha256 = "sha256:0000000000000000000000000000000000000000000000000000000000000000",
                TopK = 3
            };
            var rejected = await localRerank.ScoreAsync("什么是单位圆", ["单位圆是半径为 1 的圆。"], tamperedCfg, ct);
            Assert.Null(rejected);

            var validCfg = new RerankConfigPayload
            {
                Mode = "local",
                LocalModelDir = rerankDir,
                ExpectedModelSha256 = "dd98f3e67837d23210a6b7550c08cced4f61845b940ac45be3565840a10f3244",
                TopK = 3
            };

            (string Query, string[] Docs)[] cases =
            [
                ("120 度角的参考角是多少度", ["今天中午吃了一碗牛肉面。", "120 度位于第二象限，参考角等于 180 度减去 120 度，即 60 度。", "光合作用发生在叶绿体中。"]),
                ("什么是单位圆", ["二次方程求根公式与判别式。", "单位圆是以原点为圆心、半径为 1 的圆，常用于定义任意角的三角函数。", "今天中午吃了一碗牛肉面。"]),
                ("Why do we use flashcards for review", ["Water boils at 100 degrees Celsius.", "Flashcards encourage active recall and spaced repetition to strengthen long-term memory.", "The capital of France is Paris."]),
                ("光圈的大小怎样影响景深", ["提高 ISO 感光度可以在暗光下提亮画面，但会增加画面噪点。", "光圈越大（f 值越小），进光量越多，景深越浅，背景虚化越明显。", "快门速度决定运动物体是否被凝固。"]),
                ("怎样求直角三角形的斜边", ["直角三角形的两个锐角互余，它们的和等于 90 度。", "根据勾股定理，直角三角形斜边的平方等于两条直角边的平方和。", "等边三角形的三条边长度相等。"]),
                ("What causes the seasons on Earth", ["The Moon orbits Earth roughly every 27.3 days and causes ocean tides.", "Earth's seasons are caused by the 23.5-degree axial tilt as it orbits the Sun.", "Jupiter is the largest planet in the solar system."])
            ];

            var swRerank = Stopwatch.StartNew();
            foreach (var (q, docs) in cases)
            {
                var scored = await localRerank.ScoreAsync(q, docs, validCfg, ct);
                Assert.NotNull(scored);
                Assert.Equal(3, scored!.Count);
                Assert.Equal(1, scored[0].Index); // 索引 1 始终为最相关文档
                Assert.True(scored[0].Score > scored[1].Score);
            }

            swRerank.Stop();
            output.WriteLine($"[REAL-LOCAL] bge-reranker-base-int8 6 queries (18 pairs, incl. cold load + SHA256 verify): {swRerank.ElapsedMilliseconds} ms");
        }

        // 2. 经由完整 DesktopAppRuntime 跑通真实 BGE Small INT8 向量入库 + sqlite-vec RRF + 本地 BGE Reranker 重排全链路
        var dir = Directory.CreateTempSubdirectory("learnfast-real-e2e-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "cfg"), Path.Combine(dir.FullName, "data"), new InMemoryMasterKeyProvider());
            await runtime.SaveEmbeddingConfigAsync(new EmbeddingConfigPayload
            {
                ProviderType = "local",
                LocalModelDir = embDir,
                Model = "bge-small-zh-v1.5-int8",
                Dimensions = 512
            }, ct);
            await runtime.SaveRerankConfigAsync(new RerankConfigPayload
            {
                Mode = "local",
                LocalModelDir = rerankDir,
                TopK = 8
            }, ct);

            var caps = runtime.BuildCapabilitySnapshot();
            Assert.True(caps.EmbeddingAvailable);
            Assert.True(caps.RerankAvailable);

            const string courseId = "c-real-v9";
            await runtime.CourseRepository.SaveManifestAsync(new CourseManifestPayload { Id = courseId, Title = "V9 Real Weights" }, cancellationToken: ct);
            var pages = new List<SourcePagePayload>
            {
                new() { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "光圈越大（f 值越小），进光量越多，景深越浅，背景虚化越明显。" },
                new() { PageNumber = 2, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "提高 ISO 感光度可以在暗光下提亮画面，但会增加画面噪点。" },
                new() { PageNumber = 3, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "根据勾股定理，直角三角形斜边的平方等于两条直角边的平方和。" },
                new() { PageNumber = 4, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "直角三角形的两个锐角互余，它们的和等于 90 度。" },
                new() { PageNumber = 5, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "单位圆是以原点为圆心、半径为 1 的圆，常用于定义任意角的三角函数。" },
                new() { PageNumber = 6, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "Earth's seasons are caused by the 23.5-degree axial tilt as it orbits the Sun." },
                new() { PageNumber = 7, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "The Moon orbits Earth roughly every 27.3 days and causes ocean tides." },
                new() { PageNumber = 8, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "Flashcards encourage active recall and spaced repetition to strengthen long-term memory." }
            };
            var source = new SourceManifestPayload
            {
                SourceId = "s_real",
                Title = "real-bench.pdf",
                SourceKind = LearnFastDomainConstants.SourceKinds.Pdf,
                RawSha256 = "sha256:real",
                ConfirmedRawSha256 = "sha256:real",
                Pages = pages
            };

            await runtime.CourseRepository.SaveSourceAsync(courseId, source, ct);
            var swIndex = Stopwatch.StartNew();
            var count = await runtime.RetrievalService.RebuildCourseIndexAsync(courseId, [source], cancellationToken: ct);
            swIndex.Stop();
            Assert.Equal(8, count);

            // 热身 + 真实查询（中英文跨语/难干扰项）
            var swQueryCold = Stopwatch.StartNew();
            var hits1 = await runtime.RetrievalService.SearchAsync(courseId, "光圈大小怎样影响景深", topK: 3, candidates: 8, ct);
            swQueryCold.Stop();
            Assert.NotEmpty(hits1);
            Assert.Equal(1, hits1[0].Locator.Page);
            Assert.True(hits1[0].UsedVector);
            Assert.True(hits1[0].UsedRerank);

            var swQueryWarm = Stopwatch.StartNew();
            var hits2 = await runtime.RetrievalService.SearchAsync(courseId, "The unit circle has radius one", topK: 3, candidates: 8, ct);
            swQueryWarm.Stop();
            Assert.NotEmpty(hits2);
            Assert.Equal(5, hits2[0].Locator.Page); // 英文查询跨语言命中中文单位圆页面！
            Assert.True(hits2[0].UsedVector);
            Assert.True(hits2[0].UsedRerank);

            var folder = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../artifacts"));
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "G5-models.txt"),
                $"[G5] BGE index_8_chunks_ms={swIndex.ElapsedMilliseconds}, query_cold_ms={swQueryCold.ElapsedMilliseconds}, query_warm_ms={swQueryWarm.ElapsedMilliseconds}", ct);
            // 课程词条短文基准。使用不同的检索词，计时包括查询嵌入、打开库、向量融合和可选重排。
            var notes = Enumerable.Range(1, 1000).Select(i => new SourcePagePayload
            {
                PageNumber = i, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed,
                Text = $"正方形边长 {i}，周长 {4 * i}。"
            }).ToArray();
            source = source with { Pages = notes };
            await runtime.CourseRepository.SaveSourceAsync(courseId, source, ct);
            var built = await runtime.RetrievalService.RebuildCourseIndexAsync(courseId, [source], cancellationToken: ct);
            Assert.Equal(1000, built);
            foreach (var withRerank in new[] { true, false })
            {
                if (!withRerank) await runtime.SaveRerankConfigAsync(new RerankConfigPayload { Mode = "disabled" }, ct);
                var timer = Stopwatch.StartNew();
                for (var i = 1; i <= 5; i++)
                {
                    var found = await runtime.RetrievalService.SearchAsync(courseId, $"边长 {i * 10}", topK: 8, candidates: 8, ct);
                    Assert.Equal(8, found.Count);
                    Assert.All(found, hit => { Assert.True(hit.UsedVector); Assert.Equal(withRerank, hit.UsedRerank); });
                }
                var average = timer.Elapsed.TotalMilliseconds / 5;
                var line = $"[G5] hybrid_1000_top8_rerank={withRerank} avg_ms={average:F2}";
                output.WriteLine(line);
                await File.AppendAllTextAsync(Path.Combine(folder, "G5-models.txt"), Environment.NewLine + line, ct);
                Assert.True(average < (withRerank ? 350 : 60), line);
            }
            output.WriteLine($"[REAL-V9] index_8_chunks_ms={swIndex.ElapsedMilliseconds}, query_cold_ms={swQueryCold.ElapsedMilliseconds}, query_warm_ms={swQueryWarm.ElapsedMilliseconds}");
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }

        // 3. 真实 Silero VAD ONNX 静音检测与 PCM16 裁剪验证
        using (var vad = new SileroVadService(vadPath))
        {
            Assert.True(vad.IsAvailable);

            // 构造 2.4 秒 16 kHz 单声道音频：前 0.6s 静音 + 中间 1.2s 类人声基频谐波 + 尾 0.6s 静音
            const int sr = SileroVadService.SampleRateHz;
            var totalSamples = (int)(2.4 * sr);
            var pcm = new float[totalSamples];
            var speechStart = (int)(0.6 * sr);
            var speechEnd = (int)(1.8 * sr);
            for (var i = speechStart; i < speechEnd; i++)
            {
                var t = i / (double)sr;
                var env = 0.5 + 0.5 * Math.Sin(2.0 * Math.PI * 4.0 * t);
                pcm[i] = (float)(0.25 * env * (Math.Sin(2 * Math.PI * 180 * t) + 0.6 * Math.Sin(2 * Math.PI * 540 * t) + 0.4 * Math.Sin(2 * Math.PI * 1260 * t)));
            }

            var swVad = Stopwatch.StartNew();
            var segments = vad.DetectSegments(pcm, speechThreshold: 0.4f);
            swVad.Stop();
            Assert.NotEmpty(segments);
            Assert.True(segments[0].StartSeconds >= 0.4 && segments[0].EndSeconds <= 2.1);

            var trimmed = vad.TrimSilence(pcm, speechThreshold: 0.4f);
            Assert.True(trimmed.Length > 0 && trimmed.Length < pcm.Length);

            // 验证 PCM16 小端字节解码入口
            var pcm16 = new byte[pcm.Length * 2];
            for (var i = 0; i < pcm.Length; i++)
            {
                var s16 = (short)Math.Clamp((int)(pcm[i] * 32767f), short.MinValue, short.MaxValue);
                BinaryPrimitives.WriteInt16LittleEndian(pcm16.AsSpan(i * 2, 2), s16);
            }

            var segmentsFromBytes = vad.DetectSegmentsFromPcm16(pcm16, speechThreshold: 0.4f);
            Assert.Equal(segments.Count, segmentsFromBytes.Count);
            output.WriteLine($"[REAL-VAD] silero_vad 2.4s_audio_ms={swVad.ElapsedMilliseconds}, segments={segments.Count}, trimmed_ratio={(double)trimmed.Length / pcm.Length:F2}");
        }
    }
}
