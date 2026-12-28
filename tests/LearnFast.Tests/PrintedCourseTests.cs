using System.Text;
using System.Text.Json;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Exercises;
using LearnFast.Core.Export;
using LearnFast.Core.Validation;
using Xunit;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExamStatuses;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.Tests;

public sealed class PrintedCourseTests
{
    private static readonly CourseManifestPayload Course = new() { Id = "t", Title = "Light" };
    private static ExercisePayload Question(string type, string answer) => new()
    {
        Id = type, TopicId = "optic", Type = type, Prompt = "Q " + type, Answer = JsonElement.Parse(answer), Solution = "private explanation"
    };

    private static ExamInstancePayload Exam(string state, params ExercisePayload[] questions) => new()
    {
        CourseId = Course.Id, ExamId = "attempt", Status = state, QuestionIds = questions.Select(q => q.Id).ToArray(),
        QuestionSnapshot = questions.ToDictionary(q => q.Id), DraftAnswers = new() { [questions[0].Id] = "learner response" }
    };

    private static string[] Documents(ExamInstancePayload exam, bool answers = false)
    {
        var changed = exam.QuestionSnapshot!.ToDictionary(p => p.Key, p => p.Value with { Prompt = "Replacement" });
        return [CourseExporter.ExportPrintableExamHtml(Course, exam, changed, answers),
            CourseExporter.ExportPrintableExamMarkdown(Course, exam, changed, answers)];
    }

    [Theory]
    [InlineData(Status.InProgress)]
    [InlineData(Status.Grading)]
    [InlineData(Status.Abandoned)]
    [InlineData(Status.Submitted)]
    [InlineData("unknown")]
    public void OnlySubmittedPaperCanExplicitlyIncludeAnswers(string status)
    {
        var exam = Exam(status, Question(Types.OpenEnded, "\"reference answer\"") with
        {
            RubricCriteria = [new("r", "Steps", 3, "private marking guide")]
        });
        foreach (var requested in new[] { false, true })
        {
            foreach (var document in Documents(exam, requested))
            {
                Assert.Contains("Steps · 3", System.Net.WebUtility.HtmlDecode(document), StringComparison.Ordinal);
                Assert.DoesNotContain("private marking guide", document, StringComparison.Ordinal);
                Assert.DoesNotContain("learner response", document, StringComparison.Ordinal);
                Assert.DoesNotContain("Replacement", document, StringComparison.Ordinal);
                var allowed = requested && status == Status.Submitted;
                foreach (var text in new[] { "Answer Key", "reference answer", "private explanation" })
                    Assert.Equal(allowed, document.Contains(text, StringComparison.Ordinal));
            }
        }
    }

    private static ExercisePayload Diagram => Question(Types.DiagramLabeling, """{"HiddenPart":"lens"}""") with
    {
        LabelTargets = [new("HiddenPart", "HiddenTarget")],
        Primitives = [new("circle", [0, 0, 8], "HiddenPart", "HiddenLabel"), new("line", [0, 1, 2, 3], "HiddenAxis", "HiddenTitle")]
    };

    [Fact]
    public void NeutralMarkersAndCompleteFieldsPrintWithoutExposingTheKey()
    {
        var exam = Exam(Status.Submitted, Diagram,
            Question(Types.Matching, """{"red":"ruby","green":"emerald"}"""),
            Question(Types.Ordering, "[1,0]") with { Options = ["late", "early"] },
            Question(Types.CurvePrediction, "[764,752]") with { PredictionSamplePoints = [-2, 7], PredictionYRange = new(700, 800) },
            Question(Types.TrueFalse, "true"), Question(Types.MultiChoice, "[0,1]") with { Options = ["cyan", "magenta"] });
        var docs = Documents(exam);
        var embedded = Assert.Single(docs[1].Split('\n'), line => line.StartsWith("![](data:", StringComparison.Ordinal));
        var svg = Encoding.UTF8.GetString(Convert.FromBase64String(embedded[(embedded.IndexOf(',') + 1)..^1]));
        // 这里解码的是宿主原语序列化的图；P1 是宿主绘制的文字，外部课包的 SVG 不允许带 text 节点。
        Assert.True(SvgProfileValidator.ValidateRenderedChart(svg).IsValid);
        Assert.False(SvgProfileValidator.Validate(svg).IsValid);
        Assert.Contains(svg, docs[0], StringComparison.Ordinal);
        Assert.Contains("P1", svg, StringComparison.Ordinal);
        foreach (var doc in docs)
        {
            foreach (var field in new[] { "P1", "green", "red", "late", "early", "x = -2", "x = 7", "700 ≤ y ≤ 800", "✓", "✗", "cyan", "magenta" })
                Assert.Contains(field, doc, StringComparison.Ordinal);
            foreach (var secret in new[] { "Hidden", "lens", "ruby", "emerald", "private explanation", "learner response" })
                Assert.DoesNotContain(secret, doc, StringComparison.Ordinal);
        }
        foreach (var doc in Documents(exam, true))
        {
            Assert.Contains("P1 → lens", doc, StringComparison.Ordinal);
            Assert.Contains("early → late", doc, StringComparison.Ordinal);
            Assert.Contains("(-2, 764)", doc, StringComparison.Ordinal);
            Assert.DoesNotContain("Hidden", doc, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void IncompleteFrozenPaperAndMissingAnchorsFailBeforeWriting()
    {
        var broken = Exam(Status.Submitted, Diagram with { Primitives = [new("circle", [0, 0, 7], "other")] });
        var fallback = new Dictionary<string, ExercisePayload> { [Diagram.Id] = Diagram };
        Assert.Throws<InvalidDataException>(() => CourseExporter.ExportPrintableExamHtml(Course, broken, fallback));
        var incomplete = broken with { QuestionSnapshot = [] };
        Assert.Throws<InvalidDataException>(() => CourseExporter.ExportPrintableExamMarkdown(Course, incomplete, fallback, true));
        var legacy = broken with { QuestionSnapshot = null };
        Assert.Contains("P1", CourseExporter.ExportPrintableExamHtml(Course, legacy, fallback), StringComparison.Ordinal);
    }

    [Fact]
    public void OlderOrderAndCurveKeepPublicPositionsAndUnalignedInputsRemainVerbatim()
    {
        var curve = Question(Types.CurvePrediction, "[4,2]");
        var docs = Documents(Exam(Status.Submitted, curve, Question(Types.Ordering, "[1,0]")), true);
        foreach (var doc in docs)
        {
            Assert.Contains("x = 0", doc, StringComparison.Ordinal);
            Assert.Contains("x = 1", doc, StringComparison.Ordinal);
            Assert.Contains("B → A", doc, StringComparison.Ordinal);
        }
        foreach (var text in new[] { "2,4,6", "1", "[1,2", "[]" })
            Assert.Equal(text, ExerciseAnswer.FormatResponse(curve, text, "-"));
    }

    [Fact]
    public void HandoutIncludesClosedGeometryCaptionsPlotRangesAndOnlyUsedEvidence()
    {
        const string hostile = "<script>![remote](https://invalid.example)</script>";
        var manifest = Course with
        {
            Title = hostile, Topics = [new() { Id = "optic", Title = "Topic", File = "topics/optic.json" }],
            Glossary = [new("光", "light", ["ray"])],
            FormulaSheet = [new("f", "Equation", "x^2", "Remember units", ["page"])],
            Citations = new()
            {
                ["page"] = new() { SourceId = "notes", Locator = new() { Kind = "page", Page = 9 }, Quote = "Unique evidence" },
                ["other"] = new() { SourceId = "private", Locator = new() { Kind = "page", Page = 1 }, Quote = "Not used" }
            }
        };
        var topic = new TopicFilePayload
        {
            TopicId = "optic",
            Lessons = [new()
            {
                Title = "Lecture", Id = "part",
                Steps = [[
                    new() { Type = "text", Markdown = hostile + "\n" + "Second line", Refs = ["page", "page"] },
                    new() { Type = "function_plot", Expressions = ["a*x"], XRange = [-2, 1], YRange = [-4, 3], Parameters = [new("a", 1, 3, 2, 1)] },
                    new() { Type = "diagram", Kind = "builtin", Variant = "unit_circle" },
                    new() { Type = "film", Scenes = [new() { Title = "Ray", Caption = "Scene words", Focus = "a" }], Primitives = [new("line", [0, 0, 4, 4], "a")] },
                    new() { Type = "diagram", Kind = "svg", Caption = "Fallback caption", ExtraFields = new() { ["svg"] = JsonElement.Parse("\"<svg onload='run()'/>\"") } },
                    new() { Type = "ask", Kind = Types.SingleChoice, Options = ["alpha", "beta"], Prompt = "choose", Answer = JsonElement.Parse("0") }
                ]]
            }],
            Exercises = [Question(Types.SingleChoice, "1") with { Options = ["first", "second"], Refs = ["page"] }]
        };
        var result = CourseExporter.ExportCourseMarkdown(manifest, [topic], new() { References = "出处" });
        Assert.Equal(result, CourseExporter.ExportCourseMarkdown(manifest, [topic], new() { References = "出处" }));
        Assert.Equal(3, result.Split("data:image/svg+xml;base64,", StringSplitOptions.None).Length - 1);
        Assert.Equal(1, result.Split("Unique evidence", StringSplitOptions.None).Length - 1);
        foreach (var text in new[] { "Second line", "a = 2", "-2 ≤ x ≤ 1", "-4 ≤ y ≤ 3", "Scene words", "Fallback caption", "A. alpha",
            "B. second", "光 / ray", "Remember units", "出处 [1]", "notes · p. 9" })
            Assert.Contains(text, result, StringComparison.Ordinal);
        foreach (var text in new[] { "<script", "![remote]", "onload", "Not used", "private explanation" })
            Assert.DoesNotContain(text, result, StringComparison.Ordinal);
    }
}
