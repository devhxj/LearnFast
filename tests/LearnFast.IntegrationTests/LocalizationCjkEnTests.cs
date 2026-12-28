using System.Text.Json;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Grading;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Grading;
using Xunit;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.IntegrationTests;

public sealed class LocalizationCjkEnTests
{
    [Theory]
    [InlineData("zh-Hans", "生成课程", "课程生成进度", "继续生成课程")]
    [InlineData("en", "Generate course", "Course generation progress", "Resume")]
    public void CourseGenerationUsesConsistentActionsInANarrowWindow(string locale, string action, string title, string resume)
    {
        using var scope = AppStrings.PushScopedCulture(locale);
        Assert.Equal(action, AppStrings.Get("outline.start_cook"));
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(420, 840) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var panel = new CookPanelState();
        panel.Finish(LearnFastDomainConstants.RunEndReasons.Paused);
        var resumed = 0;
        host.Mount(new CookMonitorView
        {
            Palette = ThemePalette.WarmPaper, PanelState = panel, OnResume = () => resumed++,
            Layout = LearnFast.Core.Layout.AdaptiveLayoutProfile.Resolve(LearnFast.Core.Layout.ViewportMetrics.DesktopDefault
                with { WidthDp = 420, HeightDp = 840 })
        });
        Frame();
        Assert.NotNull(host.Root.Accessibility.FindFirstByName(title));
        var target = host.Root.Accessibility.FindFirstByName(resume);
        Assert.NotNull(target);
        var rect = target.Element.GetBoundingClientRect();
        Assert.InRange(rect.X, 0, 420 - rect.Width);
        Assert.InRange(rect.Y, 0, 840 - rect.Height);
        var point = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1,
            point, PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(20)));
        window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1,
            point, PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(40)));
        Frame();
        Assert.Equal(1, resumed);

        void Frame()
        {
            platform.RunFrame();
            host.RunFrame();
            platform.RunFrame();
            host.RunFrame();
        }
    }

    [Theory]
    [InlineData("en", "Correct.")]
    [InlineData("zh-Hans", "回答正确。")]
    [InlineData("ja", "正解です。")]
    [InlineData("ko", "정답입니다.")]
    public void GradeFeedbackUsesScreenLanguageAndPreservesCourseAndModelText(string locale, string correct)
    {
        using var scope = AppStrings.PushScopedCulture(locale);
        var engine = new GradingEngine();
        using var answer = JsonDocument.Parse("30");
        var numeric = new ExercisePayload { Id = "n", TopicId = "t", Type = Types.Numeric, Prompt = "x?", Answer = answer.RootElement };
        var card = new ExerciseCardState(numeric, engine);
        Assert.Equal(correct, DiagnosticLocalizer.FormatGrade(card.Submit("30")));
        Assert.Contains("kg", DiagnosticLocalizer.FormatGrade(engine.Grade(numeric with { Unit = "kg" }, "30")));
        Assert.Contains("kg", DiagnosticLocalizer.FormatGrade(engine.Grade(numeric with { Unit = "kg" }, "30 km")));

        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var study = new StudyPageState(manifest, topics[0], topics[0].Lessons[0]);
        Assert.True(study.TryNextStep());
        var ask = Assert.Single(study.CurrentBlocks, b => b.Type == LearnFastDomainConstants.BlockTypes.Ask);
        study.AnswerAsk(ask, 1);
        Assert.Equal(ask.Diagnosis!["1"], DiagnosticLocalizer.FormatGrade(study.AnswerFor(ask)!));
        study.AnswerAsk(ask, 0);
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "Grades", Size = new Size(1280, 1000) };
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(platform.CreateWindow(options), backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        host.Mount(new StudyView { State = study, Palette = ThemePalette.WarmPaper, PracticeCards = [card] });
        host.RunFrame();
        Assert.Equal(2, host.Root.Accessibility.FindByName(correct).Count);
        card.InputText = "30";
        Assert.NotNull(card.LastResult);
        card.InputText = "31";
        Assert.Null(card.LastResult);
        Assert.Equal(1, card.AttemptsUsed);
        Assert.Contains("31", card.GetLiveParsePreview());

        using var multiAnswer = JsonDocument.Parse("[0,1]");
        var multi = numeric with { Type = Types.MultiChoice, Options = ["A", "B", "C"], Answer = multiAnswer.RootElement };
        Assert.Equal(AppStrings.Format("diag.wrong_choice_set", 2, 1), DiagnosticLocalizer.FormatGrade(engine.Grade(multi, "2")));
        const string courseFeedback = "课程原文 {2} / diag.correct";
        Assert.Equal(courseFeedback, DiagnosticLocalizer.FormatGrade(engine.Grade(multi with { Diagnosis = new() { ["2"] = courseFeedback } }, "2")));
        using var key = JsonDocument.Parse("[0,1,2]");
        var order = multi with { Type = Types.Ordering, Answer = key.RootElement };
        Assert.Equal(AppStrings.Format("diag.partial_order", 1, 3), DiagnosticLocalizer.FormatGrade(engine.Grade(order, "1,0,2")));
        var open = numeric with { Type = Types.OpenEnded, RubricCriteria = [new("r", "Reasoning", 4)] };
        var self = OpenEndedGradingService.CreateSelfGraded(open, new Dictionary<string, double> { ["r"] = 3 });
        Assert.Equal(AppStrings.Format("diag.self_points", 3.0, 4.0), DiagnosticLocalizer.FormatGrade(GradingEngine.FromRubric(self)));
        var feedback = new OpenEndedGradePayload(0.75, true, true, false, [0.5, 0.75, 1], courseFeedback) { JudgeFeedback = "{Judge}" };
        var displayed = DiagnosticLocalizer.FormatGrade(GradingEngine.FromRubric(feedback));
        Assert.Contains(courseFeedback, displayed);
        Assert.Contains("{Judge}", displayed);
    }

    [Fact]
    public void AllFourCjkEnCatalogsHaveExactKeyParityAndNoEmptyValues()
    {
        var zh = AppStrings.GetCatalogSnapshot(LearnFastDomainConstants.UiLocales.ZhHans);
        var ja = AppStrings.GetCatalogSnapshot(LearnFastDomainConstants.UiLocales.Ja);
        var ko = AppStrings.GetCatalogSnapshot(LearnFastDomainConstants.UiLocales.Ko);
        var en = AppStrings.GetCatalogSnapshot(LearnFastDomainConstants.UiLocales.En);

        Assert.NotEmpty(zh);
        Assert.Equal(4, AppStrings.SupportedLanguages.Count);

        foreach (var (code, catalog) in new[] { ("ja", ja), ("ko", ko), ("en", en) })
        {
            var missing = zh.Keys.Except(catalog.Keys, StringComparer.Ordinal).ToList();
            var extra = catalog.Keys.Except(zh.Keys, StringComparer.Ordinal).ToList();
            Assert.True(missing.Count == 0, $"{code} 缺少文案键：{string.Join(", ", missing)}");
            Assert.True(extra.Count == 0, $"{code} 多余文案键：{string.Join(", ", extra)}");
            Assert.All(catalog, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"{code} 键 {kv.Key} 不能为空"));
        }

        Assert.All(zh, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"zh-Hans 键 {kv.Key} 不能为空"));
    }

    [Fact]
    public void ResolveSupportedCultureAndTranslationsMapRegionalTagsAccurately()
    {
        Assert.Equal("zh-Hans", AppStrings.ResolveSupportedCulture("zh-CN"));
        Assert.Equal("zh-Hans", AppStrings.ResolveSupportedCulture("zh-SG"));
        Assert.Equal("ja", AppStrings.ResolveSupportedCulture("ja-JP"));
        Assert.Equal("ko", AppStrings.ResolveSupportedCulture("ko-KR"));
        Assert.Equal("en", AppStrings.ResolveSupportedCulture("en-GB"));
        Assert.Equal("en", AppStrings.ResolveSupportedCulture("fr-FR"));

        Assert.Equal("学得快", AppStrings.GetForCulture("app.title", "zh-Hans"));
        Assert.Equal("LearnFast", AppStrings.GetForCulture("app.title", "en"));
        Assert.Equal("設定", AppStrings.GetForCulture("nav.settings", "ja"));
        Assert.Equal("설정", AppStrings.GetForCulture("nav.settings", "ko"));
        Assert.Equal("Settings", AppStrings.GetForCulture("nav.settings", "en"));
        Assert.Equal("오늘", AppStrings.GetForCulture("nav.today", "ko"));
        Assert.Equal("Today", AppStrings.GetForCulture("nav.today", "en"));
    }

    [Fact]
    public void UiThemePayload_RoundTripsLanguageAndDefaultsLegacyFilesToSystem()
    {
        var payload = new UiThemePayload { Mode = "pine_ink", Language = LearnFastDomainConstants.UiLocales.Ja };
        var json = JsonSerializer.Serialize(payload, ContractsJsonContext.Default.UiThemePayload);
        Assert.Contains("\"language\":\"ja\"", json, StringComparison.Ordinal);

        var loaded = JsonSerializer.Deserialize(json, ContractsJsonContext.Default.UiThemePayload);
        Assert.Equal("ja", loaded!.Language);

        // 旧版本 ui-theme.json 未包含 language 字段时默认回退 system，不破坏既有用户配置。
        var legacy = JsonSerializer.Deserialize("""{"schema_version":1,"mode":"warm_paper"}""", ContractsJsonContext.Default.UiThemePayload);
        Assert.Equal(LearnFastDomainConstants.UiLocales.System, legacy!.Language);
    }

    [Theory]
    [InlineData("zh-Hans", MainPage.TabSettings, "warm_paper")]
    [InlineData("ja", MainPage.TabSettings, "pine_ink")]
    [InlineData("ko", MainPage.TabToday, "warm_paper")]
    [InlineData("en", MainPage.TabSettings, "pine_ink")]
    public void HeadlessRendersMainPageInAllFourCjkEnLocales(string locale, string tab, string themeMode)
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast i18n", Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        host.Mount(new MainPage
        {
            SoftwareMode = true,
            InitialTab = tab,
            InitialThemeMode = themeMode,
            InitialLanguage = locale
        });
        host.RunFrame();

        var snapshot = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snapshot);
        Assert.Equal(1024, snapshot.Width);
        Assert.Equal(680, snapshot.Height);
        var px = snapshot.GetPixel(1000, 650);
        Assert.True(themeMode == "pine_ink" ? px.R < 0.35f && px.G < 0.35f : px.R > 0.75f && px.G > 0.70f);
    }

    [Fact]
    public void DiagnosticLocalizer_MapsKnownCodesAcrossAllFourLocalesAndFallsBackGracefully()
    {
        string[] locales = ["zh-Hans", "ja", "ko", "en"];
        string[] codes =
        [
            "anti_bot_or_auth_wall", "invalid_url", "non_https_scheme", "embedded_credentials",
            "ssrf_private_or_loopback", "cross_origin_blocked", "mutating_http_method",
            "auth_challenge_path", "mutating_lms_action", "read_only_allowed",
            "tts_disabled", "empty_text", "missing_local_tts_model",
            "online_tts_not_configured", "unsupported_tts_provider",
            "asr_disabled", "missing_asr_model", "missing_asr_runtime",
            "online_stream_unsupported", "online_asr_not_configured", "local_transcribe_pending",
            "format_error", "empty_input", "invalid_number", "invalid_expression",
            "domain_error", "wrong_unit", "missing_unit", "near_miss",
            "form_not_factored", "requires_rubric_grader", "invalid_rubric",
            "out_of_tolerance", "not_equivalent"
        ];

        foreach (var code in codes)
        {
            var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var locale in locales)
            {
                var localized = DiagnosticLocalizer.FormatForCulture(code, locale);
                Assert.False(string.IsNullOrWhiteSpace(localized));
                Assert.NotEqual($"diag.{code}", localized);
                Assert.NotEqual(code, localized);
                values.Add(localized);
            }

            // 四种语言应对同一诊断码给出各自本地化表述。
            Assert.Equal(4, values.Count);
        }

        Assert.Equal("fallback text", DiagnosticLocalizer.FormatForCulture("unregistered_code", "en", "fallback text"));
        Assert.Equal("unregistered_code", DiagnosticLocalizer.FormatForCulture("unregistered_code", "en"));
        Assert.Equal("Unknown", DiagnosticLocalizer.FormatForCulture(null, "en"));
    }
}
