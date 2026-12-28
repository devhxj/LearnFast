using LearnFast.Core.Diagrams;
using LearnFast.Contracts.Course;
using LearnFast.Core.Validation;
using LearnFast.Core.Watercolor;
using Xunit;

namespace LearnFast.Tests;

public sealed class DiagramsAndWatercolorTests
{
    [Fact]
    public void SvgProfileValidatorAcceptsCleanSubsetAndRejectsDangerousInputs()
    {
        const string validSvg = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="-50 -50 100 100">
              <defs>
                <linearGradient id="wash" x1="0" y1="0" x2="1" y2="1">
                  <stop offset="0%" stop-color="#2E5E78" stop-opacity="0.6" />
                  <stop offset="100%" stop-color="#6C7C4A" stop-opacity="0.3" />
                </linearGradient>
              </defs>
              <g>
                <circle cx="0" cy="0" r="30" fill="url(#wash)" stroke="#2A2823" stroke-width="1.5" />
                <path d="M -20 0 L 20 0 M 0 -20 L 0 20" stroke="#2A2823" />
              </g>
            </svg>
            """;

        var ok = SvgProfileValidator.Validate(validSvg);
        Assert.True(ok.IsValid);

        Assert.False(SvgProfileValidator.Validate("<svg><script>alert(1)</script></svg>").IsValid);
        Assert.False(SvgProfileValidator.Validate("<svg><circle onclick=\"alert(1)\" r=\"5\"/></svg>").IsValid);
        Assert.False(SvgProfileValidator.Validate("<svg><use href=\"https://evil.example/a.svg#x\"/></svg>").IsValid);
        Assert.False(SvgProfileValidator.Validate("<svg><text>forbidden</text></svg>").IsValid);
        Assert.False(SvgProfileValidator.Validate("<svg><filter id=\"blur\"/></svg>").IsValid);
        Assert.False(SvgProfileValidator.Validate("<svg><mask id=\"m\"/></svg>").IsValid);
        Assert.False(SvgProfileValidator.Validate("<!DOCTYPE svg [<!ENTITY xxe SYSTEM \"file:///etc/passwd\">]><svg/>").IsValid);

        var deepOpen = string.Concat(Enumerable.Repeat("<g>", 20));
        var deepClose = string.Concat(Enumerable.Repeat("</g>", 20));
        var deepResult = SvgProfileValidator.Validate($"<svg>{deepOpen}{deepClose}</svg>");
        Assert.False(deepResult.IsValid);
        Assert.Contains(deepResult.Issues, i => i.Code == "max_depth");
    }

    [Fact]
    public void BoundsParametersAndAsymptotesAreHandledByTheSamePlotDefinition()
    {
        var old = new ContentBlockPayload { Type = "function_plot", Expression = "1/x", XMin = -2, XMax = 2 };
        var reciprocal = FunctionPlot.Create(old)!.Draw()!;
        var parts = reciprocal.Primitives.OfType<PolylinePrimitive>().ToList();
        Assert.Equal(2, parts.Count);
        Assert.NotEqual(parts[0].PartId, parts[1].PartId);
        Assert.Equal(parts[0].SelectionId, parts[1].SelectionId);
        Assert.Equal([parts[0].SelectionId!], DiagramSelection.Select(reciprocal, [parts[0].Points[0], parts[1].Points[0]], 1));
        Assert.All(parts[0].Points, point => Assert.True(point.X < 0));
        Assert.All(parts[1].Points, point => Assert.True(point.X > 0));
        var adjustable = new ContentBlockPayload
        {
            Type = "function_plot", Expressions = ["a*x", "x^2"], XRange = [-1, 1], YRange = [-3, 3],
            Parameters = [new("a", -2, 2, 1, 0.1)]
        };
        var plot = FunctionPlot.Create(adjustable)!;
        var first = plot.Draw()!.Primitives.OfType<PolylinePrimitive>().First();
        var inverted = plot.Draw(new Dictionary<string, double> { ["a"] = -1 })!.Primitives.OfType<PolylinePrimitive>().First();
        Assert.Equal(-first.Points[0].Y, inverted.Points[0].Y, 8);
        Assert.Null(plot.Draw(new Dictionary<string, double> { ["a"] = 3 }));
        Assert.Null(FunctionPlot.Create(adjustable with { XMin = 0 }));
        Assert.Null(FunctionPlot.Create(adjustable with { YRange = [1, 1] }));
        Assert.Null(FunctionPlot.Create(adjustable with { Parameters = [new("x", 0, 1, 0, 0.1)] }));
        Assert.Null(FunctionPlot.Create(adjustable with { Parameters = [new("a", 0, 1, 0, 0)] }));
        Assert.Null(FunctionPlot.Create(adjustable with { Parameters = [] }));
        Assert.Null(FunctionPlot.Create(adjustable with { Parameters = [new("a", 0, 2, 1, double.Epsilon)] }));
        Assert.True(SvgProfileValidator.Validate(DiagramSerializer.RenderToSvg(plot.Draw()!, WatercolorPalette.WarmPaper)).IsValid);
    }

    [Fact]
    public void DiagramPicksOnlyNamedPartsOnTheStrokeOrInsideTheLoop()
    {
        var spec = new DiagramSpec("test",
        [
            new CirclePrimitive(0, 0, 4) { PartId = "center" },
            new CirclePrimitive(0, 0, 7),
            new LinePrimitive(15, 5, 15, 25) { PartId = "line" }
        ]);
        Assert.Equal(["line"], DiagramSelection.Select(spec, [(15, 8)], 1));
        Assert.Empty(DiagramSelection.Select(spec, [(8, 0)], 1));
        Assert.Equal(["center"], DiagramSelection.Select(spec, [(-10, -10), (10, -10), (10, 10), (-10, 10), (-10, -10)], 1));
        Assert.Empty(DiagramSelection.Select(spec, [(-10, -10), (10, -10), (10, 10), (-10, 10)], 1));
    }

    [Fact]
    public void ClosedDiagramPrimitivesSerializeDeterministicallyAcrossThemes()
    {
        var spec = new DiagramSpec(
            "参考角坐标示意",
            [
                new AxisPrimitive(ShowGrid: true, Step: 25) { PartId = "axes", Label = "平面直角坐标系", StrokeToken = "muted_ink" },
                new CirclePrimitive(0, 0, 30) { PartId = "unit_circle", Label = "单位圆", StrokeToken = "indigo", FillToken = "card", Opacity = 0.6 },
                new ArrowPrimitive(0, 0, -21, -21) { PartId = "ray", Label = "终边射线", StrokeToken = "cinnabar", StrokeWidth = 2.0 }
            ]);

        var warmSvg = DiagramSerializer.RenderToSvg(spec, WatercolorPalette.WarmPaper);
        var darkSvg = DiagramSerializer.RenderToSvg(spec, WatercolorPalette.PineInk);

        Assert.True(SvgProfileValidator.Validate(warmSvg).IsValid);
        Assert.True(SvgProfileValidator.Validate(darkSvg).IsValid);
        Assert.Contains(WatercolorPalette.WarmPaper.Cinnabar, warmSvg, StringComparison.Ordinal);
        Assert.Contains(WatercolorPalette.PineInk.Cinnabar, darkSvg, StringComparison.Ordinal);

        var desc = DiagramSerializer.DescribeSelectedParts(spec, ["ray", "unit_circle"]);
        Assert.Contains("终边射线 (ray)", desc, StringComparison.Ordinal);
        Assert.Contains("单位圆 (unit_circle)", desc, StringComparison.Ordinal);

        var badToken = new DiagramSpec("bad", [new CirclePrimitive(0, 0, 10) { StrokeToken = "#ff00ff" }]);
        Assert.False(DiagramSerializer.Validate(badToken).IsValid);

        var outOfBounds = new DiagramSpec("oob", [new CirclePrimitive(45, 0, 10)]);
        Assert.False(DiagramSerializer.Validate(outOfBounds).IsValid);
    }

    [Fact]
    public void WatercolorFilmClockIsPureDeterministicAndValidatesSceneTitles()
    {
        FilmSceneSpec[] scenes =
        [
            new("日照板面", "sun", "太阳光把能量带到板面。", "rise"),
            new("光电转换", "panel", "电池把其中一部分变成电。", "still"),
            new("灯泡点亮", "bulb", "电路接通，灯泡亮起。", "glow")
        ];

        Assert.True(WatercolorFilmClock.HasUniqueSceneTitles(scenes));
        Assert.False(WatercolorFilmClock.HasUniqueSceneTitles([scenes[0], scenes[0]]));

        var zhDuration = WatercolorFilmClock.ComputeSceneDurationSeconds("太阳光把能量带到板面。", "zh-Hans");
        var enDuration = WatercolorFilmClock.ComputeSceneDurationSeconds("Sunlight carries energy to the panel.", "en");
        Assert.InRange(zhDuration, 2.5, 14.0);
        Assert.InRange(enDuration, 2.5, 14.0);
        Assert.Equal(5.5, WatercolorFilmClock.ComputeSceneDurationSeconds("短句", "zh-Hans", audioDurationSeconds: 5.5));

        var total = WatercolorFilmClock.GetTotalFrames(scenes, "zh-Hans");
        var forward = WatercolorFilmClock.Evaluate(scenes, total / 2, "zh-Hans");
        var jumpedBack = WatercolorFilmClock.Evaluate(scenes, 0, "zh-Hans");
        var scrubbedAgain = WatercolorFilmClock.Evaluate(scenes, total / 2, "zh-Hans");

        Assert.Equal(forward, scrubbedAgain);
        Assert.NotEqual(jumpedBack.SceneIndex, forward.SceneIndex);

        var reduced = WatercolorFilmClock.Evaluate(scenes, 2, "zh-Hans", reducedMotion: true);
        Assert.Equal(1.0, reduced.RevealProgress);
        Assert.Equal(1.0, reduced.WashAlpha);
    }
}
