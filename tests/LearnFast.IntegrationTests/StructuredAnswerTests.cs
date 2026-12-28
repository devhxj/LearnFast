using System.Text.Json;
using AwAUI;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Grading;
using Xunit;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.IntegrationTests;

/// <summary>通过真实题号、草稿序列化及交卷确认测试结构化答题，未作答时不能出现标准值。</summary>
public sealed class StructuredAnswerTests
{
    private static ExercisePayload Question(string type, string key) => new()
    {
        Id = type, TopicId = "t", Prompt = "请按要求作答", Type = type, Answer = JsonElement.Parse(key)
    };
    private static ExamSessionState Session(params ExercisePayload[] questions) =>
        new(new ExamInstancePayload
        {
            ExamId = "e", CourseId = "c", RemainingSeconds = 160,
            QuestionIds = questions.Select(e => e.Id).ToArray()
        }, questions.ToDictionary(e => e.Id));

    private static ExamSessionState Restore(ExamSessionState session)
    {
        var serializer = ContractsJsonContext.Default.ExamInstancePayload;
        var instance = JsonSerializer.Deserialize(JsonSerializer.Serialize(session.Instance, serializer), serializer)!;
        return new(instance, new Dictionary<string, ExercisePayload>());
    }

    private static ExamView View(ExamSessionState session) => new() { Palette = ThemePalette.WarmPaper, Session = session };

    [Fact]
    public void SelectUndoClearAndRestoreOrderWithoutFillingFromTheKey()
    {
        using var lang = AppStrings.PushScopedCulture("zh-Hans");
        var ex = Question(Types.Ordering, "[1,2,0]") with { Options = ["结束", "开场", "讲解"] };
        var exam = Session(ex);
        using (var ui = new InteractionWindow(1100, 1100))
        {
            ui.Mount(View(exam));
            Assert.False(ui.Has("开场 → 讲解 → 结束"));
            ui.Click("结束");
            ui.Click(AppStrings.Get("exercise.clear"));
            Assert.Empty(exam.Instance.DraftAnswers[ex.Id]);
            ui.Click("开场");
            ui.Click("结束");
            ui.Click(AppStrings.Get("exercise.order_undo"));
            Assert.Equal("1", exam.Instance.DraftAnswers[ex.Id]);
            Assert.False(exam.RequestSubmission());
        }
        var reopened = Restore(exam);
        using var window = new InteractionWindow(1100, 1100);
        window.Mount(View(reopened));
        Assert.True(window.Has("1 · 开场"));
        window.Click("讲解");
        window.Click("结束");
        Assert.Equal(0, reopened.UnansweredCount);
        Assert.True(reopened.RequestSubmission());
        Assert.Equal("correct", Assert.Single(reopened.Submit(new GradingEngine()).Items).Outcome);
    }

    [Fact]
    public void PairingSurvivesPunctuationPartialSubmissionAndQuestionSwitch()
    {
        using var lang = AppStrings.PushScopedCulture("zh-Hans");
        var ex = Question(Types.Matching, """{"颜色":"红色,深红:胭脂","数量":"两个"}""");
        var second = ex with { Id = "next" };
        var session = Session(ex, second);
        using var ui = new InteractionWindow(1100, 1100);
        ui.Mount(View(session));
        Assert.False(ui.Has("两个"));
        ui.Type(AppStrings.Format("exercise.pair", "颜色"), "红色");
        ui.TypeFocused(",深红:胭脂");
        Assert.Equal(2, session.UnansweredCount);
        ui.Click("2");
        ui.Type(AppStrings.Format("exercise.pair", "数量"), "三个");
        ui.Click("1");
        ui.Type(AppStrings.Format("exercise.pair", "数量"), "两个");
        Assert.Equal(1, session.UnansweredCount);
        var copy = Restore(session);
        var answer = copy.Instance.DraftAnswers[ex.Id];
        Assert.Equal("correct", new GradingEngine().Grade(ex, answer).Outcome);
        Assert.Equal("三个", Assert.Single(GradingEngine.ReadPairs(copy.Instance.DraftAnswers[second.Id])).Value);
    }

    [Fact]
    public void MathKeysWrapTheSelectionAndContinueInsideEmptyParentheses()
    {
        using var lang = AppStrings.PushScopedCulture("zh-Hans");
        var ex = Question(Types.Expression, "\"sqrt(x)+sin(x)\"") with { Variables = ["x"] };
        var session = Session(ex);
        using var ui = new InteractionWindow(1100, 1150);
        ui.Mount(View(session));
        ui.Type(ex.Prompt, "x+");
        ui.Click(AppStrings.Get("exercise.symbols"));
        var name = ui.Host.Root.Accessibility.FindByName(ex.Prompt).Single(n => n.Role == "textbox");
        var input = Assert.IsType<InputElement>(name.Element);
        input.SetSelectionRange(0, 1);
        var before = session.EditorRevision;
        ui.Click("sqrt()");
        Assert.Equal(before + 1, session.EditorRevision);
        Assert.Equal("sqrt(x)+", session.Instance.DraftAnswers[ex.Id]);
        input.SetSelectionRange(8, 8);
        ui.Click("sin()");
        ui.TypeFocused("x");
        Assert.Equal("sqrt(x)+sin(x)", session.Instance.DraftAnswers[ex.Id]);
        Assert.True(ui.Has(AppStrings.Get("exercise.valid_expression") + " (sqrt(x) + sin(x))"));
        Assert.Equal("correct", Assert.Single(session.Submit(new GradingEngine()).Items).Outcome);
    }

    [Fact]
    public void NumericSymbolsReplaceAnExistingSelectionAndPreviewWithoutGrading()
    {
        using var lang = AppStrings.PushScopedCulture("zh-Hans");
        var ex = Question(Types.Numeric, "0.75") with { Unit = "m" };
        var session = Session(ex);
        using var ui = new InteractionWindow(1100, 1150);
        ui.Mount(View(session));
        ui.Type(ex.Prompt, "3?4");
        ui.Click(AppStrings.Get("exercise.symbols"));
        var input = Assert.IsType<InputElement>(ui.Host.Root.Accessibility.FindByName(ex.Prompt).Single(n => n.Role == "textbox").Element);
        input.SetSelectionRange(1, 2);
        ui.Click("/");
        Assert.Equal("3/4", session.Instance.DraftAnswers[ex.Id]);
        input.SetSelectionRange(3, 3);
        ui.Click("m");
        Assert.True(ui.Has(AppStrings.Format("exercise.parsed_number", .75, "m")));
        Assert.Empty(session.Instance.Results);
        Assert.Equal("correct", Assert.Single(session.Submit(new GradingEngine()).Items).Outcome);
    }

    [Fact]
    public void CurveDragInterpolatesByRealXAndUndoPreservesTheFirstStroke()
    {
        using var lang = AppStrings.PushScopedCulture("zh-Hans");
        var ex = Question(Types.CurvePrediction, "[-2,-1,0,2]") with
        {
            PredictionSamplePoints = [0, .5, 1, 2], PredictionYRange = new(-2, 2), Tolerance = .001
        };
        var session = Session(ex);
        using var ui = new InteractionWindow(1100, 1250);
        ui.Mount(View(session));
        var canvas = ui.Bounds(AppStrings.Get("exercise.curve_canvas"));
        var start = new Point(canvas.X + 2, canvas.Y + canvas.Height - 2);
        var end = new Point(canvas.X + canvas.Width - 2, canvas.Y + 2);
        ui.Click(start);
        Assert.Equal(["-2", "", "", ""], GradingEngine.ReadSamples(ex, session.Instance.DraftAnswers[ex.Id]));
        Assert.False(session.HasAnswer(ex.Id));
        ui.Drag(start, end, canvas.Center);
        Assert.Equal("-2,-1,0,2", session.Instance.DraftAnswers[ex.Id]);
        Assert.True(session.HasAnswer(ex.Id));
        ui.Click(AppStrings.Get("exercise.stroke_undo"));
        Assert.Equal(["-2", "", "", ""], GradingEngine.ReadSamples(ex, session.Instance.DraftAnswers[ex.Id]));
        ui.Click(AppStrings.Get("exercise.clear"));
        Assert.Empty(session.Instance.DraftAnswers[ex.Id]);
        ui.Drag(end, start);
        Assert.Equal("-2,-1,0,2", session.Instance.DraftAnswers[ex.Id]);
        Assert.Equal("correct", Assert.Single(Restore(session).Submit(new GradingEngine()).Items).Outcome);
    }

    [Fact]
    public void PreciseCurveInputPreservesHolesAndDoesNotShiftLaterSamplesAfterRestore()
    {
        using var lang = AppStrings.PushScopedCulture("zh-Hans");
        var ex = Question(Types.CurvePrediction, "[1.2345,0,-6]");
        var session = Session(ex);
        using (var ui = new InteractionWindow(1100, 1250))
        {
            ui.Mount(View(session));
            ui.Type(AppStrings.Format("exercise.sample", "2"), "-6");
            ui.Type(AppStrings.Format("exercise.sample", "0"), "1.");
            ui.TypeFocused("2345");
            Assert.False(session.RequestSubmission());
        }
        var reopened = Restore(session);
        Assert.Equal(["1.2345", "", "-6"], GradingEngine.ReadSamples(ex, reopened.Instance.DraftAnswers[ex.Id]));
        using var second = new InteractionWindow(1100, 1250);
        second.Mount(View(reopened));
        second.Type(AppStrings.Format("exercise.sample", "1"), "0");
        Assert.Equal("1.2345,0,-6", reopened.Instance.DraftAnswers[ex.Id]);
        Assert.True(reopened.RequestSubmission());
        Assert.Equal("correct", Assert.Single(reopened.Submit(new GradingEngine()).Items).Outcome);
    }

    [Fact]
    public void DiagramClickFocusesTheSelectedRowAndStoresOriginalIdentifiers()
    {
        using var lang = AppStrings.PushScopedCulture("zh-Hans");
        var ex = Question(Types.DiagramLabeling, """{"heart":"心脏","brain":"脑"}""") with
        {
            Primitives = [new("circle", [-22, 0, 10], "heart", "心脏"), new("rect", [16, -6, 12, 12], "brain", "脑")],
            LabelTargets = [new("brain", "脑"), new("heart", "心脏")]
        };
        var session = Session(ex);
        using var ui = new InteractionWindow(1100, 1100);
        ui.Mount(View(session));
        Assert.False(ui.Has("脑"));
        Assert.False(ui.Has("heart"));
        var canvas = ui.Bounds(AppStrings.Get("exercise.label_canvas"));
        var offset = Math.Min(canvas.Width, canvas.Height) * .2f;
        ui.Click(new Point(canvas.Center.X - offset, canvas.Center.Y));
        ui.TypeFocused("心脏");
        Assert.Equal("心脏", GradingEngine.ReadPairs(session.Instance.DraftAnswers[ex.Id])["heart"]);
        Assert.Equal(1, session.UnansweredCount);
        ui.Click(new Point(canvas.Center.X + offset, canvas.Center.Y));
        ui.TypeFocused("脑");
        Assert.Equal(0, session.UnansweredCount);
        Assert.Equal("correct", Assert.Single(Restore(session).Submit(new GradingEngine()).Items).Outcome);
    }
}
