using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Chunking;
using Xunit;

namespace LearnFast.Tests;

public sealed class ChunkingAndLayoutTests
{
    [Fact]
    public void ParallelTextRequiresARecurringGapAcrossSeparateRows()
    {
        var page = new List<OcrLinePayload>
        {
            new("heading", [.05, .02, .9, .05], 1),
            new("left", [.09, .1, .26, .03], 1),
            new("right", [.4, .105, .53, .03], 1),
            new("left", [.08, .2, .26, .03], 1),
            new("right", [.42, .2, .51, .03], 1)
        };
        Assert.False(OcrReadingOrder.HasParallelText(page, 1200, 1600));
        Assert.False(OcrReadingOrder.HasParallelText([.. page, .. page], 1200, 1600));
        page.Add(new("left", [.08, .3, .29, .03], .3));
        page.Add(new("right", [.41, .295, .52, .03], .2));
        Assert.True(OcrReadingOrder.HasParallelText(page.AsEnumerable().Reverse().ToArray(), 1200, 1600));
        // 三处零散空白并不一定形成一条共同的栏间距。
        page[^2] = page[^2] with { Box = [.08, .3, .42, .03] };
        page[^1] = page[^1] with { Box = [.54, .3, .39, .03] };
        Assert.False(OcrReadingOrder.HasParallelText(page, 1200, 1600));
    }

    [Fact]
    public void ColumnDetectionIgnoresListMarkersBadBoxesAndKnownTables()
    {
        var lines = new List<OcrLinePayload>();
        for (var row = 1; row <= 5; row++)
        {
            var y = row * .12;
            lines.Add(new("1", [.03, y, .04, .04], 1));
            lines.Add(new("text", [.12, y, .48, .04], 1));
            lines.Add(new("table", [.65, y, .3, .04], 1, IsTable: true));
            lines.Add(new("invalid", [.65, y, double.NaN, .04], 1));
        }
        Assert.False(OcrReadingOrder.HasParallelText(lines, 1000, 1400));
        // 同一组归一化坐标在宽幅横图上，两侧都能容纳多字正文。
        Assert.True(OcrReadingOrder.HasParallelText(lines, 4000, 1000));
    }

    [Fact]
    public void DocumentChunkerOnlyIncludesConfirmedPagesIsDeterministicAndBuildsTypedLocators()
    {
        var longText = string.Join("\n\n", Enumerable.Range(1, 12).Select(i =>
            $"第 {i} 段讲解参考角的定义与计算方法，包括终边、坐标轴与锐角关系，内容长度适中用于验证段落切分上限。"));

        var sources = new[]
        {
            new SourceManifestPayload
            {
                SourceId = "s_pdf", Title = "讲义", SourceKind = LearnFastDomainConstants.SourceKinds.Pdf, RawSha256 = "sha256:1",
                Pages =
                [
                    new SourcePagePayload { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = longText },
                    new SourcePagePayload { PageNumber = 2, Status = LearnFastDomainConstants.SourcePageStatuses.PendingCheck, Text = "未确认页不应入索引" },
                    new SourcePagePayload { PageNumber = 3, Status = LearnFastDomainConstants.SourcePageStatuses.Excluded, Text = "排除页不应入索引" },
                    new SourcePagePayload { PageNumber = 4, Status = LearnFastDomainConstants.SourcePageStatuses.PendingOcr, Text = "待识别页" }
                ]
            },
            new SourceManifestPayload
            {
                SourceId = "s_ppt", Title = "课件", SourceKind = LearnFastDomainConstants.SourceKinds.Pptx, RawSha256 = "sha256:2",
                Pages = [new SourcePagePayload { PageNumber = 3, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "幻灯片要点" }]
            },
            new SourceManifestPayload
            {
                SourceId = "s_sub", Title = "录像", SourceKind = LearnFastDomainConstants.SourceKinds.Subtitle, RawSha256 = "sha256:3",
                Pages = [new SourcePagePayload { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "参考角总是锐角", StartSeconds = 12.5, EndSeconds = 40.0 }]
            }
        };

        var (chunksA, fpA) = DocumentChunker.BuildConfirmedChunks(sources, DocumentChunker.LocalMaxChunkChars);
        var (chunksB, fpB) = DocumentChunker.BuildConfirmedChunks(sources, DocumentChunker.LocalMaxChunkChars);

        Assert.Equal(fpA, fpB);
        Assert.Equal(chunksA.Select(c => c.ChunkId), chunksB.Select(c => c.ChunkId));
        Assert.DoesNotContain(chunksA, c => c.Text.Contains("不应入索引", StringComparison.Ordinal));
        Assert.All(chunksA, c => Assert.True(c.Text.Length <= DocumentChunker.LocalMaxChunkChars));

        var pptChunk = chunksA.Single(c => c.SourceId == "s_ppt");
        var pptLoc = JsonSerializer.Deserialize(pptChunk.LocatorJson, ContractsJsonContext.Default.SourceLocatorPayload);
        Assert.Equal("slide", pptLoc?.Kind);
        Assert.Equal(3, pptLoc?.Slide);

        var subChunk = chunksA.Single(c => c.SourceId == "s_sub");
        var subLoc = JsonSerializer.Deserialize(subChunk.LocatorJson, ContractsJsonContext.Default.SourceLocatorPayload);
        Assert.Equal("time", subLoc?.Kind);
        Assert.Equal(12.5, subLoc?.Start);
        Assert.Equal(40.0, subLoc?.End);

        // 在线模式上限 1800 字符时切出的片段数应少于或等于本地 480 模式。
        var (onlineChunks, _) = DocumentChunker.BuildConfirmedChunks(sources, DocumentChunker.OnlineMaxChunkChars);
        Assert.True(onlineChunks.Count < chunksA.Count);
    }

    [Fact]
    public void PdfLayoutReordererSortsTwoColumnsAndStripsRepeatedHeadersFooters()
    {
        var pages = new List<RawPdfPageText>();
        for (var p = 1; p <= 3; p++)
        {
            pages.Add(new RawPdfPageText(p,
            [
                new RawPdfLine("高等数学讲义", 0.35, 0.03, 0.65, 0.07), // 重复页眉
                new RawPdfLine("第一章 极限", 0.15, 0.12, 0.85, 0.17), // 上通栏标题
                new RawPdfLine("左栏第二段", 0.08, 0.40, 0.46, 0.45),
                new RawPdfLine("左栏第一段", 0.08, 0.25, 0.46, 0.30),
                new RawPdfLine("右栏第二段", 0.54, 0.40, 0.92, 0.45),
                new RawPdfLine("右栏第一段", 0.54, 0.25, 0.92, 0.30),
                new RawPdfLine($"第 {p} 页", 0.44, 0.93, 0.56, 0.97) // 重复页脚（含页码变化）
            ]));
        }

        var reordered = PdfLayoutReorderer.ReorderPages(pages);
        var texts = reordered[0].Select(l => l.Text).ToList();

        Assert.DoesNotContain("高等数学讲义", texts);
        Assert.DoesNotContain(texts, t => t.StartsWith("第 ", StringComparison.Ordinal) && t.EndsWith(" 页", StringComparison.Ordinal));
        Assert.Equal(["第一章 极限", "左栏第一段", "左栏第二段", "右栏第一段", "右栏第二段"], texts);
    }

    [Fact]
    public void PdfLayoutReordererSplitsWideColumnGutterAndJoinsCjkWithoutSpaces()
    {
        var chars = new List<RawPdfCharBox>
        {
            new('极', 0.10, 0.20, 0.12, 0.23),
            new('限', 0.126, 0.20, 0.146, 0.23), // CJK 间距稍大也不应插空格
            // 中间宽缝隙 > 0.06
            new('连', 0.56, 0.20, 0.58, 0.23),
            new('续', 0.585, 0.20, 0.605, 0.23)
        };

        var lines = PdfLayoutReorderer.GroupCharsIntoLines(chars);
        Assert.Equal(2, lines.Count);
        Assert.Equal("极限", lines[0].Text);
        Assert.Equal("连续", lines[1].Text);
    }

    [Fact]
    public void PdfLayoutReordererDoesNotInsertSpuriousSpacesNextToNarrowLatinGlyphs()
    {
        // 模拟比例字体中窄字形 'l' 与相邻字形间存在较小字距的场景。
        var chars = new List<RawPdfCharBox>
        {
            new('A', 0.100, 0.20, 0.114, 0.22),
            new('n', 0.116, 0.20, 0.130, 0.22),
            new('g', 0.132, 0.20, 0.146, 0.22),
            new('l', 0.150, 0.20, 0.153, 0.22), // 窄字形，gap = 0.004
            new('e', 0.157, 0.20, 0.171, 0.22), // gap = 0.004
            new('3', 0.185, 0.20, 0.199, 0.22)  // 真实词间距 gap = 0.014 > 0.55 * 0.014
        };

        var lines = PdfLayoutReorderer.GroupCharsIntoLines(chars);
        Assert.Single(lines);
        Assert.Equal("Angle 3", lines[0].Text);
    }
}
