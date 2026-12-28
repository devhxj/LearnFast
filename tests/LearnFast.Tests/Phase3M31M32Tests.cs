using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Calendar;
using LearnFast.Core.Export;
using LearnFast.Core.Scheduling;
using LearnFast.Core.Security;
using Xunit;

namespace LearnFast.Tests;

public sealed class Phase3M31M32Tests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void LmsActionSafetyClassifier_EnforcesThreeLayerReadOnlyAndAntiBotBlocks()
    {
        const string origin = "https://lms.university.edu";

        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.AllowRead, LmsActionSafetyClassifier.Classify("GET", "https://lms.university.edu/courses/101/files/week1.pdf", origin).Verdict);
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.AllowRead, LmsActionSafetyClassifier.Classify("HEAD", "https://lms.university.edu/courses/101/modules", origin).Verdict);

        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockMutating, LmsActionSafetyClassifier.Classify("POST", "https://lms.university.edu/courses/101/files", origin).Verdict);
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockMutating, LmsActionSafetyClassifier.Classify("GET", "https://lms.university.edu/courses/101/assignments/1/submit", origin).Verdict);
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockMutating, LmsActionSafetyClassifier.Classify("GET", "https://lms.university.edu/courses/101/page", origin, actionLabel: "提交作业").Verdict);

        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl, LmsActionSafetyClassifier.Classify("GET", "http://lms.university.edu/courses/101", origin).Verdict);
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl, LmsActionSafetyClassifier.Classify("GET", "file:///etc/passwd", origin).Verdict);
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl, LmsActionSafetyClassifier.Classify("GET", "https://127.0.0.1/courses/101", origin).Verdict);
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl, LmsActionSafetyClassifier.Classify("GET", "https://169.254.169.254/latest/meta-data", origin).Verdict);
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockUnsafeUrl, LmsActionSafetyClassifier.Classify("GET", "https://evil.example/courses/101", origin).Verdict);

        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockAntiBotOrAuth, LmsActionSafetyClassifier.Classify("GET", "https://lms.university.edu/cdn-cgi/challenge", origin).Verdict);
        Assert.Equal(LearnFastDomainConstants.LmsActionVerdicts.BlockAntiBotOrAuth, LmsActionSafetyClassifier.Classify("GET", "https://lms.university.edu/courses/101", origin, hasCaptchaOrWafSignal: true).Verdict);

        Assert.True(LmsActionSafetyClassifier.IsAuthorizationActive(BaseNow, BaseNow.AddSeconds(60)));
        Assert.False(LmsActionSafetyClassifier.IsAuthorizationActive(BaseNow, BaseNow.AddMinutes(3)));
    }

    [Fact]
    public void CountdownIncludesUnscheduledCoursesAndTreatsLeapDayAsALocalDate()
    {
        static CoursePlanInput Input(string id, string? exam) =>
            new(new() { Id = id, Title = id, ExamDate = exam }, new(), new());
        var plan = new DailyPlanScheduler(new BetaMasteryCalculator()).BuildPlan(
            [Input("later", "2028-03-01"), Input("now", "2028-02-28"), Input("tomorrow", "2028-02-29"),
                Input("unknown", null), Input("past", "2028-02-27"), Input("bad", "2029-02-29")],
            new DateTimeOffset(2028, 2, 29, 2, 0, 0, TimeSpan.Zero), "2028-02-28", 5);
        Assert.Empty(plan.Items);
        Assert.Equal(["now", "tomorrow", "later"], plan.Exams.Select(e => e.CourseId));
        Assert.Equal([0, 1, 2], plan.Exams.Select(e => e.DaysLeft));
        Assert.Null(StudyDate.Parse("2028-02-28T00:00:00Z"));
    }

    [Fact]
    public void CalendarConvertsEachDueTimeInItsOwnSeasonAndMovesOverdueCardsToToday()
    {
        var course = new CourseManifestPayload { Id = "c", Title = "Math", ExamDate = "2027-07-10" };
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var reviews = new ReviewsSnapshotPayload
        {
            Cards = new()
            {
                ["late"] = new() { CardId = "late", State = "review", DueUtc = BaseNow.AddDays(-1) },
                ["dec"] = new() { CardId = "dec", State = "review", DueUtc = BaseNow.AddHours(18.5) },
                ["jul"] = new() { CardId = "jul", State = "review", DueUtc = new(2027, 7, 2, 4, 30, 0, TimeSpan.Zero) }
            }
        };
        var events = StudyCalendarBuilder.BuildEvents([new(course, new(), reviews)], BaseNow, "2026-12-25", zone);
        Assert.Equal(["2026-12-25", "2027-07-02", "2027-07-10"], events.Select(e => e.LocalDate));
        Assert.Equal([2, 1, 1], events.Select(e => e.Count));
    }

    [Fact]
    public void StudyCalendarBuilder_AggregatesEventsAndExportsRfc5545Ics()
    {
        var manifest = new CourseManifestPayload { Id = "c1", Title = "Math, Calc; 1", ExamDate = "2027-01-10" };
        var progress = new ProgressPayload
        {
            MistakeBook = new() { ["e1"] = new MistakeEntryPayload { ExerciseId = "e1", TopicId = "t1", NextDueUtc = BaseNow.AddDays(1) } }
        };
        var reviews = new ReviewsSnapshotPayload
        {
            Cards = new()
            {
                ["k1"] = new FsrsCardStatePayload { CardId = "k1", State = "review", DueUtc = BaseNow },
                ["k_new"] = new FsrsCardStatePayload { CardId = "k_new", State = "new", DueUtc = BaseNow }
            }
        };

        var events = StudyCalendarBuilder.BuildEvents([new CoursePlanInput(manifest, progress, reviews)], BaseNow, "2026-12-25");
        Assert.Equal(3, events.Count);
        var ics = StudyCalendarBuilder.ExportIcs(events, BaseNow);
        Assert.Contains("BEGIN:VCALENDAR\r\n", ics, StringComparison.Ordinal);
        Assert.Contains("Math\\, Calc\\; 1", ics, StringComparison.Ordinal);
        Assert.Contains("DTSTART;VALUE=DATE:20270110\r\n", ics, StringComparison.Ordinal);
    }

    [Fact]
    public void FsrsParameterFitter_HandlesLowSamplesAndImprovesOrPreservesLogLoss()
    {
        var dummyBefore = new FsrsCardStatePayload { CardId = "k", State = "review", Stability = 5.0, LastReviewUtc = BaseNow.AddDays(-10) };
        var dummyAfter = dummyBefore with { LastReviewUtc = BaseNow };

        // 样本不足保持默认权重
        var tooFew = Enumerable.Range(0, 5)
            .Select(i => new ReviewLogEntryPayload { EntryId = $"r{i}", CardId = "k", Rating = 3, ReviewedAtUtc = BaseNow, Before = dummyBefore, After = dummyAfter })
            .ToList();
        var lowRes = FsrsParameterFitter.Fit(tooFew, minRequiredSamples: 30);
        Assert.False(lowRes.Succeeded);
        Assert.True(lowRes.UsedDefaultWeights);

        // 足够样本执行优化，对数损失不劣化且参数有界（忽略 IsUndo）
        var samples = new List<ReviewLogEntryPayload>();
        for (var i = 0; i < 40; i++)
        {
            var rating = i % 3 == 0 ? 1 : 3;
            samples.Add(new ReviewLogEntryPayload
            {
                EntryId = $"s{i}",
                CardId = "k",
                Rating = rating,
                ReviewedAtUtc = BaseNow,
                Before = dummyBefore with { Stability = 4.0, LastReviewUtc = BaseNow.AddDays(-(i % 7 + 1)) },
                After = dummyAfter
            });
        }

        samples.Add(new ReviewLogEntryPayload { EntryId = "undo", CardId = "k", Rating = 1, ReviewedAtUtc = BaseNow, Before = dummyBefore, After = dummyAfter, IsUndo = true });
        var fit = FsrsParameterFitter.Fit(samples, minRequiredSamples: 30);
        Assert.True(fit.Succeeded);
        // 40 条原复习记录中最后 1 条被 IsUndo 抵消，有效拟合样本数为 39。
        Assert.Equal(39, fit.SampleCount);
        Assert.True(fit.LossAfter <= fit.LossBefore + 1e-9);
        Assert.InRange(fit.FittedWeights[20], 0.05, 0.50);
    }

    [Fact]
    public void CourseExporter_GeneratesMarkdownPrintableExamAnkiTsvAndFormulaSafeCsvRoundTrip()
    {
        using var ansDoc = JsonDocument.Parse("0");
        var manifest = new CourseManifestPayload
        {
            Id = "c1",
            Title = "Trigonometry",
            ExamDate = "2027-05-20",
            Topics = [new TopicSummaryPayload { Id = "t01", Title = "Unit Circle", File = "topics/t01.json" }],
            FormulaSheet = [new FormulaSheetEntryPayload("f1", "Pythagorean", "\\sin^2 x + \\cos^2 x = 1")]
        };
        var ex = new ExercisePayload
        {
            Id = "e1",
            Type = LearnFastDomainConstants.ExerciseTypes.SingleChoice,
            TopicId = "t01",
            Prompt = "What is radius?",
            Options = ["1", "2"],
            Answer = ansDoc.RootElement.Clone(),
            Solution = "Unit circle radius is 1."
        };
        var topic = new TopicFilePayload
        {
            TopicId = "t01",
            Lessons = [new LessonPayload { Id = "l1", Title = "Intro", Steps = [[new ContentBlockPayload { Type = "text", Markdown = "Radius is 1." }]] }],
            Exercises = [ex]
        };

        var md = CourseExporter.ExportCourseMarkdown(manifest, [topic]);
        Assert.Contains("# Trigonometry", md, StringComparison.Ordinal);
        Assert.Contains("Formula Sheet", md, StringComparison.Ordinal);

        var exam = new ExamInstancePayload { ExamId = "ex1", CourseId = "c1", Seed = 7, QuestionIds = ["e1"], Status = LearnFastDomainConstants.ExamStatuses.Submitted };
        var withoutKey = CourseExporter.ExportPrintableExamMarkdown(manifest, exam, new Dictionary<string, ExercisePayload> { ["e1"] = ex }, includeAnswerKey: false);
        var withKey = CourseExporter.ExportPrintableExamMarkdown(manifest, exam, new Dictionary<string, ExercisePayload> { ["e1"] = ex }, includeAnswerKey: true);
        Assert.DoesNotContain("## Answer Key", withoutKey, StringComparison.Ordinal);
        Assert.Contains("## Answer Key", withKey, StringComparison.Ordinal);

        CardPayload[] cards =
        [
            new() { Id = "k1", Front = "=SUM(A1:A2)", Back = "Line, \"quoted\"", TopicId = "t01", Refs = ["c01", "c02"] }
        ];
        var csv = CourseExporter.ExportFlashcardsCsv(cards);
        Assert.Contains("'=SUM(A1:A2)", csv, StringComparison.Ordinal);
        var imported = CourseExporter.ImportFlashcardsCsv(csv);
        Assert.Single(imported);
        Assert.Equal("=SUM(A1:A2)", imported[0].Front);
        Assert.Equal("Line, \"quoted\"", imported[0].Back);
        Assert.Equal(["c01", "c02"], imported[0].Refs);

        var tsv = CourseExporter.ExportFlashcardsAnkiTsv(cards);
        Assert.Contains("#separator:tab", tsv, StringComparison.Ordinal);
        Assert.Contains("#html:false", tsv, StringComparison.Ordinal);
    }
}
