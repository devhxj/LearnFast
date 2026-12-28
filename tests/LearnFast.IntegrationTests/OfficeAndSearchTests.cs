using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Ingest;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Sqlite;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class OfficeAndSearchTests
{
    [Fact]
    public void PptxAndDocxReadersExtractTextNotesTablesAndMedia()
    {
        using var pptx = BuildMinimalPptx();
        var slides = OfficeDocumentReader.ReadPptx(pptx);
        Assert.Equal(2, slides.Count);
        Assert.Contains("三角函数参考角", slides[0].Text, StringComparison.Ordinal);
        Assert.Contains("第二象限角", slides[0].SpeakerNotes, StringComparison.Ordinal);
        Assert.Contains("150° | 30°", slides[0].TableRows);
        Assert.Equal(1, slides[0].EmbeddedImageCount);
        Assert.Contains("单位圆", slides[1].Text, StringComparison.Ordinal);

        using var docx = BuildMinimalDocx();
        var docs = OfficeDocumentReader.ReadDocx(docx);
        Assert.Single(docs);
        Assert.Contains("高等数学导论", docs[0].Text, StringComparison.Ordinal);
        Assert.Contains("极限 | 连续", docs[0].TableRows);
    }

    [Fact]
    public async Task PresentationOrderAndMediaAreResolvedThroughInternalRelationshipsOnly()
    {
        var dir = Directory.CreateTempSubdirectory("lf-present-");
        var ct = TestContext.Current.CancellationToken;
        try
        {
            var media = Path.Combine(dir.FullName, "cover.png");
            BgrImageEncoder.SaveBgr24AsPng(Enumerable.Repeat((byte)175, 120 * 3).ToArray(), 12, 10, 36, media);
            const string slide = """
                <p:sld xmlns:p="urn:p" xmlns:a="urn:a" xmlns:rel="urn:r">
                    <a:p><a:r><a:t>Shown first</a:t></a:r></a:p>
                    <p:pic><p:cNvPr descr="Quarter circle"/><a:blip rel:embed="figure"/></p:pic>
                    <p:pic><a:blip rel:embed="outside"/></p:pic>
                </p:sld>
                """;
            const string links = """
                <Relationships>
                    <Relationship Id="figure" Target="../media/chart%201.png"/>
                    <Relationship Id="outside" TargetMode="External" Target="https://example.invalid/remote.png"/>
                    <Relationship Id="notes" Target="../notesSlides/notesSlide7.xml"/>
                </Relationships>
                """;
            using var package = BuildRawZip(
                ("ppt/presentation.xml", """
                    <p:presentation xmlns:p="urn:p" xmlns:r="urn:r"><p:sldIdLst>
                      <p:sldId id="111" r:id="b"/><p:sldId id="112" r:id="a"/>
                    </p:sldIdLst></p:presentation>
                    """),
                ("ppt/_rels/presentation.xml.rels", """
                    <Relationships><Relationship Id="a" Target="slides/slide1.xml"/>
                      <Relationship Id="b" Target="slides/slide3.xml"/></Relationships>
                    """),
                ("ppt/slides/slide3.xml", slide), ("ppt/slides/_rels/slide3.xml.rels", links),
                ("ppt/slides/slide1.xml", slide.Replace("Shown first", "Shown second")), ("ppt/slides/_rels/slide1.xml.rels", links),
                ("ppt/slides/slide2.xml", "<p><t>Unused</t></p>"),
                ("ppt/notesSlides/notesSlide3.xml", "<p><t>Wrong slide</t></p>"),
                ("ppt/notesSlides/notesSlide7.xml", "<p><t>Correct note</t></p>"),
                ("ppt/media/unreferenced.png", "ignored"));
            using (var zip = new ZipArchive(package, ZipArchiveMode.Update, leaveOpen: true))
                zip.CreateEntryFromFile(media, "ppt/media/chart 1.png");
            var path = Path.Combine(dir.FullName, "slides.pptx");
            await File.WriteAllBytesAsync(path, package.ToArray(), ct);
            using var worker = new InProcessIngestJobRunner();
            var repo = new FileSystemCourseRepository(dir.FullName);
            var reader = new FileSystemIngestService(repo, worker);
            var source = await reader.IngestSourceAsync("course", "slides", path, cancellationToken: ct);
            Assert.Equal([1, 2], source.Pages.Select(p => p.PageNumber));
            Assert.All(source.Pages, page =>
            {
                Assert.Equal((page.PageNumber == 1 ? "Shown first" : "Shown second") + "\n\n[讲者备注]\nCorrect note", page.Text);
                Assert.Equal("Quarter circle", Assert.Single(page.FigureRegions).Caption);
                Assert.DoesNotContain("https://", page.Text, StringComparison.Ordinal);
            });
            var crop = source.Pages[0].FigureRegions[0].CropPath!;
            Assert.Equal(crop, source.Pages[1].FigureRegions[0].CropPath);
            Assert.Single(Directory.GetFiles(Path.Combine(repo.GetCourseDirectory("course"), "sources", "slides", "crops")));
            var preview = await reader.LoadPreviewAsync(new("course", "slides", crop, IsCrop: true), ct);
            Assert.Equal((12, 10), (preview.Width, preview.Height));
            await Assert.ThrowsAsync<InvalidDataException>(() => reader.LoadPreviewAsync(new("course", "slides", crop), ct));
        }
        finally { dir.Delete(recursive: true); }
    }

    [Fact]
    public void WordUsesInheritedHeadingDepthExplicitPageBreaksAndSingleTableRows()
    {
        using var document = BuildRawZip(
            ("word/styles.xml", """
            <w:styles xmlns:w="urn:w">
              <w:style w:styleId="Base"><w:pPr><w:outlineLvl w:val="1"/></w:pPr></w:style>
              <w:style w:styleId="Section"><w:basedOn w:val="Base"/></w:style>
            </w:styles>
            """),
            ("word/document.xml", """
            <w:document xmlns:w="urn:w" xmlns:a="urn:a" xmlns:r="urn:r"><w:body>
              <w:p><w:pPr><w:pStyle w:val="Section"/></w:pPr><w:r><w:t>Overview</w:t></w:r></w:p>
              <w:tbl><w:tr><w:tc><w:p><w:t>A</w:t></w:p><w:p><w:t>B</w:t></w:p></w:tc><w:tc/><w:tc><w:p><w:t>C</w:t></w:p></w:tc></w:tr></w:tbl>
              <w:p><w:r><w:br w:type="page"/></w:r></w:p>
              <w:p><w:pPr><w:pStyle w:val="Section"/><w:outlineLvl w:val="9"/></w:pPr><w:r><w:t>Body</w:t></w:r></w:p>
              <w:p><w:drawing><a:blip r:embed="r1"/></w:drawing></w:p>
            </w:body></w:document>
            """),
            ("word/_rels/document.xml.rels", "<Relationships><Relationship Id=\"r1\" Target=\"media/p.png\"/></Relationships>"),
            ("word/media/p.png", "PNG"));
        var pages = OfficeDocumentReader.ReadDocx(document);
        Assert.Equal(["## Overview\nA B |  | C", "Body"], pages.Select(p => p.Text));
        Assert.Equal("A B |  | C", Assert.Single(pages[0].TableRows));
        Assert.Empty(pages[0].Pictures);
        Assert.Equal("word/media/p.png", Assert.Single(pages[1].Pictures).PartName);
    }

    [Fact]
    public void RelationsCannotEscapePackageOrChangeSourceWhenIdIsRepeated()
    {
        foreach (var inner in new[] { "<Relationship Id='image' Target='../../extra.png'/>",
            "<Relationship Id='image' Target='media/p.png'/><Relationship Id='image' Target='media/q.png'/>" })
        {
            using var zip = BuildRawZip(("word/document.xml", "<p><t>Body</t></p>"),
                ("word/_rels/document.xml.rels", $"<Relationships>{inner}</Relationships>"),
                ("word/media/p.png", "abc"), ("word/media/q.png", "def"));
            Assert.Throws<InvalidDataException>(() => OfficeDocumentReader.ReadDocx(zip));
        }
    }

    [Fact]
    public void SafeZipReaderRejectsTraversalAbsolutePathAndDtdEntity()
    {
        using var traversalZip = BuildRawZip(("../evil.txt", "bad"));
        Assert.Throws<InvalidDataException>(() => OfficeDocumentReader.ReadSafeZipEntries(traversalZip));

        using var absoluteZip = BuildRawZip(("/etc/passwd", "bad"));
        Assert.Throws<InvalidDataException>(() => OfficeDocumentReader.ReadSafeZipEntries(absoluteZip));

        using var xxeDocx = BuildRawZip(
            ("word/document.xml", "<!DOCTYPE doc [<!ENTITY x SYSTEM \"file:///c:/secret.txt\">]><w:document xmlns:w=\"urn:x\"><w:body><w:p><w:r><w:t>&x;</w:t></w:r></w:p></w:body></w:document>"));
        Assert.ThrowsAny<Exception>(() => OfficeDocumentReader.ReadDocx(xxeDocx));

        using var bombZip = BuildRawZip(("big.txt", new string('A', 2_048)));
        var tightLimits = new ZipSafetyLimits { MaxEntryUncompressedBytes = 256 };
        Assert.Throws<InvalidDataException>(() => OfficeDocumentReader.ReadSafeZipEntries(bombZip, tightLimits));
    }

    [Fact]
    public void CourseSearchIndexSupportsChineseBigramsGreekTokensRollbackAndBenchmark()
    {
        var tempDir = Directory.CreateTempSubdirectory("learnfast-v9-idx-");
        var dbPath = Path.Combine(tempDir.FullName, "index.sqlite");
        try
        {
            using var index = CourseSearchIndex.Open(dbPath);
            var chunks = new List<IndexChunkRecord>(1_000);
            for (var i = 0; i < 1_000; i++)
            {
                var body = i == 42
                    ? "参考角θ始终是锐角，与150°对应的参考角为30°，记作\\theta_r = 180° - \\theta。"
                    : $"第{i}段课程讲义内容：涵盖导数、积分与微分方程基础例题 {i}。";
                chunks.Add(new IndexChunkRecord($"k{i:D4}", "s01", $"page:{i % 200 + 1}", "{\"kind\":\"page\"}", "第一章", body));
            }

            index.RebuildAtomically(chunks, "v1", "sha256:abc");
            Assert.Equal(1_000, index.CountChunks());

            var sw = Stopwatch.StartNew();
            var hits = index.Search("参考角 theta 150", topK: 5);
            sw.Stop();

            // 尝试启用 sqlite-vec（4 维最小向量）记录真实加载结果与混合检索能力。
            var vecDbPath = Path.Combine(tempDir.FullName, "index-vec.sqlite");
            using var vecIndex = CourseSearchIndex.Open(vecDbPath, embeddingDim: 4);
            var vecSupported = vecIndex.HasSqliteVec;
            if (vecSupported)
            {
                vecIndex.RebuildAtomically(
                    [
                        new IndexChunkRecord("v1", "s01", "page:1", "{}", "章1", "三角函数基础", [1f, 0f, 0f, 0f]),
                        new IndexChunkRecord("v2", "s01", "page:2", "{}", "章2", "矩阵分解", [0f, 1f, 0f, 0f])
                    ],
                    "v1",
                    "sha256:vec");
                var vecHits = vecIndex.Search("无关查询词", queryEmbedding: [0.9f, 0.1f, 0f, 0f], topK: 1);
                Assert.Equal("v1", vecHits[0].ChunkId);
            }

            TestContext.Current.TestOutputHelper?.WriteLine(
                $"[V9] hasFts5={index.HasFts5}, hasSqliteVec={vecSupported}, 1000-chunk lexical search={sw.ElapsedMilliseconds}ms, top={hits[0].ChunkId}");

            Assert.NotEmpty(hits);
            Assert.Equal("k0042", hits[0].ChunkId);
            Assert.True(sw.ElapsedMilliseconds < 250, $"千段词法检索耗时异常偏高: {sw.ElapsedMilliseconds} ms");

            // 事务提交前失败必须回滚，保留原有的 1,000 条旧索引。
            Assert.Throws<InvalidOperationException>(() =>
                index.RebuildAtomically(
                    [new IndexChunkRecord("new-1", "s02", "page:1", "{}", "新章", "覆盖数据")],
                    "v2",
                    "sha256:new",
                    simulateFailureBeforeCommit: true));

            Assert.Equal(1_000, index.CountChunks());
            Assert.Equal("k0042", index.Search("参考角", topK: 1)[0].ChunkId);

            // 额外断言中文双字与希腊字母分词规则。
            var tokens = LexicalTokenizer.Tokenize("参考角 θ 与 \\sin");
            Assert.Contains("参考", tokens);
            Assert.Contains("考角", tokens);
            Assert.Contains("theta", tokens);
            Assert.Contains("\\sin", tokens);
        }
        finally
        {
            if (tempDir.Exists)
            {
                tempDir.Delete(recursive: true);
            }
        }
    }

    private static MemoryStream BuildMinimalPptx() => BuildRawZip(
        ("ppt/slides/slide1.xml", """
            <p:sld xmlns:p="urn:p" xmlns:a="urn:a" xmlns:r="urn:r">
              <p:cSld><p:spTree>
                <p:pic><a:blip r:embed="photo"/></p:pic>
                <p:sp><p:txBody><a:p><a:r><a:t>三角函数参考角</a:t></a:r></a:p></p:txBody></p:sp>
                <a:tbl><a:tr><a:tc><a:txBody><a:p><a:r><a:t>150°</a:t></a:r></a:p></a:txBody></a:tc><a:tc><a:txBody><a:p><a:r><a:t>30°</a:t></a:r></a:p></a:txBody></a:tc></a:tr></a:tbl>
              </p:spTree></p:cSld>
            </p:sld>
            """),
        ("ppt/notesSlides/notesSlide1.xml", """
            <p:notes xmlns:p="urn:p" xmlns:a="urn:a"><a:p><a:r><a:t>提醒学生区分第二象限角与余角</a:t></a:r></a:p></p:notes>
            """),
        ("ppt/slides/slide2.xml", """
            <p:sld xmlns:p="urn:p" xmlns:a="urn:a"><a:p><a:r><a:t>单位圆上的投影</a:t></a:r></a:p></p:sld>
            """),
        ("ppt/slides/_rels/slide1.xml.rels", """
            <Relationships>
              <Relationship Id="photo" Target="../media/image1.png"/>
              <Relationship Id="notes" Target="../notesSlides/notesSlide1.xml"/>
            </Relationships>
            """),
        ("ppt/media/image1.png", "PNGDATA"));

    private static MemoryStream BuildMinimalDocx() => BuildRawZip(
        ("word/document.xml", """
            <w:document xmlns:w="urn:w"><w:body>
              <w:p><w:r><w:t>高等数学导论</w:t></w:r></w:p>
              <w:tbl><w:tr><w:tc><w:p><w:r><w:t>极限</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>连续</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            </w:body></w:document>
            """));

    private static MemoryStream BuildRawZip(params (string Name, string Content)[] items)
    {
        var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in items)
            {
                var entry = archive.CreateEntry(name);
                using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
                writer.Write(content);
            }
        }

        ms.Position = 0;
        return ms;
    }
}
