using System.Text.Json;
using AwAUI.Platform;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Exercises;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.IntegrationTests;

/// <summary>从桌面按键事件进入实际页面。覆盖切题、答题反馈后的重排，以及编辑器和按钮原有的按键语义。</summary>
public sealed class LearningKeyboardTests
{
    private static readonly CourseManifestPayload Manifest = new()
    {
        Id = "light", Title = "光学", Topics = [new() { Id = "lens", Title = "透镜", Status = "ready", File = "topics/lens.json" }]
    };

    private static ExercisePayload Question(string type, string key) => new()
    {
        Id = type, Type = type, TopicId = "lens", Prompt = "Q " + type, Answer = JsonElement.Parse(key)
    };

    private static ContentBlockPayload Ask(string type, string answer) => new()
    {
        Type = "ask", Kind = type, Options = ["初始", "中间", "最终"], Prompt = "测试" + type, Answer = JsonElement.Parse(answer)
    };

    private static StudyPageState CreateStudy(params ContentBlockPayload[] blocks)
    {
        var lesson = new LessonPayload { Id = "intro", Title = "光路", Steps = [blocks, [new() { Type = "text", Markdown = "下一页讲解" }]] };
        return new(Manifest, new() { TopicId = "lens", Lessons = [lesson] }, lesson);
    }

    [Fact]
    public void ClassroomSelectionWaitsForEnterAndOnlyTheVisibleQuestionCanReceiveKeys()
    {
        var single = Ask(Types.SingleChoice, "1");
        var multi = Ask(Types.MultiChoice, "[0,2]");
        var study = CreateStudy(single, multi);
        using var ui = new InteractionWindow(1270, 1300);
        var page = new MainPage { InitialTab = MainPage.TabStudy, StudyState = study };
        ui.Mount(page);
        Assert.False(page.HandleShortcut("B", false, isComposing: true));
        ui.TypeKey(PhysicalKey.ArrowRight);
        Assert.Equal(0, study.CurrentStepIndex);
        ui.TypeKey(PhysicalKey.KeyB);
        Assert.Null(study.AnswerFor(single));
        Assert.Single(study.VisibleBlocks);
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal("correct", study.AnswerFor(single)?.Outcome);
        Assert.Equal(2, study.VisibleBlocks.Count);
        ui.RepeatKey(PhysicalKey.Enter, "Enter");
        Assert.Null(study.AnswerFor(multi));
        ui.TypeKey(PhysicalKey.Enter);
        ui.TypeKey(PhysicalKey.Digit3);
        ui.RepeatKey(PhysicalKey.Digit3, "3");
        ui.TypeKey(PhysicalKey.KeyA);
        ui.TypeKey(PhysicalKey.NumpadEnter);
        Assert.Equal("correct", study.AnswerFor(multi)?.Outcome);
        Assert.Equal(2, study.ConceptState.UsedExerciseIds.Count);
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal(1, study.CurrentStepIndex);
        ui.TypeKey(PhysicalKey.ArrowLeft);
        Assert.Equal(0, study.CurrentStepIndex);
        ui.TypeKey(PhysicalKey.ArrowRight);
        Assert.Equal(1, study.CurrentStepIndex);
        study.Mode = StudyWalkMode.Reading;
        Assert.False(page.HandleShortcut("ArrowLeft", false));
        Assert.False(page.HandleShortcut("A", false));
    }

    [Theory]
    [InlineData(460, 660, "en")]
    [InlineData(460, 660, "ja")]
    [InlineData(1250, 820, "ko")]
    [InlineData(1250, 820, "zh-Hans")]
    public void IncorrectAnswerUnlocksFollowingPromptAndEnterRevealsItOnlyOnce(int width, int height, string culture)
    {
        using var language = AppStrings.PushScopedCulture(culture);
        var first = Ask(Types.SingleChoice, "0");
        var next = Ask(Types.MultiChoice, "[2]");
        var study = CreateStudy(first, new() { Type = "text", Markdown = string.Join("\n", Enumerable.Repeat("解释正文", 45)) }, next);
        using var ui = new InteractionWindow(width, height);
        ui.Mount(new MainPage { InitialTab = MainPage.TabStudy, StudyState = study, InitialLanguage = culture });
        Assert.Equal(ui.Layout.ShowKeyboardShortcutHints, ui.Has(string.Join(" · ",
            AppStrings.Get("exercise.keys_select"), AppStrings.Get("exercise.keys_check"))));
        ui.TypeKey(PhysicalKey.Digit2);
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal("incorrect", study.AnswerFor(first)?.Outcome);
        ui.TypeKey(PhysicalKey.Enter);
        ui.Frame();
        ui.Bounds(next.Prompt!);
        ui.TypeKey(PhysicalKey.KeyC);
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal("correct", study.AnswerFor(next)?.Outcome);
        Assert.Equal("incorrect", study.AnswerFor(first)?.Outcome);
        Assert.Equal(2, study.ConceptState.UsedExerciseIds.Count);
    }

    [Fact]
    public void NumericInputKeepsCaretKeysAndEnterSubmitsOnlyThisField()
    {
        var number = Ask(Types.Numeric, "32") with { Options = null };
        var study = CreateStudy(number);
        using var ui = new InteractionWindow(1280, 1350);
        var page = new MainPage { InitialTab = MainPage.TabStudy, StudyState = study };
        ui.Mount(page);
        ui.Type(number.Prompt!, "2");
        ui.TypeKey(PhysicalKey.ArrowLeft);
        ui.TypeFocused("3");
        var editor = Assert.IsType<InputElement>(ui.Host.Root.FocusManager.FocusedElement);
        Assert.Equal("32", editor.Value);
        Assert.False(page.HandleShortcut("1", false, focusInTextInput: true));
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal("correct", study.AnswerFor(number)?.Outcome);
        Assert.Equal(0, study.CurrentStepIndex);
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal(1, study.CurrentStepIndex);
    }

    [Fact]
    public void ExamKeysShareOrderingAndBooleanTokensAndNeverSubmitTheLastQuestion()
    {
        var ordering = Question(Types.Ordering, "[1,0,2]") with { Options = ["second", "first", "final"] };
        var binary = Question(Types.TrueFalse, "false");
        var essay = Question(Types.OpenEnded, "\"essay\"");
        var exam = new ExamSessionState(new()
        {
            ExamId = "test", CourseId = Manifest.Id, RemainingSeconds = 60, QuestionIds = [ordering.Id, binary.Id, essay.Id]
        }, new[] { ordering, binary, essay }.ToDictionary(q => q.Id));
        using var ui = new InteractionWindow(1300, 1200);
        var page = new MainPage { InitialTab = MainPage.TabExam, ExamState = exam };
        ui.Mount(page);
        ui.TypeKey(PhysicalKey.KeyB);
        ui.TypeKey(PhysicalKey.KeyA);
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal(0, exam.CurrentIndex);
        Assert.Equal("1,0", exam.Instance.DraftAnswers[ordering.Id]);
        ui.TypeKey(PhysicalKey.Digit3);
        Assert.True(ui.Has("first → second → final"));
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal(1, exam.CurrentIndex);
        ui.TypeKey(PhysicalKey.Digit2);
        Assert.Equal("false", exam.Instance.DraftAnswers[binary.Id]);
        ui.TypeKey(PhysicalKey.ArrowLeft);
        Assert.Equal(0, exam.CurrentIndex);
        ui.TypeKey(PhysicalKey.ArrowRight);
        Assert.Equal(1, exam.CurrentIndex);
        ui.TypeKey(PhysicalKey.ArrowRight);
        Assert.Equal(2, exam.CurrentIndex);
        ui.Type(essay.Prompt, "response");
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Contains('\n', exam.Instance.DraftAnswers[essay.Id]);
        ui.TypeKey(PhysicalKey.ArrowLeft);
        Assert.Equal(2, exam.CurrentIndex);
        Assert.False(page.HandleShortcut("Enter", false));
        Assert.True(exam.InProgress);
        Assert.Null(exam.Report);
    }

    [Fact]
    public void FocusedButtonActivatesOnceInsteadOfSubmittingOrMovingThePaper()
    {
        var question = Question(Types.MultiChoice, "[0]") with { Options = ["pick this", "other"] };
        var session = new ExamSessionState(new() { ExamId = "e", CourseId = "c", QuestionIds = [question.Id] },
            new Dictionary<string, ExercisePayload> { [question.Id] = question });
        using var ui = new InteractionWindow(1130, 1110);
        ui.Mount(new MainPage { InitialTab = MainPage.TabExam, ExamState = session });
        ui.Host.Root.Accessibility.FindFirstByName("pick this")!.Element.Focus();
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal("0", session.Instance.DraftAnswers[question.Id]);
        ui.TypeKey(PhysicalKey.Space);
        Assert.Empty(session.Instance.DraftAnswers[question.Id]);
        Assert.False(session.ConfirmingSubmission);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AdaptivePracticeAndStandaloneDiagnosticAdvanceWithoutDoubleCounting(bool diagnostic)
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        var folder = Directory.CreateTempSubdirectory("learnfast-keys-");
        try
        {
            using var runtime = new DesktopAppRuntime(Path.Combine(folder.FullName, "cfg"), folder.FullName,
                new InMemoryMasterKeyProvider(), useFakeAi: true);
            var repo = runtime.CourseRepository;
            var ct = TestContext.Current.CancellationToken;
            var first = Question(Types.SingleChoice, "0") with { Options = ["north", "south"] };
            var second = first with { Id = "second", Prompt = "Q second", Options = ["east", "west"] };
            // 快速诊断每个未学主题只抽一题，课内练习则来自同一课次。
            var manifest = diagnostic ? Manifest with
            {
                Topics = [.. Manifest.Topics, new() { Id = "mirror", Title = "反射镜", Status = "ready", File = "topics/mirror.json" }]
            } : Manifest;
            await repo.SaveManifestAsync(manifest, cancellationToken: ct);
            if (diagnostic)
                await repo.SaveTopicAsync(Manifest.Id, new() { TopicId = "mirror", Exercises = [second with { TopicId = "mirror" }] }, cancellationToken: ct);
            await repo.SaveTopicAsync(Manifest.Id, new()
            {
                TopicId = "lens", Lessons = [new() { Id = "l1", Title = "光学导论", Steps = [[new() { Type = "text", Markdown = "开始练习" }]] }],
                Exercises = diagnostic ? [first] : [first, second]
            }, cancellationToken: ct);
            using (var ui = new InteractionWindow(1230, 1330))
            {
                var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabStudy };
                ui.Mount(page);
                ui.WaitFor(first.Prompt);
                if (diagnostic)
                {
                    var item = new DailyPlanItemPayload(Manifest.Id, "diagnostic", "lens", Manifest.Title, 10, 1, "cold");
                    Assert.True(page.OpenCourseAsync(Manifest.Id, planItem: item).IsCompletedSuccessfully);
                    ui.Frame();
                    ui.WaitFor(AppStrings.Format("today.diagnostic", Manifest.Title));
                }
                Assert.True(ui.Has(first.Prompt));
                Assert.True(ui.Has(second.Prompt));
                ui.TypeKey(PhysicalKey.KeyA);
                ui.TypeKey(PhysicalKey.Enter);
                ui.RepeatKey(PhysicalKey.Enter, "Enter");
                ui.TypeKey(PhysicalKey.Enter);
                ui.TypeKey(PhysicalKey.Digit1);
                ui.TypeKey(PhysicalKey.Enter);
            }
            var progress = await repo.LoadProgressAsync(Manifest.Id, ct);
            Assert.Equal(2, progress.TotalAttempts);
            Assert.Equal(2, progress.CorrectAttempts);
            if (diagnostic) Assert.Null(progress.LastLessonId);
            else Assert.Equal(2, progress.ConceptStates["l1"].ConsecutiveFirstTryCorrect);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(folder); }
    }

    [Fact]
    public void MultiSelectSortsByDisplayedIndexAndRejectsOutOfRangeKeys()
    {
        var options = Enumerable.Range(1, 26).Select(i => "项" + i).ToArray();
        var question = Question(Types.MultiChoice, "[2,10]") with { Options = options };
        Assert.Null(ExerciseChoices.Select(question, "", 26));
        Assert.Null(ExerciseChoices.Select(question, "", -1));
        Assert.Equal("2,10", ExerciseChoices.Select(question, "10", 2));
        Assert.Equal("2,10", ExerciseChoices.Select(question, "k", 2));
        Assert.Equal("2", ExerciseChoices.Select(question, "C，K", 10));
        Assert.Equal("2", ExerciseChoices.Select(question, "K,?", 2));
        Assert.Equal("2", ExerciseChoices.Select(question, "2,10", 10));
        Assert.Equal("25", ExerciseChoices.Select(question, "", 25));
    }
}
