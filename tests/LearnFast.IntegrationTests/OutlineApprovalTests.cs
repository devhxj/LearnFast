using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.Agent.Runners;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Ingest;
using LearnFast.Core.Chunking;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Cook;
using LearnFast.Core.Grading;
using LearnFast.Core.Layout;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using EndReasons = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;

namespace LearnFast.IntegrationTests;

public sealed class OutlineApprovalTests
{
    [Fact]
    public async Task ReusePublishesOnlyCurrentReferencesAndRechecksChangedQuestions()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-reuse-");
        try
        {
            using var runtime = CreateRuntime(dir);
            var repo = runtime.CourseRepository;
            var seed = await runtime.Ingest.CreateTopicSeedAsync("course", "seed", "angles", "reference angles", cancellationToken: ct);
            var source = seed with { Pages = [seed.Pages[0], seed.Pages[0] with { PageNumber = 2, Text = "other notes" }] };
            await repo.SaveSourceAsync("course", source, ct);
            var runner = runtime.CreateCookOrchestrator([source]);
            var request = new CookPipelineRequest
            {
                CourseId = "course", RunId = "run", Sources = [source], OutlineApproved = true,
                CapabilitiesProvider = runtime.BuildCapabilitySnapshot
            };
            var first = await runner.RunAsync(request, ct);
            Assert.Equal(EndReasons.Completed, first.EndReason);
            var manifest = (await repo.LoadManifestAsync("course", ct))!;
            var referenced = Assert.Single(manifest.Citations);
            var other = Assert.Single(SourceEvidence.ConfirmedPages(source, ct), p => p.CitationId != referenced.Key);
            var keep = first.Outline!.Topics[0];
            var removed = first.Outline.Topics[^1];
            var old = (await repo.LoadTopicAsync("course", removed.Id, ct))!;
            await repo.SaveTopicAsync("course", old with
            {
                Cards = old.Cards.Select(c => c with { Refs = [other.CitationId] }).ToArray()
            }, cancellationToken: ct);
            manifest.Citations[other.CitationId] = other.Cite(other.Text);
            await repo.SaveManifestAsync(manifest, cancellationToken: ct);
            var changed = (await repo.LoadTopicAsync("course", keep.Id, ct))!;
            Assert.All(changed.Exercises, e => Assert.True(ExerciseReview.IsCurrent(e)));
            var question = changed.Exercises[0] with { Hints = ["独立复核新增提示。"] };
            Assert.False(ExerciseReview.IsCurrent(question));
            await repo.SaveTopicAsync("course", changed with
            {
                Exercises = [question, .. changed.Exercises.Skip(1)]
            }, cancellationToken: ct);
            var second = await runner.RunAsync(request with
            {
                Approval = new(first.OutlineRevision!, first.Outline.CourseTitle, [keep])
            }, ct);
            Assert.Equal(EndReasons.Completed, second.EndReason);
            Assert.Equal(1, second.ExecutedUnits);
            var trimmed = (await repo.LoadManifestAsync("course", ct))!;
            Assert.Equal(keep.Id, Assert.Single(trimmed.Topics).Id);
            Assert.Equal(referenced, Assert.Single(trimmed.Citations));
            var reviewed = (await repo.LoadTopicAsync("course", keep.Id, ct))!;
            Assert.True(ExerciseReview.IsCurrent(reviewed.Exercises[0]));
            Assert.Equal(question.Hints, reviewed.Exercises[0].Hints);

            // 伪造摘录后，仍有相同 ID 的大纲出处也不能替旧单元绕过原文复核。
            trimmed.Citations[referenced.Key] = referenced.Value with { Quote = "forged" };
            await repo.SaveManifestAsync(trimmed, cancellationToken: ct);
            var repaired = await runner.RunAsync(request, ct);
            Assert.Equal(EndReasons.Completed, repaired.EndReason);
            Assert.True(repaired.ExecutedUnits >= 3);
            Assert.Equal(referenced, Assert.Single((await repo.LoadManifestAsync("course", ct))!.Citations));
            var again = await runner.RunAsync(request, ct);
            Assert.Equal(0, again.ExecutedUnits);
            Assert.Equal(referenced, Assert.Single((await repo.LoadManifestAsync("course", ct))!.Citations));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Theory]
    [InlineData("standard", true)]
    [InlineData("deep", false)]
    public async Task FullCourseMatchesPublishedQuotasAndBlindedReview(string tier, bool tools)
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-scale-");
        try
        {
            using var runtime = CreateRuntime(dir);
            var scale = CourseScaleProfile.Resolve(tier);
            var source = await runtime.Ingest.CreateTopicSeedAsync("course", "seed", "angles", "reference angles", cancellationToken: ct);
            var fake = new ScriptedCookFakeChatClient(injectInvalidFirstDraft: true);
            var runner = new CookOrchestrator(runtime.CourseRepository, runtime.RetrievalService,
                new CookPipelineRoleRunner(() => fake, runtime.Validator), runtime.Grading, validator: runtime.Validator);
            var result = await runner.RunAsync(new()
            {
                CourseId = "course", RunId = "run", ScaleTier = tier, Sources = [source], OutlineApproved = true,
                CapabilitiesProvider = () => CapabilityProfile.BaselineTextOnly with { SupportsTools = tools }, MaxWriteConcurrency = 6
            }, ct);
            Assert.Equal(EndReasons.Completed, result.EndReason);
            Assert.Equal(scale.Topics.Min, result.TopicsReady);
            Assert.Equal(1 + scale.Topics.Min * (3 + scale.Exercises.Min), result.ExecutedUnits);
            var manifest = await runtime.CourseRepository.LoadManifestAsync("course", ct);
            Assert.NotNull(manifest);
            var estimate = OutlineEstimateCalculator.Estimate(result.Outline, tier);
            Assert.Equal(scale.Topics.Min * scale.Exercises.Min, estimate.EstimatedExercises);
            Assert.Equal(scale.Topics.Min * scale.Cards.Min, estimate.EstimatedCards);
            Assert.All(manifest.FormulaSheet.SelectMany(f => f.Refs!), id => Assert.True(manifest.Citations.ContainsKey(id)));
            var prompts = new HashSet<string>();
            foreach (var topic in manifest.Topics)
            {
                var saved = await runtime.CourseRepository.LoadTopicAsync("course", topic.Id, ct);
                Assert.NotNull(saved);
                Assert.Equal(scale.Lessons.Min, saved.Lessons.Count);
                var blocks = saved.Lessons.SelectMany(l => l.Steps).SelectMany(s => s).ToList();
                Assert.Equal(scale.Blocks.Min, blocks.Count);
                Assert.Equal(scale.MinVisuals, blocks.Count(LessonContent.IsVisual));
                Assert.Equal(scale.Cards.Min, saved.Cards.Count);
                Assert.Equal(scale.Exercises.Min, saved.Exercises.Count);
                Assert.All(saved.Exercises, e =>
                {
                    Assert.True(prompts.Add(e.Prompt));
                    Assert.Equal("verified", e.Review.Status);
                });
            }
            // 每个写作单元一次检索、提交、收尾，盲审只有提交和收尾。两条路径均有一次被拒后的修复。
            var writers = 1 + 3 * result.TotalTopics;
            var reviews = result.TotalTopics * scale.Exercises.Min;
            Assert.Equal((tools ? 3 * writers + 2 * reviews : writers + reviews) + 1, fake.TotalCalls);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public async Task EditedOutlineIsBoundToItsPlanAndCannotIntroduceNewEvidence()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-approval-");
        try
        {
            var ct = TestContext.Current.CancellationToken;
            using var runtime = CreateRuntime(dir);
            var source = await runtime.Ingest.CreateTopicSeedAsync("course", "seed", "angle", "angles", cancellationToken: ct);
            var runner = runtime.CreateCookOrchestrator([source]);
            var request = new CookPipelineRequest
            {
                CourseId = "course", RunId = "run", Sources = [source], CapabilitiesProvider = runtime.BuildCapabilitySnapshot
            };
            var plan = await runner.RunAsync(request, ct);
            Assert.Equal(EndReasons.AwaitingOutlineApproval, plan.EndReason);
            var editor = new OutlineEditorState(plan.Outline!, plan.OutlineRevision, CourseScaleProfile.Compact, [source], runtime.Validator);
            editor.RenameCourse("Angles");
            var original = editor.Draft.Topics;
            editor.RemoveTopic(original[1].Id);
            Assert.DoesNotContain(original[1].Id, editor.Draft.Topics[^1].PrereqTopicIds);
            editor.AddTopic();
            Assert.Equal("invalid_topic_title", editor.FirstIssue?.Code);
            editor.RenameTopic(editor.Draft.Topics[^1].Id, "Added");
            editor.AdjustWeight(original[0].Id, 1);
            Assert.Null(editor.FirstIssue);
            var approval = editor.Approve();
            var forged = approval with { Topics = [approval.Topics[0] with { SourceRefs = ["unread"] }] };
            var rejected = await runner.RunAsync(request with { Approval = forged }, ct);
            Assert.Equal(EndReasons.AwaitingOutlineApproval, rejected.EndReason);
            Assert.Equal("unauthorized_citation", rejected.PauseReason);
            Assert.Equal(plan.OutlineRevision, rejected.OutlineRevision);
            Assert.Equal(0, rejected.ExecutedUnits);
            Assert.Null(await runtime.CourseRepository.LoadManifestAsync("course", ct));
            var result = await runner.RunAsync(request with { Approval = approval }, ct);
            Assert.Equal(EndReasons.Completed, result.EndReason);
            var manifest = await runtime.CourseRepository.LoadManifestAsync("course", ct);
            Assert.NotNull(manifest);
            Assert.Equal("Angles", manifest.Title);
            Assert.Equal("Added", manifest.Topics[^1].Title);
            Assert.Equal(original[0].Weight + 1, manifest.Topics[0].Weight);
            Assert.NotEqual(plan.OutlineRevision, result.OutlineRevision);
            var stale = await runner.RunAsync(request with { Approval = approval }, ct);
            Assert.Equal(EndReasons.AwaitingOutlineApproval, stale.EndReason);
            Assert.Equal(0, stale.ExecutedUnits);

            var nextRequest = request with { ScaleTier = "standard" };
            var next = await runner.RunAsync(nextRequest with { Approval = approval, OutlineApproved = true }, ct);
            Assert.Equal(EndReasons.AwaitingOutlineApproval, next.EndReason);
            Assert.Equal(1, next.ExecutedUnits);
            Assert.Equal(CourseScaleProfile.Standard.Topics.Min, next.TotalTopics);
            Assert.NotEqual(plan.OutlineRevision, next.OutlineRevision);
            var trimmed = new OutlineApproval(next.OutlineRevision!, "Standard", [next.Outline!.Topics[0]]);
            var done = await runner.RunAsync(nextRequest with { Approval = trimmed }, ct);
            Assert.Equal(EndReasons.Completed, done.EndReason);
            Assert.Equal(1, done.ReusedUnitsSkipped);
            var first = await runtime.CourseRepository.LoadTopicAsync("course", trimmed.Topics[0].Id, ct);
            Assert.Equal(CourseScaleProfile.Standard.Exercises.Min, first!.Exercises.Count);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public void NewTopicReceivesFocusAndCannotBeApprovedUntilItHasAName()
    {
        using var culture = AppStrings.PushScopedCulture("en");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(1050, 820) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var source = new SourceManifestPayload
        {
            SourceId = "s", SourceKind = "image", Title = "Board", RawSha256 = "raw",
            Pages = [new() { PageNumber = 2, Text = "example", Status = "confirmed" }]
        };
        var plan = new CookOutlinePayload
        {
            CourseTitle = "Course", Topics = [new() { Id = "t", Title = "Topic", SourceRefs = ["cit_s_p2"] }]
        };
        var editor = new OutlineEditorState(plan, "version", CourseScaleProfile.Compact, [source], new CourseValidator(new GradingEngine()));
        var approved = false;
        host.Mount(new OutlineEditorView
        {
            Editor = editor, Palette = ThemePalette.WarmPaper, Layout = AdaptiveLayoutProfile.DesktopDefault,
            OnApprove = () => approved = true
        });
        Frame();
        Click("Add topic");
        Assert.Equal(2, editor.Draft.Topics.Count);
        var input = Assert.IsType<InputElement>(host.Root.FocusManager.FocusedElement);
        window.SendText("An");
        Frame();
        Assert.Same(input, host.Root.FocusManager.FocusedElement);
        window.SendText("gles");
        Frame();
        Assert.Equal("Angles", editor.Draft.Topics[1].Title);
        Click("Reset outline");
        Assert.Single(editor.Draft.Topics);
        Click("Add topic");
        Click(AppStrings.Get("outline.start_cook"));
        Assert.False(approved);
        Click("Topic 2 title");
        window.SendText("Angles");
        Frame();
        Click(AppStrings.Get("outline.start_cook"));
        Assert.True(approved);

        void Frame()
        {
            platform.RunFrame();
            host.RunFrame();
            platform.RunFrame();
            host.RunFrame();
        }

        void Click(string name)
        {
            // 按钮和它的静态文本都在无障碍树中，父节点先出现。
            var target = host.Root.Accessibility.FindFirstByName(name);
            Assert.NotNull(target);
            var rect = target.Element.GetBoundingClientRect();
            var point = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1,
                point, PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(20)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1,
                point, PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(40)));
            Frame();
        }
    }

    private static DesktopAppRuntime CreateRuntime(DirectoryInfo dir) => new(
        Path.Combine(dir.FullName, "cfg"), Path.Combine(dir.FullName, "data"), new InMemoryMasterKeyProvider(), useFakeAi: true);
}
