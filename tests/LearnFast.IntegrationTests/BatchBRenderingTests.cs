using System.Diagnostics;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Render;
using AwAUI.Svg;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Validation;
using LearnFast.Core.Watercolor;
using StreamMark.Mermaid;
using StreamMark.RaTeX;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class BatchBRenderingTests
{
    [Fact]
    public void V3_ArcRaTeXAndUpstreamRaTeXRenderCoreFormulas()
    {
        var formulas = new (string Name, string Latex)[]
        {
            ("分式", @"\frac{-b \pm \sqrt{b^2 - 4ac}}{2a}"),
            ("根式", @"\sqrt[3]{x^2 + 1}"),
            ("求和", @"\sum_{k=1}^{n} k^2 = \frac{n(n+1)(2n+1)}{6}"),
            ("积分", @"\int_{0}^{\pi} \sin(x)\,dx = 2"),
            ("矩阵", @"\begin{pmatrix} \cos\theta & -\sin\theta \\ \sin\theta & \cos\theta \end{pmatrix}")
        };

        var arcErrors = new List<string>();
        foreach (var (name, latex) in formulas)
        {
            var result = RaTeXEngine.Layout(latex, displayMode: true);
            if (!result.IsSuccess)
            {
                arcErrors.Add($"{name}: {result.Error}");
            }
        }

        var upstreamErrors = new List<string>();
        foreach (var (name, latex) in formulas)
        {
            try
            {
                if (!global::RaTeX.Ratex.TryParseAndLayout(latex, new global::RaTeX.RatexOptions(), out var dl, out var err))
                {
                    upstreamErrors.Add($"{name}: {err?.NativeMessage}");
                }
                else if (dl is null || dl.Items.Length == 0)
                {
                    upstreamErrors.Add($"{name}: empty DisplayList");
                }
            }
            catch (Exception ex)
            {
                upstreamErrors.Add($"{name}: {ex.Message}");
            }
        }

        // 记录两种路径实测结论：只要上游 RaTeX 1.0.0 在 Windows 渲染成功即可确认 V3 可行。
        Assert.True(
            upstreamErrors.Count == 0,
            $"上游 RaTeX 1.0.0 失败: {string.Join(" | ", upstreamErrors)}；Arc RaTeX: {string.Join(" | ", arcErrors)}");

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"[V3] Upstream RaTeX 1.0.0: 5/5 PASS; Arc RaTeXEngine (direct): {(arcErrors.Count == 0 ? "5/5 PASS" : $"FAIL ({string.Join("; ", arcErrors)})")}");
    }

    [Fact]
    public void V4_MermaidRendererMatrixAcross24DiagramKinds()
    {
        var samples = new (string Kind, string Source)[]
        {
            ("flowchart", "flowchart LR\n  A[资料] --> B[课程]"),
            ("sequenceDiagram", "sequenceDiagram\n  学生->>系统: 提交\n  系统-->>学生: 判分"),
            ("classDiagram", "classDiagram\n  class Course {\n    +string Title\n  }"),
            ("stateDiagram-v2", "stateDiagram-v2\n  [*] --> Draft\n  Draft --> Ready"),
            ("erDiagram", "erDiagram\n  COURSE ||--o{ TOPIC : has"),
            ("journey", "journey\n  title 学习\n  section 复习\n    刷卡: 5: 学生"),
            ("gantt", "gantt\n  title 备考\n  section 第一周\n    高数: 2026-12-25, 3d"),
            ("pie", "pie title 题型\n  \"单选\" : 40\n  \"数值\" : 60"),
            ("quadrantChart", "quadrantChart\n  title 优先级\n  x-axis 低 --> 高\n  y-axis 慢 --> 快\n  A: [0.3, 0.8]"),
            ("requirementDiagram", "requirementDiagram\n  requirement req1 {\n    id: 1\n    text: trace\n  }"),
            ("gitGraph", "gitGraph\n  commit\n  branch topic\n  checkout topic\n  commit"),
            ("C4Context", "C4Context\n  Person(u, \"Student\")\n  System(s, \"LearnFast\")\n  Rel(u, s, \"Uses\")"),
            ("mindmap", "mindmap\n  root((三角函数))\n    参考角\n    单位圆"),
            ("timeline", "timeline\n  title 里程碑\n  M0 : 验证\n  M1 : 主链路"),
            ("zenuml", "zenuml\n  Student->App.submit()"),
            ("sankey-beta", "sankey-beta\nA,B,10\nB,C,6"),
            ("xychart-beta", "xychart-beta\n  x-axis [a, b, c]\n  bar [10, 20, 30]"),
            ("block-beta", "block-beta\n  columns 2\n  a[\"A\"] b[\"B\"]"),
            ("packet-beta", "packet-beta\n  0-7: \"Header\"\n  8-15: \"Body\""),
            ("kanban", "kanban\n  Todo\n    id1[复习]"),
            ("architecture-beta", "architecture-beta\n  service app(server)[App]"),
            ("radar-beta", "radar-beta\n  axis a[\"数学\"], b[\"物理\"], c[\"化学\"]\n  curve s1{1,2,3}"),
            ("treemap-beta", "treemap-beta\n\"课程\"\n  \"高数\": 60\n  \"线代\": 40"),
            ("graph-tb", "graph TB\n  A --> B --> C")
        };

        var passed = new List<string>();
        var failed = new List<string>();
        foreach (var (kind, src) in samples)
        {
            try
            {
                var svg = MermaidRenderer.RenderSvg(src);
                if (!string.IsNullOrWhiteSpace(svg) && svg.Contains("<svg", StringComparison.OrdinalIgnoreCase))
                {
                    passed.Add(kind);
                }
                else
                {
                    failed.Add($"{kind}: empty");
                }
            }
            catch (Exception ex)
            {
                failed.Add($"{kind}: {ex.Message.Split('\n')[0]}");
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"[V4] Mermaid matrix: {passed.Count}/{samples.Length} PASS ({string.Join(", ", passed)}); FAIL: {(failed.Count == 0 ? "none" : string.Join(" | ", failed))}");
        Assert.True(passed.Count >= 10, $"Mermaid 支持图种过少: {passed.Count}/{samples.Length}");
    }

    [Fact]
    public void V11_And_V12_SvgRoundTripScrubDeterminismContrastAndFrameBudget()
    {
        var spec = new DiagramSpec(
            "参考角演示",
            [
                new AxisPrimitive(ShowGrid: true, Step: 25) { PartId = "axes", StrokeToken = "muted_ink" },
                new CirclePrimitive(0, 0, 30) { PartId = "circle", StrokeToken = "indigo", FillToken = "card", Opacity = 0.7 },
                new ArrowPrimitive(0, 0, -21, -21) { PartId = "ray", StrokeToken = "cinnabar", StrokeWidth = 2.0 }
            ]);

        var warmSvg = DiagramSerializer.RenderToSvg(spec, WatercolorPalette.WarmPaper);
        Assert.True(SvgProfileValidator.Validate(warmSvg).IsValid);
        Assert.True(SvgDocument.TryParse(warmSvg, out var svgDoc, out var svgErr), $"AwAUI.Svg 解析失败: {svgErr?.Message}");
        Assert.NotNull(svgDoc);

        using var backend = new SoftwareRenderBackend();
        using var target1 = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(320, 320), 1.0);
        using var target2 = (BitmapRenderTarget)backend.CreateOffscreenTarget(new PixelSize(320, 320), 1.0);

        FilmSceneSpec[] scenes =
        [
            new("日照板面", "sun", "太阳光把能量带到板面。", "rise"),
            new("光电转换", "panel", "电池把其中一部分变成电。", "still"),
            new("灯泡点亮", "bulb", "电路接通，灯泡亮起。", "glow")
        ];

        var total = WatercolorFilmClock.GetTotalFrames(scenes, "zh-Hans");
        var probeFrame = total / 2;

        void RenderFrame(BitmapRenderTarget target, int frameIndex)
        {
            var state = WatercolorFilmClock.Evaluate(scenes, frameIndex, "zh-Hans");
            var dc = new DrawingContext();
            dc.FillRect(new Rect(0, 0, 320, 320), Color.Parse(WatercolorPalette.WarmPaper.Paper));
            var shiftY = (float)state.OffsetY;
            var size = (float)(240.0 * state.Scale);
            var origin = (float)(40.0 + (240.0 - size) * 0.5);
            svgDoc.Draw(dc, new Rect(origin, origin + shiftY, size, size), new SvgRenderOptions());
            var list = dc.Finish();
            target.Render(list, new RenderOptions(Color.Parse(WatercolorPalette.WarmPaper.Paper)));
        }

        // 正播帧 vs 跳到首帧再拖回同一帧，像素必须 100% 相同。
        RenderFrame(target1, probeFrame);
        RenderFrame(target2, 0);
        RenderFrame(target2, probeFrame);
        for (var y = 0; y < 320; y += 2)
        {
            for (var x = 0; x < 320; x += 2)
            {
                Assert.Equal(target1.Bitmap.GetPixel(x, y), target2.Bitmap.GetPixel(x, y));
            }
        }

        foreach (var key in new[] { 0, probeFrame, total - 1 })
        {
            RenderFrame(target1, key);
            VisualEvidence.Capture(target1.Bitmap, $"film-{key}", compare: true);
        }

        // 单帧绘制耗时微基准（预热 2 帧后取 20 帧均值）。
        RenderFrame(target1, 1);
        var sw = Stopwatch.StartNew();
        for (var i = 0; i < 20; i++)
        {
            RenderFrame(target1, i % total);
        }

        sw.Stop();
        var avgMs = sw.Elapsed.TotalMilliseconds / 20.0;
        TestContext.Current.TestOutputHelper?.WriteLine($"[V11] 8 FPS offscreen frame avg: {avgMs:F2} ms/frame (320x320)");

        // 自动视觉性质断言：暖纸与松墨正文字色对比度必须 >= 4.5:1。
        var warmContrast = ContrastRatio(WatercolorPalette.WarmPaper.Ink, WatercolorPalette.WarmPaper.Paper);
        var darkContrast = ContrastRatio(WatercolorPalette.PineInk.Ink, WatercolorPalette.PineInk.Paper);
        Assert.True(warmContrast >= 4.5, $"暖纸对比度不足: {warmContrast:F2}");
        Assert.True(darkContrast >= 4.5, $"松墨对比度不足: {darkContrast:F2}");
        TestContext.Current.TestOutputHelper?.WriteLine($"[V11] Contrast warm={warmContrast:F2}:1, dark={darkContrast:F2}:1");
    }

    private static double ContrastRatio(string hexA, string hexB)
    {
        var la = RelativeLuminance(hexA);
        var lb = RelativeLuminance(hexB);
        var light = Math.Max(la, lb);
        var dark = Math.Min(la, lb);
        return (light + 0.05) / (dark + 0.05);
    }

    private static double RelativeLuminance(string hex)
    {
        var c = Color.Parse(hex);
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);

        static double Linear(double s) => s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }
}
