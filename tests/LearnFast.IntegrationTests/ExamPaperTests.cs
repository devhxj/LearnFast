using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Cook;
using LearnFast.Core.Grading;
using LearnFast.Core.Layout;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using Ends = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.IntegrationTests;

/// <summary>样卷标记、检索授权、结构审批和实际考试题型必须保持一致。</summary>
public sealed class ExamPaperTests
{
    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task SelectedPaperReachesOnlyTheApprovedExam(bool tools, bool useTemplate)
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-paper-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(dir.FullName, "config"), dir.FullName,
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var book = await runtime.TextMaterials.PasteAsync("c", "book", "核心概念与参考角。", "Notes", ct);
            var exam = await runtime.TextMaterials.PasteAsync("c", "paper", "参考角计算模拟卷，限时30分钟。计算题5道，每题10分。", "2025", ct);
            var review = new IngestReviewState([book, exam]);
            review.ToggleExamPaper("book");
            review.ToggleExamPaper("paper");
            review.ConfirmPage("book", 1);
            Assert.False(review.CanEnterPlanning());
            review.ConfirmAllEligiblePages();
            Assert.True(review.CanEnterPlanning());
            Assert.Equal("paper", Assert.Single(review.Sources, s => s.IsExamPaper).SourceId);
            var original = ReuseKeyCalculator.CollectConfirmedSourceHashes(review.Sources);
            review.ToggleExamPaper("paper");
            Assert.NotEqual(original, ReuseKeyCalculator.CollectConfirmedSourceHashes(review.Sources));
            review.ToggleExamPaper("paper");
            var repo = runtime.CourseRepository;
            foreach (var source in review.Sources) await repo.SaveSourceAsync("c", source, ct);
            var runner = runtime.CreateCookOrchestrator(review.Sources);
            var request = new CookPipelineRequest
            {
                CourseId = "c", RunId = "r", Sources = review.Sources,
                CapabilitiesProvider = () => CapabilityProfile.BaselineTextOnly with { SupportsTools = tools }
            };
            var plan = await runner.RunAsync(request, ct);
            Assert.Equal(Ends.AwaitingOutlineApproval, plan.EndReason);
            var editor = new OutlineEditorState(plan.Outline!, plan.OutlineRevision, CourseScaleProfile.Compact, review.Sources, runtime.Validator);
            Assert.Null(editor.FirstIssue);
            Assert.Equal(["cit_paper_p1"], editor.AvailableTemplate!.SourceRefs);
            if (!useTemplate) editor.ToggleExamTemplate();
            var result = await runner.RunAsync(request with { Approval = editor.Approve() }, ct);
            Assert.Equal(Ends.Completed, result.EndReason);
            var workspace = await CourseWorkspace.OpenAsync(runtime, "c", DateTimeOffset.UtcNow);
            var preview = workspace.NextExam;
            if (useTemplate)
            {
                var saved = Assert.Single(workspace.Manifest.ExamTemplates);
                Assert.Equal("paper", workspace.Manifest.Citations[Assert.Single(saved.SourceRefs)].SourceId);
                Assert.Equal(30 * 60, preview.Instance.RemainingSeconds);
                Assert.Equal(Types.Numeric, Assert.Single(preview.Sections).ExerciseType);
                Assert.Equal(5, preview.Instance.QuestionIds.Count);
                Assert.Equal(50, preview.TotalPoints);
            }
            else
            {
                Assert.Empty(workspace.Manifest.ExamTemplates);
                Assert.Equal(workspace.Topics.Count, preview.Sections.Count);
                Assert.Equal(workspace.Topics.Sum(t => t.Exercises.Count), preview.Instance.QuestionIds.Count);
            }
            workspace.StartExam();
            Assert.Equal(preview.Instance.QuestionIds, workspace.Exam!.Instance.QuestionIds);
            Assert.Equal(preview.Instance.QuestionPoints, workspace.Exam.Instance.QuestionPoints);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    private static CookOutlinePayload Outline() => new()
    {
        CourseTitle = "Angles", Topics =
        [
            new() { Id = "one", Title = "First", SourceRefs = ["cit_paper_p1"] },
            new() { Id = "two", Title = "Second", SourceRefs = ["cit_paper_p1"] }
        ],
        ExamTemplate = new()
        {
            Id = "exam", Title = "Sample exam", DurationMinutes = 40, SourceRefs = ["cit_paper_p1"],
            Sections = [new("Mixed", [], 3, 1), new("Calculation", ["two"], 2, 5, Types.Numeric)]
        }
    };

    [Fact]
    public void TemplateMustBeGroundedInBothTheSelectedPaperAndCurrentRun()
    {
        var outline = Outline();
        var template = outline.ExamTemplate!;
        var validator = new CourseValidator(new GradingEngine());
        HashSet<string> read = ["cit_paper_p1", "notes"];
        HashSet<string> sample = ["cit_paper_p1", "unread"];
        Assert.True(validator.ValidateOutline(outline, read, examPaperIds: sample).IsValid);
        Assert.False(validator.ValidateOutline(outline, read).IsValid);
        void Invalid(ExamTemplatePayload invalid, string code = "invalid_exam_template") =>
            Assert.Contains(validator.ValidateOutline(outline with { ExamTemplate = invalid }, read,
                examPaperIds: sample).Issues, i => i.Code == code);
        Invalid(template with { SourceRefs = ["notes"] }, "not_exam_paper");
        Invalid(template with { SourceRefs = ["unread"] }, "unauthorized_citation");
        Invalid(template with { SourceRefs = null! }, "missing_citation");
        Invalid(template with { DurationMinutes = 0 });
        Invalid(template with { DurationMinutes = int.MaxValue });
        Invalid(template with { Sections = null! });
        Invalid(template with { Sections = [new("Unknown", [], 1, 1, "other")] });
        Invalid(template with { Sections = [new("Invalid topic", ["removed"], 1, 1)] });
        Invalid(template with { Sections = [new("Empty", [], 0, 1)] });
        Invalid(template with { Sections = [new("Excessive", [], int.MaxValue, 2)] });
        var restricted = OutlineApproval.RestrictTemplate(template, outline.Topics.Take(1));
        Assert.Equal("Mixed", Assert.Single(restricted!.Sections).Title);
        Assert.Null(OutlineApproval.RestrictTemplate(template with { Sections = [template.Sections[1]] }, outline.Topics.Take(1)));
    }

    [Fact]
    public void HeadlessOutlineShowsTheExamAndLetsUserOptOutAndRestore()
    {
        using var culture = AppStrings.PushScopedCulture("en");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1050, 950) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var source = new SourceManifestPayload
        {
            SourceId = "paper", Title = "2025", SourceKind = "pdf", IsExamPaper = true, RawSha256 = "raw",
            Pages = [new() { PageNumber = 1, Status = "confirmed", Text = "Test" }]
        };
        var editor = new OutlineEditorState(Outline(), "revision", CourseScaleProfile.Compact, [source], new CourseValidator(new GradingEngine()));
        host.Mount(new OutlineEditorView { Editor = editor, Palette = ThemePalette.WarmPaper, Layout = AdaptiveLayoutProfile.DesktopDefault });
        host.RunFrame();
        Assert.NotNull(host.Root.Accessibility.FindFirstByName("Numeric answer"));
        Assert.NotNull(host.Root.Accessibility.FindFirstByName(AppStrings.Format("exam.preview", 5, 13, 40)));
        Click("Use topic weights");
        Assert.False(editor.Approve().UseExamTemplate);
        Assert.Null(host.Root.Accessibility.FindFirstByName("Numeric answer"));
        Click("Use sample structure");
        Assert.True(editor.Approve().UseExamTemplate);
        Assert.NotNull(host.Root.Accessibility.FindFirstByName("Numeric answer"));

        void Click(string label)
        {
            var box = host.Root.Accessibility.FindFirstByName(label)!.Element.GetBoundingClientRect();
            var point = new Point(box.X + box.Width / 2, box.Y + box.Height / 2);
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(20)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1, point,
                PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(40)));
            platform.RunFrame();
            host.RunFrame();
        }
    }
}
