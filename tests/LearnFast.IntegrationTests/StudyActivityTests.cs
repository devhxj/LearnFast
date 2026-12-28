using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>分步课文与临时练习共享成绩，书签、草稿和课堂检查彼此独立。</summary>
public sealed partial class StudyActivityTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("learnfast-study-");
    private readonly DesktopAppRuntime _runtime;
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public StudyActivityTests() => _runtime = new DesktopAppRuntime(Path.Join(_directory.FullName, "cfg"), _directory.FullName,
        new InMemoryMasterKeyProvider(), useFakeAi: true);

    public void Dispose()
    {
        _runtime.Dispose();
        CookPipelineG7Tests.DeleteDirectoryForce(_directory);
    }

    private async Task<CourseWorkspace> OpenAsync(Func<TopicFilePayload, TopicFilePayload>? transform = null)
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var repo = _runtime.CourseRepository;
        await repo.SaveManifestAsync(manifest, cancellationToken: Ct);
        foreach (var topic in topics) await repo.SaveTopicAsync(manifest.Id, transform?.Invoke(topic) ?? topic, cancellationToken: Ct);
        return await CourseWorkspace.OpenAsync(_runtime, manifest.Id, Now);
    }

    [Fact]
    public void EachQuestionRevealsOnlyTheNextSectionAndFreeFeedbackDoesNotCount()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var lesson = topics[0].Lessons[0];
        var ask = lesson.Steps[1][0];
        var second = ask with { Prompt = "另一个角呢？" };
        var answer = new ContentBlockPayload { Type = "text", Markdown = "讲解" };
        var study = new StudyPageState(manifest, topics[0], lesson with { Steps = [[ask, answer, second, answer]] });
        Assert.Same(ask, Assert.Single(study.VisibleBlocks));
        Assert.Null(study.AnswerAsk(second, 0));
        Assert.Null(study.AnswerAsk(ask, -1));
        Assert.True(study.CurrentStepHasBlockingAsk);
        Assert.NotNull(study.AnswerAsk(ask, 0));
        Assert.Equal(3, study.VisibleBlocks.Count);
        Assert.True(study.CurrentStepHasBlockingAsk);
        study.Mode = StudyWalkMode.Reading;
        Assert.Equal(4, study.VisibleBlocks.Count);
        Assert.Null(study.AnswerAsk(second, 0));
        study.Mode = StudyWalkMode.Free;
        Assert.Null(study.AnswerAsk(second, 0));
        Assert.NotNull(study.AnswerFor(second));
        study.Mode = StudyWalkMode.Guided;
        Assert.Null(study.AnswerFor(second));
        Assert.Null(study.AnswerAsk(ask, 0));
        Assert.Null(study.AnswerAsk(second, 0));
        Assert.False(study.CurrentStepHasBlockingAsk);
        Assert.Equal(1, study.ConceptState.ConsecutiveFirstTryCorrect);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddingAReadyTopicKeepsVariantsPreviewAndUnrelatedPractice(bool hasLessons)
    {
        var course = await OpenAsync(t => hasLessons ? t : t with { Lessons = [] });
        var full = course.Manifest;
        var published = course.Topics;
        var partial = full with { Topics = [full.Topics[0], full.Topics[1] with { Status = "needs_review" }] };
        course.RefreshContent(partial, [published[0]], Now);
        Assert.True(course.NextVariant());
        var variant = course.Practice[0];
        variant.InputText = "3.";
        var preview = course.NextExam;
        var study = course.Study;
        var block = study?.Lesson.Steps.SelectMany(s => s).Single(b => b.Type == "film");
        var playback = study?.Playback(block!);
        playback?.Seek(17);
        course.SetPractice([published[0].Exercises[0]], StudyActivity.Mistakes);
        var temporary = Assert.Single(course.Practice);
        temporary.InputText = "练习草稿";
        course.RefreshContent(full, published, Now);
        Assert.Equal(StudyActivity.Mistakes, course.Activity);
        Assert.Same(temporary, Assert.Single(course.Practice));
        Assert.Equal("练习草稿", temporary.InputText);
        Assert.Same(preview, course.NextExam);
        Assert.Same(study, course.Study);
        if (hasLessons)
        {
            Assert.Same(playback, study!.Playback(block!));
            Assert.Equal(17, playback!.Frame);
            Assert.Same(full, study.Manifest);
        }
        course.ReturnToLesson();
        Assert.Same(variant, course.Practice[0]);
        Assert.Equal("3.", variant.InputText);
        var updated = full with { ExamTemplates = [] };
        course.RefreshContent(updated, published, Now);
        Assert.NotSame(preview, course.NextExam);
    }

    [Fact]
    public async Task GeneratedPracticeKeepsDraftAndWrongSnapshotWithoutChangingTheExamPool()
    {
        var course = await OpenAsync();
        var first = course.Practice[0];
        first.InputText = "1";
        Assert.True(course.NextVariant());
        var variant = course.Practice[0];
        var seed = Assert.IsType<TemplateInstancePayload>(variant.Exercise.TemplateInstance);
        Assert.Equal(seed.Seed, course.Study!.Topic.Templates.Single().DefaultSeed);
        Assert.Same(variant, course.RecommendedPractice(Now));
        Assert.True(course.RecordPractice(variant, variant.Submit("-10"), Now));
        Assert.True(course.NextVariant());
        Assert.NotEqual(variant.Exercise.Id, course.Practice[0].Exercise.Id);
        Assert.Contains(first, course.Practice);
        Assert.Equal("1", first.InputText);
        Assert.DoesNotContain(variant.Exercise.Id, course.NextExam.Instance.QuestionIds);
        await course.SaveStudyAsync();
        var reopened = await CourseWorkspace.OpenAsync(_runtime, course.Manifest.Id, Now.AddDays(1));
        var retry = Assert.Single(reopened.RetryQuestions(Now.AddDays(1)));
        Assert.Equal(seed, retry.TemplateInstance);
        Assert.Equal(variant.Exercise.Prompt, retry.Prompt);
        Assert.Equal(variant.Exercise.Refs, retry.Refs);
        Assert.True(reopened.NextVariant());
        Assert.NotEqual(variant.Exercise.Id, reopened.Practice[0].Exercise.Id);
    }

    [Fact]
    public async Task WrongClassQuestionCanBeRetriedAfterRestartAndCourseChanges()
    {
        var course = await OpenAsync();
        var study = Assert.IsType<StudyPageState>(course.Study);
        Assert.True(study.TryNextStep());
        var block = study.VisibleBlocks.Single();
        var attempt = study.AnswerAsk(block, 1);
        Assert.True(attempt.HasValue);
        var (question, grade) = attempt.Value;
        course.RecordGrade(question, grade, false, "ask", Now);
        Assert.Null(study.AnswerAsk(block, 0));
        await course.SaveStudyAsync();
        var restored = await OpenAsync(topic => topic with { Lessons = [], Exercises = [] });
        Assert.Equal(0, restored.Progress.TotalAttempts);
        Assert.Equal(0, restored.Progress.CorrectAttempts);
        Assert.True(restored.Progress.TopicMastery[question.TopicId].Beta > 1);
        Assert.Equal(block.Prompt, Assert.Single(restored.Mistakes(Now)).PromptPreview);
        Assert.Empty(restored.RetryQuestions(Now));
        var due = Now.AddDays(1);
        var retry = Assert.Single(restored.RetryQuestions(due, question.TopicId));
        Assert.Equal(question.Id, retry.Id);
        restored.SetPractice([retry], StudyActivity.Mistakes);
        var card = Assert.Single(restored.Practice);
        Assert.True(restored.RecordPractice(card, card.Submit("0"), due));
        Assert.Equal(1, Assert.Single(restored.Mistakes(due)).StageIndex);
        Assert.False(restored.RecordPractice(card, card.Submit("0"), due));
        Assert.Equal(1, restored.Progress.TotalAttempts);
        await restored.SaveStudyAsync();
        var again = await CourseWorkspace.OpenAsync(_runtime, course.Manifest.Id, due);
        Assert.Equal(block.Prompt, Assert.Single(again.RetryQuestions(due, exerciseId: question.Id)).Prompt);
        Assert.Equal(1, Assert.Single(again.Mistakes(due)).StageIndex);
    }

    [Fact]
    public async Task OnlyValidGuidedFirstAnswersChangeMasteryAndRecentHistory()
    {
        var course = await OpenAsync();
        var study = Assert.IsType<StudyPageState>(course.Study);
        var card = course.Practice.First(c => c.Exercise.Id == "e01");
        Assert.False(course.RecordPractice(card, card.Submit("invalid"), Now));
        Assert.Equal(0, card.AttemptsUsed);
        var before = course.Progress;
        study.Mode = StudyWalkMode.Free;
        Assert.False(course.RecordPractice(card, card.Submit("1"), Now));
        Assert.Same(before, course.Progress);
        study.Mode = StudyWalkMode.Guided;
        Assert.False(course.RecordPractice(card, card.Submit("0"), Now));
        Assert.Same(before, course.Progress);
        var next = Assert.IsType<ExerciseCardState>(course.RecommendedPractice(Now));
        Assert.NotSame(card, next);
        next.UseTutorHint();
        course.MarkAssisted(next);
        next.RevealNextHint();
        course.MarkAssisted(next);
        Assert.True(study.ConceptState.NeedsReteach);
        Assert.NotSame(next, course.RecommendedPractice(Now));
        Assert.Equal(0, course.Progress.TotalAttempts);
        Assert.Equal("e02", next.Exercise.Id);
        var result = next.Submit("0,1");
        Assert.Equal(1, result.Score);
        Assert.True(course.RecordPractice(next, result, Now));
        Assert.False(course.RecordPractice(next, result, Now));
        Assert.Equal(1, course.Progress.TotalAttempts);
        Assert.False(course.Progress.PracticeHistory[next.Exercise.TopicId].LastCorrect);
        Assert.Equal(0, study.ConceptState.ConsecutiveFirstTryCorrect);
        await course.SaveStudyAsync();
        var restored = await CourseWorkspace.OpenAsync(_runtime, course.Manifest.Id, Now);
        Assert.Contains(next.Exercise.Id, restored.Progress.PracticeHistory[next.Exercise.TopicId].ExerciseIds);
        Assert.NotEqual(next.Exercise.Id, restored.RecommendedPractice(Now)?.Exercise.Id);
        var repeated = restored.Practice.Single(c => c.Exercise.Id == next.Exercise.Id);
        repeated.UseTutorHint();
        restored.MarkAssisted(repeated);
        Assert.False(restored.RecordPractice(repeated, repeated.Submit("0,1"), Now.AddMinutes(1)));
        Assert.Equal(1, restored.Progress.TotalAttempts);
    }

    [Fact]
    public async Task ExamReportOpensTheSelectedMistakeTopicById()
    {
        var course = await OpenAsync();
        course.StartExam();
        var exam = Assert.IsType<ExamSessionState>(course.Exam);
        var report = exam.Submit(_runtime.Grading);
        var topic = course.Manifest.Topics.First(t => report.TopicScoreRatios.ContainsKey(t.Id));
        string? selected = null;
        using var window = new InteractionWindow(420, 1800);
        window.Mount(new ExamView
        {
            Palette = ThemePalette.WarmPaper, Layout = window.Layout, Session = exam,
            Topics = course.Manifest.Topics, OnOpenMistakes = id => selected = id
        });
        window.Click(AppStrings.Format("exam.topic_mistakes", topic.Title));
        Assert.Equal(topic.Id, selected);
    }

    [Fact]
    public async Task DiagnosticBypassesAskGateAndReturnsToSameDraftWithoutMovingBookmark()
    {
        var course = await OpenAsync();
        var study = Assert.IsType<StudyPageState>(course.Study);
        var card = course.Practice[0];
        card.InputText = "draft";
        Assert.True(study.TryNextStep());
        await course.SaveStudyAsync();
        Assert.False(course.ShowingPractice);
        var plan = _runtime.DailyPlan.BuildPlan([course.Snapshot], Now, "2026-12-28");
        course.OpenPlanItem(Assert.Single(plan.Items, i => i.Kind == "diagnostic"), Now);
        Assert.True(course.ShowingPractice);
        Assert.Equal(StudyActivity.Diagnostic, course.Activity);
        Assert.Equal(2, course.Practice.Count);
        var first = course.Practice[0];
        Assert.Equal("e04", first.Exercise.Id);
        Assert.True(course.RecordPractice(first, first.Submit("unit circle"), Now));
        Assert.Equal(1, course.Progress.CorrectAttempts);
        await course.SaveStudyAsync(15);
        Assert.Empty(study.ConceptState.UsedExerciseIds);
        Assert.Equal(1, course.Progress.LastStepIndex);
        course.ReturnToLesson();
        Assert.Same(card, course.Practice[0]);
        Assert.Equal("draft", card.InputText);
        Assert.True(study.CurrentStepHasBlockingAsk);
        var late = first.Submit(first.InputText);
        Assert.False(course.RecordPractice(first, late, Now));
        Assert.Equal(1, course.Progress.TotalAttempts);
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public async Task CompactReferenceAndCardOnlyCourseExposeWorkingActions(string locale)
    {
        var course = await OpenAsync(t => t with { Lessons = [], Exercises = [] });
        Assert.Null(course.Study);
        using var culture = AppStrings.PushScopedCulture(locale);
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(420, 1100) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var review = false;
        void Mount()
        {
            host.Mount(new StudyActivityView
            {
                Course = course, Palette = ThemePalette.WarmPaper, Key = course.Activity,
                Layout = AdaptiveLayoutProfile.Resolve(ViewportMetrics.DesktopDefault with { WidthDp = 420, HeightDp = 1100 }),
                OnReference = course.OpenReference, OnReview = () => review = true, OnReturn = course.ReturnToLesson
            });
            Frame();
        }
        Mount();
        Click(AppStrings.Get("nav.review"));
        Assert.True(review);
        Click(AppStrings.Get("study.reference"));
        Assert.Equal(StudyActivity.Reference, course.Activity);
        Mount();
        Assert.NotNull(host.Root.Accessibility.FindFirstByName(course.Manifest.FormulaSheet[0].Title));
        Click(AppStrings.Get("study.citations_title") + " [1]");
        Assert.NotNull(host.Root.Accessibility.FindFirstByName(course.Manifest.Citations["cit_ref"].Quote!));
        Click(AppStrings.Get("study.return"));
        Assert.Equal(StudyActivity.Lesson, course.Activity);

        void Click(string name)
        {
            var target = host.Root.Accessibility.FindFirstByName(name);
            Assert.True(target is not null, name);
            var rect = target.Element.GetBoundingClientRect();
            Assert.InRange(rect.X, 0, 420 - rect.Width);
            Assert.InRange(rect.Y, 0, 1100 - rect.Height);
            var point = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1,
                point, PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(20)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1,
                point, PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(40)));
            Frame();
        }

        void Frame()
        {
            platform.RunFrame();
            host.RunFrame();
            platform.RunFrame();
        }
    }
}
