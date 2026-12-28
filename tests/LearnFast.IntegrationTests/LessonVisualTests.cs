using AwAUI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class LessonVisualTests
{
    [Fact]
    public void ALocalMermaidChartKeepsLabelsWithoutChangingTheCourseSvgProfile()
    {
        var (manifest, topics, _, allowed) = BuiltinSampleCourseFactory.Create();
        var topic = topics[1];
        var chart = topic.Lessons[0].Steps[0].Single(b => b.Kind == "mermaid");
        var validator = new CourseValidator(new GradingEngine(), mermaidCheck: source =>
            BuiltinWatercolorObjects.TryRenderMermaidOrFallback(source).Ok);
        var result = validator.ValidateTopic(manifest, topic, allowed);
        Assert.True(result.IsValid, string.Join(",", result.Issues.Select(i => i.Code)));
        var diagram = BuiltinWatercolorObjects.TryRenderMermaidOrFallback(chart.Mermaid!);
        Assert.True(diagram.Ok);
        Assert.Contains("单位圆上的点", diagram.Content, StringComparison.Ordinal);
        Assert.False(SvgProfileValidator.Validate(diagram.Content).IsValid);
        Assert.False(SvgProfileValidator.ValidateRenderedChart("<svg><text onclick='run()'>x</text></svg>").IsValid);
        Assert.False(BuiltinWatercolorObjects.TryRenderMermaidOrFallback("unknown type").Ok);
        using var window = new InteractionWindow();
        window.Mount(new LessonVisualView { Block = chart, Manifest = manifest, Layout = window.Layout, Palette = ThemePalette.WarmPaper });
        Assert.False(window.Has(AppStrings.Get("study.visual_unavailable")));
        window.Capture("mermaid-lesson");
    }

    [Fact]
    public void MissingImageKeepsCaptionAndOnlyTheCurrentCitationCanResolve()
    {
        var (manifest, _, _, allowed) = BuiltinSampleCourseFactory.Create();
        var image = new ContentBlockPayload { Type = "diagram", Kind = "image", ImageRef = "cit_ref", Refs = ["cit_ref"], Caption = "图一" };
        var validator = new CourseValidator(new GradingEngine(), CourseScaleLimits.Existing);
        bool Accepts(ContentBlockPayload block) => validator.ValidateTopic(manifest,
            new() { TopicId = "t01", Lessons = [new() { Id = "one", Title = "图片", Steps = [[block]] }] }, allowed).IsValid;
        Assert.True(Accepts(image));
        Assert.False(Accepts(image with { ImageRef = "cit_unit" }));
        Assert.False(Accepts(image with { ImageRef = "file:///tmp/image" }));
        using var window = new InteractionWindow();
        window.Mount(new LessonVisualView { Block = image, Manifest = manifest, Layout = window.Layout, Palette = ThemePalette.PineInk });
        Assert.True(window.Has("图一"));
        Assert.True(window.Has(AppStrings.Get("source.unavailable")));
    }

    [Fact]
    public void ExpandedChartIgnoresLetterboxAndSendsOnlySelectedNamesToSideQuestion()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var unit = topics[1].Lessons[0].Steps[0].Single(b => b.Kind == "builtin") with { Title = "Circle" };
        string? excerpt = null;
        using var window = new InteractionWindow(700, 850);
        window.Mount(new LessonVisualView { Block = unit, Manifest = manifest, Layout = window.Layout,
            Palette = ThemePalette.WarmPaper, OnAsk = text => excerpt = text });
        window.Click(AppStrings.Get("study.enlarge"));
        var rect = window.Bounds(AppStrings.Format("study.visual_canvas", "Circle"));
        Assert.True(rect.Height > 400, rect.ToString());
        window.Click(new Point(rect.X + 10, rect.Y + rect.Height / 2));
        Assert.False(window.Has(AppStrings.Get("study.ask_parts")));
        window.Click(new Point(rect.X + rect.Width / 2 - 13 * rect.Height / 110, rect.Y + rect.Height / 2 - 7.5f * rect.Height / 110));
        window.Click(AppStrings.Get("study.ask_parts"));
        Assert.Contains("ray", excerpt, StringComparison.Ordinal);
        Assert.DoesNotContain("axes", excerpt, StringComparison.Ordinal);
        window.Click("单位圆");
        window.Click(AppStrings.Get("study.ask_parts"));
        Assert.Contains("unit_circle", excerpt, StringComparison.Ordinal);
        window.Capture("named-selection");
    }

    [Fact]
    public void SampleShortAnswersAreAbsentFromTheirQuestions()
    {
        var (_, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var questions = topics.SelectMany(t => t.Exercises).Where(e => e.Type == "short_answer").ToArray();
        Assert.NotEmpty(questions);
        foreach (var question in questions)
            Assert.DoesNotContain(question.Answer!.Value.GetString()!, question.Prompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SlidersAndZoomAreLocalToTheCurrentBlock()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var plot = topics[1].Lessons[0].Steps[0].Single(b => b.Type == "function_plot");
        using var window = new InteractionWindow();
        window.Mount(new LessonVisualView { Block = plot, Manifest = manifest, Layout = window.Layout, Palette = ThemePalette.PineInk });
        Assert.True(window.Has("a = 1"));
        var slider = window.Bounds("a");
        window.Click(new Point(slider.X + slider.Width * 0.75f, slider.Y + slider.Height / 2));
        Assert.True(window.Has($"a = {1.5:G4}"));
        window.Click("+");
        Assert.False(window.Has(AppStrings.Get("study.visual_unavailable")));
        window.Capture("plot-adjusted");
        window.Click(AppStrings.Get("study.plot_reset"));
        Assert.True(window.Has("a = 1"));
        Assert.Equal(1, plot.Parameters!.Single().Value);
    }
}
