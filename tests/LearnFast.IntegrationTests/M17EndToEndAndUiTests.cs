using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Grading;
using LearnFast.Core.Scheduling;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class M17EndToEndAndUiTests
{
    private static readonly DateTimeOffset NowUtc = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void StudyPageEnforcesAskGateFilmScrubAndThemeAwareSvgSubsets()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var study = new StudyPageState(manifest, topics[0], topics[0].Lessons[0]);

        // Step 0 不含 ask，允许前进至 Step 1（包含 ask）。
        Assert.True(study.TryNextStep());
        Assert.True(study.CurrentStepHasBlockingAsk);
        Assert.False(study.TryNextStep()); // 未作答前必须阻塞

        var ask = study.CurrentBlocks.Single(b => b.Type == LearnFastDomainConstants.BlockTypes.Ask);
        study.AnswerAsk(ask, -1);
        Assert.True(study.CurrentStepHasBlockingAsk);
        study.AnswerAsk(ask, 1);
        Assert.True(study.ConceptState.NeedsReteach);
        Assert.Equal(ask.Diagnosis!["1"], study.AnswerFor(ask)?.Feedback);
        study.AnswerAsk(ask, 0);
        Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, study.AnswerFor(ask)?.Outcome);
        Assert.Equal(0, study.ConceptState.ConsecutiveFirstTryCorrect);
        Assert.False(study.CurrentStepHasBlockingAsk);
        Assert.True(study.TryNextStep()); // 进入含 formula + film 的 Step 2

        // 引用侧栏定位
        study.ActiveCitationId = "cit_ref";
        Assert.Contains("参考角", study.ActiveCitation?.Quote, StringComparison.Ordinal);

        // 8 FPS 动画整数帧跳转与正播求值一致
        var filmBlock = study.CurrentBlocks.First(b => b.Type == LearnFastDomainConstants.BlockTypes.Film);
        study.FilmGlobalFrame = 16;
        var scrubbed = study.EvaluateFilmFrame(filmBlock);
        study.FilmGlobalFrame = 0;
        for (var f = 0; f < 16; f++) study.FilmGlobalFrame++;
        var forwarded = study.EvaluateFilmFrame(filmBlock);
        Assert.Equal(scrubbed, forwarded);

        // 内置水彩对象与函数图随暖纸/松墨自动换色且通过 SVG 子集校验
        var warmSvg = BuiltinWatercolorObjects.RenderUnitCircleSvg("warm_paper");
        var pineSvg = BuiltinWatercolorObjects.RenderUnitCircleSvg("pine_ink");
        Assert.NotEqual(warmSvg, pineSvg);
        Assert.True(SvgProfileValidator.Validate(warmSvg).IsValid);
        Assert.True(SvgProfileValidator.Validate(pineSvg).IsValid);
        Assert.True(SvgProfileValidator.Validate(BuiltinWatercolorObjects.RenderFunctionPlotSvg("sin(x)", -3.14, 3.14, "warm_paper")).IsValid);
    }

    [Fact]
    public async Task ExerciseCardReviewUndoExamResumeAndSearchWorkEndToEnd()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-m17-e2e-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var (manifest, topics, seedSource, _) = BuiltinSampleCourseFactory.Create();
            var grading = new GradingEngine();

            // 1. 单题五态答题卡：FormatError 不扣尝试次数，Incorrect 暴露诊断与提示，Correct 通过
            var numEx = topics[0].Exercises[0]; // single choice 150° -> 0
            var card = new ExerciseCardState(numEx, grading);
            Assert.Equal(LearnFastDomainConstants.GradingOutcomes.FormatError, card.Submit("ZZ").Outcome);
            Assert.Equal(0, card.AttemptsUsed);
            Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Incorrect, card.Submit("1").Outcome);
            Assert.Equal(1, card.AttemptsUsed);
            Assert.NotNull(card.RevealNextHint());
            Assert.Equal(LearnFastDomainConstants.GradingOutcomes.Correct, card.Submit("A").Outcome);

            var exprCard = new ExerciseCardState(topics[1].Exercises[2], grading);
            exprCard.InputText = "sin(x)^2 + cos(x)^2";
            using (AppStrings.PushScopedCulture("zh-Hans"))
                Assert.Contains("有效", exprCard.GetLiveParsePreview(), StringComparison.Ordinal);

            // 2. FSRS 复习会话：评分 + Z 撤销精确回滚 + 自由复习
            var allCards = topics.SelectMany(t => t.Cards).ToDictionary(c => c.Id, StringComparer.Ordinal);
            var snap = new ReviewsSnapshotPayload
            {
                Cards = allCards.Keys.ToDictionary(id => id, id => new FsrsCardStatePayload { CardId = id, DueUtc = NowUtc }, StringComparer.Ordinal)
            };
            var review = new ReviewSessionState(allCards, snap, new Fsrs6Scheduler());
            review.LoadDailyQueue(NowUtc, "2026-12-25");
            Assert.Equal(2, review.RemainingCount);
            review.Flip();
            Assert.True(review.ShowingBack);
            var beforeFirst = review.CurrentState!;
            Assert.NotNull(review.RateCurrent(4, NowUtc));
            Assert.Equal(1, review.RemainingCount);
            Assert.True(review.CanUndo);
            var undoLog = review.UndoLast(NowUtc.AddSeconds(2));
            Assert.True(undoLog?.IsUndo);
            Assert.Equal(2, review.RemainingCount);
            Assert.Equal(beforeFirst, review.CurrentState);
            review.StartFreeReview(1);
            Assert.Equal(1, review.RemainingCount);

            // 3. 模拟考：排除 disputed、保存草稿与剩余秒数后恢复、报告与练薄弱点
            var pool = topics.SelectMany(t => t.Exercises).Append(new ExercisePayload
            {
                Id = "bad-disputed", Type = "true_false", TopicId = "t01", Prompt = "有分歧题",
                Review = new ExerciseReviewPayload { Status = "disputed" }
            }).ToList();
            var exam = ExamSessionState.CreateFromTemplate("ex-1", manifest.Id, manifest.ExamTemplates[0], pool, seed: 7);
            Assert.DoesNotContain("bad-disputed", exam.Instance.QuestionIds);
            exam.SetDraftAnswer("e01", "A");
            exam.TickSeconds(120);
            await repo.SaveExamAsync(manifest.Id, exam.Instance, TestContext.Current.CancellationToken);

            var reloaded = await repo.LoadExamAsync(manifest.Id, "ex-1", TestContext.Current.CancellationToken);
            Assert.NotNull(reloaded);
            Assert.Equal(exam.Instance.RemainingSeconds, reloaded.RemainingSeconds);
            Assert.Equal("A", reloaded.DraftAnswers["e01"]);

            var resumed = new ExamSessionState(reloaded, exam.Exercises);
            var report = resumed.Submit(grading);
            Assert.True(report.TotalScore >= 1.0);
            Assert.NotEmpty(resumed.GetWrongExercises());
            Assert.NotEmpty(resumed.GetWeakestTopicExercises());

            // 4. 今日计划 + 全局搜索（index.sqlite 纯词法基线）
            var plan = new DailyPlanScheduler(new BetaMasteryCalculator()).BuildPlan(
                [new CoursePlanInput(manifest, new ProgressPayload(), snap)],
                NowUtc,
                "2026-12-25",
                budgetMinutes: 30);
            Assert.True(plan.PlannedMinutes <= 30);
            Assert.NotEmpty(plan.Items);

            var retrieval = new HybridRetrievalService(repo, new DisabledEmbeddingClient(), new EmbeddingRequestOptions(), new RerankService(new RerankConfigPayload { Mode = "disabled" }));
            await repo.SaveSourceAsync(manifest.Id, seedSource, TestContext.Current.CancellationToken);
            await retrieval.RebuildCourseIndexAsync(manifest.Id, [seedSource], cancellationToken: TestContext.Current.CancellationToken);
            var hits = await retrieval.SearchAsync(manifest.Id, "参考角", topK: 3, cancellationToken: TestContext.Current.CancellationToken);
            Assert.NotEmpty(hits);
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(MainPage.TabStudy, "warm_paper")]
    [InlineData(MainPage.TabStudy, "pine_ink")]
    [InlineData(MainPage.TabReview, "warm_paper")]
    [InlineData(MainPage.TabExam, "pine_ink")]
    [InlineData(MainPage.TabToday, "warm_paper")]
    [InlineData(MainPage.TabSearch, "pine_ink")]
    public void HeadlessRendersAllM17ViewsAcrossBothThemes(string tab, string themeMode)
    {
        using var culture = LearnFast.App.UI.Localization.AppStrings.PushScopedCulture("zh-Hans");
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast M1.7", Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var fonts = new AwAUI.Text.FontCollection();
        var font = new[] { Environment.GetEnvironmentVariable("LEARNFAST_TEST_FONT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), "msyh.ttc"),
            "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc" }.FirstOrDefault(File.Exists);
        if (font != null) fonts.RegisterFile(font);
        AwAUI.Text.TextEngine engine = font == null ? new TestTextEngine()
            : new AwAUI.Text.DefaultTextEngine(fonts, defaultFontFamilies: fonts.FamilyNames);
        var host = new UIHost(window, backend, engine, platform.Dispatcher, platform.HeadlessSettings, options);

        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var study = new StudyPageState(manifest, topics[0], topics[0].Lessons[0]);
        var allCards = topics.SelectMany(t => t.Cards).ToDictionary(c => c.Id, StringComparer.Ordinal);
        var snap = new ReviewsSnapshotPayload
        {
            Cards = allCards.Keys.ToDictionary(id => id, id => new FsrsCardStatePayload { CardId = id, DueUtc = NowUtc }, StringComparer.Ordinal)
        };
        var review = new ReviewSessionState(allCards, snap, new Fsrs6Scheduler());
        review.LoadDailyQueue(NowUtc, "2026-12-25");

        var exam = ExamSessionState.CreateFromTemplate("ex-ui", manifest.Id, manifest.ExamTemplates[0], topics.SelectMany(t => t.Exercises).ToList());
        var plan = new DailyPlanScheduler(new BetaMasteryCalculator()).BuildPlan([new CoursePlanInput(manifest, new ProgressPayload(), snap)], NowUtc, "2026-12-25");
        var hits = new[] { new RetrievalHit("c1", "s1", "p0001", new SourceLocatorPayload { Kind = "page", Page = 1 }, "第一章", "参考角是锐角", 0.9, false, false) };

        host.Mount(new MainPage
        {
            SoftwareMode = true,
            InitialLanguage = "zh-Hans",
            InitialTab = tab,
            InitialThemeMode = themeMode,
            StudyState = study,
            ReviewState = review,
            ExamState = exam,
            TodayPlan = plan,
            SearchHits = hits
        });
        host.RunFrame();

        var snapshot = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snapshot);
        Assert.Equal(1024, snapshot.Width);
        Assert.Equal(680, snapshot.Height);
        VisualEvidence.Capture(snapshot, $"{tab}-{themeMode}");

        var px = snapshot.GetPixel(1000, 650);
        if (themeMode == "pine_ink")
        {
            Assert.True(px.R < 0.35f && px.G < 0.35f);
        }
        else
        {
            Assert.True(px.R > 0.75f && px.G > 0.70f);
        }
    }

    private sealed class DisabledEmbeddingClient : IEmbeddingClient
    {
        public bool IsAvailable(EmbeddingRequestOptions options) => false;
        public Task<EmbeddingBatchResult?> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingRequestOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmbeddingBatchResult?>(null);
    }
}
