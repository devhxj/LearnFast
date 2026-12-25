using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Ingest;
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
            <p:sld xmlns:p="urn:p" xmlns:a="urn:a">
              <p:cSld><p:spTree>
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
