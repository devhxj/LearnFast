using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using LearnFast.Infrastructure.Sqlite;
using Sdcb.SimdCodecs;
using Sdcb.SimdCodecs.Abstractions;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class IngestAndRetrievalM13Tests
{
    [Fact]
    public void PdfiumReadsProportionalDigitsAndAlignedPixelsAndClosesAfterFailure()
    {
        var dir = Directory.CreateTempSubdirectory("lf-pdf-");
        try
        {
            var path = Path.Combine(dir.FullName, "讲义 有空格.pdf");
            const string text = "Series 011 and 111 11";
            File.WriteAllBytes(path, BuildMinimalValidPdf(text));
            var reader = new PdfiumDocumentReaderAdapter();
            Assert.Throws<InvalidDataException>(() => reader.Open(path, maxPages: 0));
            using var document = reader.Open(path);
            Assert.Equal(1, document.PageCount);
            var line = Assert.Single(document.ReadText(1).Lines);
            Assert.Equal(text, line.Text);
            Assert.Throws<ArgumentOutOfRangeException>(() => document.ReadText(0));
            Assert.Throws<ArgumentOutOfRangeException>(() => document.Render(1, double.NaN));
            var bitmap = Assert.IsType<PdfPageBitmap>(document.Render(1, 150));
            Assert.Equal(1275, bitmap.WidthPx);
            Assert.Equal(1650, bitmap.HeightPx);
            Assert.Equal(0, bitmap.Stride % 4);
            Assert.InRange(bitmap.Stride - bitmap.WidthPx * 3, 0, 3);
            Assert.Equal(bitmap.Stride * bitmap.HeightPx, bitmap.Bgr24Pixels.Length);
            Assert.Contains((byte)0, bitmap.Bgr24Pixels);
            Assert.Equal(line, Assert.Single(document.ReadText(1).Lines));
            document.Dispose();
            Assert.Throws<ObjectDisposedException>(() => document.Render(1, 150));
            File.Delete(path);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void SubtitleParserHandlesSrtAndVttWithTagStrippingAndTimeSegments()
    {
        const string srt = """
            1
            00:00:01,200 --> 00:00:05,500
            <i>欢迎学习</i>参考角概念

            2
            00:00:06,000 --> 00:00:12,000
            参考角总是锐角

            3
            00:00:35,000 --> 00:00:40,000
            进入第二段例题
            """;

        var srtPages = SubtitleParser.Parse(srt, segmentTargetSeconds: 30.0);
        Assert.Equal(2, srtPages.Count);
        Assert.Equal(1.2, srtPages[0].StartSeconds);
        Assert.Equal(12.0, srtPages[0].EndSeconds);
        Assert.Contains("欢迎学习参考角概念", srtPages[0].Text, StringComparison.Ordinal);
        Assert.DoesNotContain("<i>", srtPages[0].Text, StringComparison.Ordinal);
        Assert.Equal(35.0, srtPages[1].StartSeconds);

        const string vtt = """
            WEBVTT

            NOTE ignore comment

            00:05.500 --> 00:09.000
            <c.hi>Unit circle</c> review
            """;

        var vttPages = SubtitleParser.Parse(vtt);
        Assert.Single(vttPages);
        Assert.Equal("Unit circle review", vttPages[0].Text);
        Assert.Equal(5.5, vttPages[0].StartSeconds);
    }

    [Fact]
    public async Task IngestServiceProcessesPdfPptxImageSubtitleTopicSeedAndIsolatesFailures()
    {
        var tempDir = Directory.CreateTempSubdirectory("learnfast-m13-ingest-");
        try
        {
            var appDll = Path.Combine(AppContext.BaseDirectory, "LearnFast.dll");
            Assert.True(File.Exists(appDll), $"未找到宿主程序集: {appDll}");

            var repo = new FileSystemCourseRepository(tempDir.FullName);
            var worker = new IngestWorkerClient("dotnet", appDll);
            var service = new FileSystemIngestService(repo, worker, jobTimeout: TimeSpan.FromSeconds(30), enableOcr: false, renderPdfImages: true);

            // 1. 自制最小合法 PDF 1.4（纯文本层）→ PDFium 提取文字 + 渲染 PNG 页图 + 暂存清理
            var pdfPath = Path.Combine(tempDir.FullName, "sample.pdf");
            await File.WriteAllBytesAsync(pdfPath, BuildMinimalValidPdf("Reference Angle 30 deg"), TestContext.Current.CancellationToken);
            var pdfManifest = await service.IngestSourceAsync("c1", "s_pdf", pdfPath, "三角讲义", cancellationToken: TestContext.Current.CancellationToken);
            Assert.Single(pdfManifest.Pages);
            Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.PendingCheck, pdfManifest.Pages[0].Status);
            Assert.Contains("Reference Angle 30", pdfManifest.Pages[0].Text, StringComparison.Ordinal);
            Assert.NotNull(pdfManifest.Pages[0].ImagePath);
            var committedPng = Path.Combine(repo.GetCourseDirectory("c1"), "sources", "s_pdf", pdfManifest.Pages[0].ImagePath!);
            Assert.True(File.Exists(committedPng));

            // 2. 损坏 PDF → 不拖垮主进程，落盘标记 failed，且清理暂存目录
            var badPdfPath = Path.Combine(tempDir.FullName, "broken.pdf");
            await File.WriteAllBytesAsync(badPdfPath, Encoding.ASCII.GetBytes("%PDF-1.4 garbage corrupted payload"), TestContext.Current.CancellationToken);
            var badManifest = await service.IngestSourceAsync("c1", "s_bad", badPdfPath, "损坏文件", cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.Failed, badManifest.Pages[0].Status);

            var tmpIngestRoot = Path.Combine(repo.GetCourseDirectory("c1"), "runs", "tmp-ingest");
            Assert.True(!Directory.Exists(tmpIngestRoot) || !Directory.EnumerateFileSystemEntries(tmpIngestRoot).Any());

            // 3. 含路径穿越的恶意 PPTX → 被安全 ZIP 拦截并标记 failed，不拖垮主进程
            var evilPptxPath = Path.Combine(tempDir.FullName, "evil.pptx");
            await WriteTraversalZipAsync(evilPptxPath, TestContext.Current.CancellationToken);
            var evilManifest = await service.IngestSourceAsync("c1", "s_evil", evilPptxPath, "恶意课件", cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.Failed, evilManifest.Pages[0].Status);

            // 4. 图片在关闭 OCR 时必须显式标记 pending_ocr（绝不静默跳过）
            var imgPath = Path.Combine(tempDir.FullName, "board.png");
            await WriteSyntheticPngAsync(imgPath, 160, 80, TestContext.Current.CancellationToken);
            var imgManifest = await service.IngestSourceAsync("c1", "s_img", imgPath, "白板照片", cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.PendingOcr, imgManifest.Pages[0].Status);
            Assert.NotNull(imgManifest.Pages[0].ImagePath);
            var image = new SourcePageImage("c1", "s_img", imgManifest.Pages[0].ImagePath!);
            var preview = await service.LoadPreviewAsync(image, TestContext.Current.CancellationToken);
            Assert.Equal((160, 80), (preview.Width, preview.Height));
            Assert.Equal(160 * 80 * 4, preview.Rgba.Length);
            var largeFile = Path.Combine(repo.GetCourseDirectory("c1"), "sources", "s_img", "pages", "large.png");
            await WriteSyntheticPngAsync(largeFile, 3001, 103, TestContext.Current.CancellationToken);
            var large = await service.LoadPreviewAsync(image with { ImagePath = "pages/large.png" }, TestContext.Current.CancellationToken);
            Assert.InRange(large.Width, 1500, 1501);
            Assert.InRange(large.Height, 51, 52);
            Assert.Equal(large.Width * large.Height * 4, large.Rgba.Length);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.LoadPreviewAsync(image with { ImagePath = "other/image.png" }, TestContext.Current.CancellationToken));
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.LoadPreviewAsync(image with { ImagePath = "pages/../outside.png" }, TestContext.Current.CancellationToken));
            var hugeHeader = await File.ReadAllBytesAsync(largeFile, TestContext.Current.CancellationToken);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(hugeHeader.AsSpan(16), int.MaxValue);
            await File.WriteAllBytesAsync(largeFile, hugeHeader, TestContext.Current.CancellationToken);
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                service.ReadPagePngAsync(image with { ImagePath = "pages/large.png" }, TestContext.Current.CancellationToken));

            // 5. 字幕解析与零资料 topic_seed 生成
            var srtPath = Path.Combine(tempDir.FullName, "lecture.srt");
            await File.WriteAllTextAsync(srtPath, "1\n00:00:01,000 --> 00:00:04,000\nLimits and continuity\n", TestContext.Current.CancellationToken);
            var subManifest = await service.IngestSourceAsync("c1", "s_sub", srtPath, "课程录像", cancellationToken: TestContext.Current.CancellationToken);
            Assert.Single(subManifest.Pages);
            Assert.Equal(1.0, subManifest.Pages[0].StartSeconds);

            var seed = await service.CreateTopicSeedAsync("c1", "s_seed", "微积分", "掌握极限与导数", "第1周：极限", TestContext.Current.CancellationToken);
            Assert.Equal(LearnFastDomainConstants.SourceKinds.TopicSeed, seed.SourceKind);
            Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.Confirmed, seed.Pages[0].Status);

            // 6. 验证原文件字节哈希变动后，已确认页自动退回 pending_check（不变量 3）
            var confirmed = pdfManifest with
            {
                ConfirmedRawSha256 = pdfManifest.RawSha256,
                Pages = [pdfManifest.Pages[0] with { Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed }]
            };
            await repo.SaveSourceAsync("c1", confirmed, TestContext.Current.CancellationToken);
            await repo.SaveSourceAsync("c1", confirmed with { RawSha256 = "sha256:tampered" }, TestContext.Current.CancellationToken);
            var reloaded = await repo.LoadSourceAsync("c1", "s_pdf", TestContext.Current.CancellationToken);
            Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.PendingCheck, reloaded!.Pages[0].Status);
        }
        finally
        {
            if (tempDir.Exists) tempDir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task HybridRetrievalSupportsLexicalFallbackInvertedTableVectorRrfRerankAndBenchmark()
    {
        var tempDir = Directory.CreateTempSubdirectory("learnfast-m13-ret-");
        try
        {
            var repo = new FileSystemCourseRepository(tempDir.FullName);
            var pages = Enumerable.Range(1, 1_000).Select(i => new SourcePagePayload
            {
                PageNumber = i,
                Status = i == 999 ? LearnFastDomainConstants.SourcePageStatuses.PendingCheck : LearnFastDomainConstants.SourcePageStatuses.Confirmed,
                Text = i switch
                {
                    42 => "参考角 theta 始终是锐角，150 度的参考角等于 30 度。",
                    77 => "关于矩阵奇异值分解与特征值的基础概念。",
                    999 => "机密未确认页参考角不应被检索到",
                    _ => $"第 {i} 页课程内容：微积分函数极限导数与积分基础示例。"
                }
            }).ToList();
            var source = new SourceManifestPayload
            {
                SourceId = "s01", Title = "数学讲义", SourceKind = LearnFastDomainConstants.SourceKinds.Pdf,
                RawSha256 = "sha256:src", ConfirmedRawSha256 = "sha256:src", Pages = pages
            };

            // 1. 纯词法（FTS5 开启，无嵌入 — G7 基线）+ 1000 段 G5 微基准
            var disabledEmb = new DisabledEmbeddingClient();
            var disabledRerank = new RerankService(new RerankConfigPayload { Mode = "disabled" });
            var lexicalService = new HybridRetrievalService(repo, disabledEmb, new EmbeddingRequestOptions(), disabledRerank);
            await repo.SaveSourceAsync("c_lex", source, TestContext.Current.CancellationToken);
            var indexedCount = await lexicalService.RebuildCourseIndexAsync("c_lex", [source], cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(999, indexedCount); // 排除未确认页 999

            var sw = Stopwatch.StartNew();
            var lexHits = await lexicalService.SearchAsync("c_lex", "参考角 theta", topK: 5, candidates: 30, TestContext.Current.CancellationToken);
            sw.Stop();
            TestContext.Current.TestOutputHelper?.WriteLine($"[G5] 1000-chunk FTS5 lexical search: {sw.ElapsedMilliseconds} ms");
            Assert.NotEmpty(lexHits);
            Assert.Equal("s01", lexHits[0].SourceId);
            Assert.Equal(42, lexHits[0].Locator.Page);
            Assert.False(lexHits[0].UsedVector);
            Assert.False(lexHits[0].UsedRerank);
            Assert.DoesNotContain(lexHits, h => h.Text.Contains("机密未确认页", StringComparison.Ordinal));
            Assert.True(sw.ElapsedMilliseconds < 250, $"FTS5 千段检索耗时偏高: {sw.ElapsedMilliseconds} ms");

            // 2. 纯托管 inverted_postings 回退（模拟无 FTS5 环境）
            var fallbackService = new HybridRetrievalService(repo, disabledEmb, new EmbeddingRequestOptions(), disabledRerank, forceManagedInvertedIndex: true);
            await repo.SaveSourceAsync("c_inv", source, TestContext.Current.CancellationToken);
            await fallbackService.RebuildCourseIndexAsync("c_inv", [source], cancellationToken: TestContext.Current.CancellationToken);
            var invHits = await fallbackService.SearchAsync("c_inv", "参考角 theta", topK: 3, cancellationToken: TestContext.Current.CancellationToken);
            Assert.NotEmpty(invHits);
            Assert.Equal(42, invHits[0].Locator.Page);

            // 3. 混合向量 RRF + 重排（使用假嵌入与假重排验证全链路与失败回退）
            var smallSource = source with { Pages = [pages[41], pages[76]] };
            var fakeEmb = new FakeEmbeddingClient();
            var fakeRerank = new FakeRerankService(flipOrder: true);
            var embOpts = new EmbeddingRequestOptions { ProviderType = "local", Dimensions = 4, Model = "fake-bge" };
            var hybridService = new HybridRetrievalService(repo, fakeEmb, embOpts, fakeRerank);
            await repo.SaveSourceAsync("c_hyb", smallSource, TestContext.Current.CancellationToken);
            await hybridService.RebuildCourseIndexAsync("c_hyb", [smallSource], cancellationToken: TestContext.Current.CancellationToken);

            var dbPath = Path.Combine(repo.GetCourseDirectory("c_hyb"), "index.sqlite");
            using (var checkIdx = CourseSearchIndex.Open(dbPath, embeddingDim: 4))
            {
                Assert.Equal(DocumentChunker.CurrentChunkerVersion, checkIdx.GetMeta("chunker_version"));
                Assert.Equal("fake-bge", checkIdx.GetMeta("embedding_model"));
            }

            // 新模型即使维度相同也不能查询旧模型的向量空间。重建前只读词法索引，在线查询无需发送。
            var replacement = new FakeEmbeddingClient();
            var switched = new HybridRetrievalService(repo, replacement, embOpts with { Model = "another" }, disabledRerank);
            var textOnly = await switched.SearchAsync("c_hyb", "矩阵", cancellationToken: TestContext.Current.CancellationToken);
            Assert.NotEmpty(textOnly);
            Assert.All(textOnly, hit => Assert.False(hit.UsedVector));
            Assert.Equal(0, replacement.Calls);
            var hybHits = await hybridService.SearchAsync("c_hyb", "无关词向量命中矩阵", topK: 2, candidates: 2, TestContext.Current.CancellationToken);
            Assert.Equal(2, hybHits.Count);
            Assert.True(hybHits[0].UsedRerank);

            // 重排返回 null（超时/故障）必须回退到 RRF 原序而不丢结果。
            var failRerankService = new HybridRetrievalService(repo, fakeEmb, embOpts, new FakeRerankService(returnNull: true));
            var fallbackHits = await failRerankService.SearchAsync("c_hyb", "无关词向量命中矩阵", topK: 2, candidates: 2, TestContext.Current.CancellationToken);
            Assert.Equal(2, fallbackHits.Count);
            Assert.False(fallbackHits[0].UsedRerank);

            // 旧索引里的文本在发给重排服务前必须与本次资料一致。改过正文和删掉资料后都不能外发。
            var ct = TestContext.Current.CancellationToken;
            var revised = smallSource with { Title = "revised", Pages = [pages[41] with { Text = "不同内容" }, pages[76]] };
            await repo.SaveSourceAsync("c_hyb", revised, ct);
            var verified = Assert.Single(await hybridService.SearchAsync("c_hyb", "矩阵", 2, 2, ct));
            Assert.StartsWith("revised / ", verified.HeadingPath);
            Assert.Equal(pages[76].Text, Assert.Single(fakeRerank.LastDocuments));
            var calls = fakeRerank.Calls;
            File.Delete(Path.Combine(repo.GetCourseDirectory("c_hyb"), "sources", "s01", "source.json"));
            Assert.All((await repo.LoadSourceAsync("c_hyb", "s01", ct))!.Pages,
                p => Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.PendingCheck, p.Status));
            Assert.Empty(await hybridService.SearchAsync("c_hyb", "矩阵", 2, 2, ct));
            Assert.Equal(calls, fakeRerank.Calls);

            // 4. 校验重排权重 SHA-256 校验逻辑与 LocalBge 缺权重降级。
            var dummyModel = Path.Combine(tempDir.FullName, "rerank.onnx");
            var modelBytes = Encoding.UTF8.GetBytes("onnx-bytes");
            await File.WriteAllBytesAsync(dummyModel, modelBytes, TestContext.Current.CancellationToken);
            var expectedSha = $"sha256:{Convert.ToHexStringLower(SHA256.HashData(modelBytes))}";
            Assert.True(RerankService.VerifyModelFileSha256(dummyModel, expectedSha));
            Assert.False(RerankService.VerifyModelFileSha256(dummyModel, "sha256:0000"));

            using var localBge = new LocalBgeEmbeddingClient();
            Assert.False(localBge.IsAvailable(new EmbeddingRequestOptions { ProviderType = "local", LocalModelDir = tempDir.FullName }));
        }
        finally
        {
            if (tempDir.Exists) tempDir.Delete(recursive: true);
        }
    }

    private sealed class DisabledEmbeddingClient : IEmbeddingClient
    {
        public bool IsAvailable(EmbeddingRequestOptions options) => false;
        public Task<EmbeddingBatchResult?> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingRequestOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmbeddingBatchResult?>(null);
    }

    private sealed class FakeEmbeddingClient : IEmbeddingClient
    {
        public int Calls { get; private set; }
        public bool IsAvailable(EmbeddingRequestOptions options) => true;

        public Task<EmbeddingBatchResult?> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingRequestOptions options, CancellationToken cancellationToken = default)
        {
            Calls++;
            var vecs = inputs.Select(text =>
                text.Contains("矩阵", StringComparison.Ordinal)
                    ? new[] { 0f, 1f, 0f, 0f }
                    : new[] { 1f, 0f, 0f, 0f }).ToList();
            return Task.FromResult<EmbeddingBatchResult?>(new EmbeddingBatchResult(options.Model, 4, vecs));
        }
    }

    private sealed class FakeRerankService(bool flipOrder = false, bool returnNull = false) : IRerankService
    {
        public bool IsAvailable => true;

        public int Calls { get; private set; }
        public IReadOnlyList<string> LastDocuments { get; private set; } = [];
        public Task<IReadOnlyList<RerankScoreItem>?> ScoreAsync(string query, IReadOnlyList<string> documents, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastDocuments = documents;
            if (returnNull)
            {
                return Task.FromResult<IReadOnlyList<RerankScoreItem>?>(null);
            }

            IReadOnlyList<RerankScoreItem> items = documents
                .Select((_, idx) => new RerankScoreItem(idx, flipOrder ? idx + 1.0 : documents.Count - idx))
                .OrderByDescending(x => x.Score)
                .ToList();
            return Task.FromResult<IReadOnlyList<RerankScoreItem>?>(items);
        }
    }

    private static byte[] BuildMinimalValidPdf(string asciiText)
    {
        var content = $"BT /F1 18 Tf 72 720 Td ({asciiText}) Tj ET";
        var objects = new[]
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            "2 0 obj\n<< /Type /Pages /Kids [3 0 R] /Count 1 >>\nendobj\n",
            "3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>\nendobj\n",
            "4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n",
            $"5 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}\nendstream\nendobj\n"
        };

        var sb = new StringBuilder();
        sb.Append("%PDF-1.4\n");
        var offsets = new List<int> { 0 };
        foreach (var obj in objects)
        {
            offsets.Add(Encoding.ASCII.GetByteCount(sb.ToString()));
            sb.Append(obj);
        }

        var xrefStart = Encoding.ASCII.GetByteCount(sb.ToString());
        sb.Append("xref\n0 ").Append(offsets.Count).Append('\n');
        sb.Append("0000000000 65535 f \n");
        for (var i = 1; i < offsets.Count; i++)
        {
            sb.Append($"{offsets[i]:D10} 00000 n \n");
        }

        sb.Append($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xrefStart}\n%%EOF\n");
        return Encoding.ASCII.GetBytes(sb.ToString());
    }

    private static async Task WriteTraversalZipAsync(string path, CancellationToken ct)
    {
        await using var fs = File.Create(path);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);
        var entry = archive.CreateEntry("../evil.xml");
        await using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
        await sw.WriteAsync("<bad/>".AsMemory(), ct);
    }

    private static async Task WriteSyntheticPngAsync(string path, int width, int height, CancellationToken ct)
    {
        var bgr = new byte[width * height * 3];
        Array.Fill(bgr, (byte)240);
        await using var fs = File.Create(path);
        ImageCodecs.Encode(bgr, width, height, PixelFormat.Bgr24, ImageFormat.Png, fs, stride: width * 3);
        await fs.FlushAsync(ct);
    }
}
