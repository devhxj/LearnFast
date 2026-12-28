using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Scheduling;
using Xunit;

namespace LearnFast.Tests;

public sealed class Fsrs6AndSchedulingTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Fsrs6SatisfiesPowerLawRetentionSameDayAndUndoInvariants()
    {
        var scheduler = new Fsrs6Scheduler();
        var fresh = new FsrsCardStatePayload { CardId = "k1", DueUtc = BaseUtc };

        var (afterAgain, _) = scheduler.Review(fresh, 1, BaseUtc, "l1");
        var (afterHard, _) = scheduler.Review(fresh, 2, BaseUtc, "l2");
        var (afterGood, logGood) = scheduler.Review(fresh, 3, BaseUtc, "l3");
        var (afterEasy, logEasy) = scheduler.Review(fresh, 4, BaseUtc, "l4");

        // 四档初始稳定度严格递增
        Assert.True(afterAgain.Stability < afterHard.Stability);
        Assert.True(afterHard.Stability < afterGood.Stability);
        Assert.True(afterGood.Stability < afterEasy.Stability);

        // 幂律遗忘曲线在 elapsedDays == Stability 时保留率精确等于目标 0.90
        var rAtS = scheduler.Retrievability(afterEasy, BaseUtc.AddDays(afterEasy.Stability));
        Assert.InRange(rAtS, 0.899, 0.901);

        // 同日步与跨日复习
        var (graduated, _) = scheduler.Review(afterGood, 3, BaseUtc.AddMinutes(10), "l5");
        Assert.Equal("review", graduated.State);
        Assert.True(graduated.DueUtc > BaseUtc.AddMinutes(10));

        // 跨日再评 Good 后稳定度增长，评 Again 转 relearning 并增加 lapses
        var futureUtc = graduated.DueUtc;
        var (recalled, _) = scheduler.Review(graduated, 3, futureUtc, "l6");
        Assert.True(recalled.Stability > graduated.Stability);

        var (lapsed, _) = scheduler.Review(graduated, 1, futureUtc, "l7");
        Assert.Equal("relearning", lapsed.State);
        Assert.Equal(graduated.Lapses + 1, lapsed.Lapses);

        // 单步撤销精确还原评分前快照
        var (restored, undoLog) = Fsrs6Scheduler.Undo(logEasy, BaseUtc.AddSeconds(5), "undo-1");
        Assert.Equal(fresh, restored);
        Assert.True(undoLog.IsUndo);
        Assert.NotNull(logGood);
    }

    [Fact]
    public void BetaMasteryDecaysCapsFlashcardsAndComputesCredibleInterval()
    {
        var calc = new BetaMasteryCalculator(halfLifeDays: 21.0);
        var state = new TopicMasteryPayload();

        // 连续 20 次闪卡评分，仅前 6 次计入证据（防只刷卡虚高）。
        for (var i = 0; i < 20; i++)
        {
            state = calc.RecordAttempt(state, 1.0, difficulty: 3, usedHint: false, "flashcard", BaseUtc);
        }

        Assert.Equal(BetaMasteryCalculator.MaxFlashcardEvidenceCount, state.FlashcardEvidenceCount);
        var afterFlashcards = calc.Summarize(state, BaseUtc);
        Assert.True(afterFlashcards.Lower80 < afterFlashcards.Mean);
        Assert.True(afterFlashcards.Mean < afterFlashcards.Upper80);
        Assert.True(afterFlashcards.Mean < 0.85);

        // 遗忘衰减：经过 3 个半衰期后向 Beta(1,1) 的 0.5 均值回落。
        var afterDecay = calc.Summarize(state, BaseUtc.AddDays(63));
        Assert.True(afterDecay.Mean < afterFlashcards.Mean);
        Assert.True(afterDecay.Mean > 0.5);

        // 模拟考权重大于普通练习。
        var examState = calc.RecordAttempt(new TopicMasteryPayload(), 1.0, 3, false, "exam", BaseUtc);
        var practiceState = calc.RecordAttempt(new TopicMasteryPayload(), 1.0, 3, false, "practice", BaseUtc);
        Assert.True(examState.Alpha > practiceState.Alpha);
    }

    [Fact]
    public void MistakeBookAndConceptTrackerFollowSpecifiedStages()
    {
        var m = MistakeBookScheduler.ApplyAttempt(null, "e1", "t1", isCorrect: false, BaseUtc);
        Assert.NotNull(m);
        Assert.Equal(0, m.StageIndex);
        Assert.Equal(BaseUtc.AddDays(1), m.NextDueUtc);

        int[] expectedDays = [3, 7, 16, 35];
        foreach (var d in expectedDays)
        {
            m = MistakeBookScheduler.ApplyAttempt(m, "e1", "t1", isCorrect: true, BaseUtc);
            Assert.NotNull(m);
            Assert.Equal(BaseUtc.AddDays(d), m.NextDueUtc);
        }

        // 第 5 次答对后移出错题本
        m = MistakeBookScheduler.ApplyAttempt(m, "e1", "t1", isCorrect: true, BaseUtc);
        Assert.Null(m);

        // 分步概念：两次独立首答正确才算掌握，答错清零并标需再讲
        var c = new ConceptStatePayload();
        c = ConceptMasteryTracker.RecordCheck(c, "e1", isFirstTryIndependentCorrect: true);
        Assert.False(ConceptMasteryTracker.IsMastered(c));
        c = ConceptMasteryTracker.RecordCheck(c, "e2", isFirstTryIndependentCorrect: false);
        Assert.True(c.NeedsReteach);
        Assert.Equal(0, c.ConsecutiveFirstTryCorrect);
        c = ConceptMasteryTracker.RecordCheck(c, "e3", isFirstTryIndependentCorrect: true);
        c = ConceptMasteryTracker.RecordCheck(c, "e4", isFirstTryIndependentCorrect: true);
        Assert.True(ConceptMasteryTracker.IsMastered(c));
    }

    [Fact]
    public void TodayCountsActualTimeAcrossCoursesAndWeightsAccuracyByAttempts()
    {
        const string today = "2026-12-25";
        var scheduler = new DailyPlanScheduler(new BetaMasteryCalculator());
        var a = new CoursePlanInput(new() { Id = "a", Title = "A" }, new()
        {
            DailyStudySeconds = new() { [today] = 300, ["2026-12-23"] = 60 },
            CorrectAttempts = 1, TotalAttempts = 1
        }, new());
        var b = new CoursePlanInput(new() { Id = "b", Title = "B" }, new()
        {
            DailyStudySeconds = new() { [today] = 120, ["2026-12-24"] = 90, ["2026-12-21"] = 60 },
            CorrectAttempts = 2, TotalAttempts = 9
        }, new());
        var plan = scheduler.BuildPlan([a, b], BaseUtc, today, 45);
        Assert.Equal(0, plan.PlannedMinutes);
        Assert.Equal(new LibraryStudySummary(420, 3, 0.3), plan.Study);
        Assert.Equal(new LibraryStudySummary(0, 3, 0.3), scheduler.BuildPlan([a, b], BaseUtc.AddDays(1), "2026-12-26").Study);
        Assert.Equal(new LibraryStudySummary(0, 0, null), scheduler.BuildPlan([], BaseUtc, today).Study);
    }

    [Fact]
    public void DailyPlanRespectsBudgetCapsExamStagesAndAdaptiveSelector()
    {
        var calc = new BetaMasteryCalculator();
        var scheduler = new DailyPlanScheduler(calc);

        var manifestCold = new CourseManifestPayload
        {
            Id = "c1", Title = "微积分", ExamDate = "2027-01-20",
            Topics = [new TopicSummaryPayload { Id = "t1", Title = "极限", Weight = 5, EstimatedMinutes = 30, Status = LearnFastDomainConstants.TopicStatuses.Ready, File = "topics/t1.json" }]
        };

        var hugeDueReviews = new ReviewsSnapshotPayload();
        for (var i = 0; i < 100; i++)
        {
            hugeDueReviews.Cards[$"k{i}"] = new FsrsCardStatePayload { CardId = $"k{i}", State = "review", Stability = 2, DueUtc = BaseUtc.AddHours(-1), LastReviewUtc = BaseUtc.AddDays(-2) };
        }

        var hugeMistakes = new ProgressPayload();
        for (var i = 0; i < 30; i++)
        {
            hugeMistakes.MistakeBook[$"e{i}"] = new MistakeEntryPayload { ExerciseId = $"e{i}", TopicId = "t1", NextDueUtc = BaseUtc.AddHours(-1) };
        }

        var plan = scheduler.BuildPlan([new CoursePlanInput(manifestCold, hugeMistakes, hugeDueReviews)], BaseUtc, "2026-12-25", budgetMinutes: 50);
        Assert.True(plan.PlannedMinutes <= 50);
        Assert.True(plan.Items.First(x => x.Kind == "review").EstimatedMinutes <= 20); // 40%
        Assert.True(plan.Items.First(x => x.Kind == "mistakes").EstimatedMinutes <= 15); // 30%
        Assert.Contains(plan.Items, x => x.Reason == "cold_start_diagnostic");

        // 考前 2 天聚焦公式表，不安排新重课。
        var cramManifest = manifestCold with { ExamDate = "2026-12-27" };
        var cramProgress = new ProgressPayload
        {
            TopicMastery = new() { ["t1"] = new TopicMasteryPayload { Alpha = 4, Beta = 2, LastDecayUtc = BaseUtc } }
        };
        var cramPlan = scheduler.BuildPlan([new CoursePlanInput(cramManifest, cramProgress, new ReviewsSnapshotPayload())], BaseUtc, "2026-12-25", budgetMinutes: 40);
        Assert.Contains(cramPlan.Items, x => x.Reason == "final_cram");
        Assert.DoesNotContain(cramPlan.Items, x => x.Kind == "lesson");

        // 75% 阶梯选题：避开近期题且排除 disputed 题。
        ExercisePayload[] pool =
        [
            new() { Id = "d1", Type = "true_false", TopicId = "t1", Difficulty = 1, Prompt = "p1" },
            new() { Id = "d3", Type = "true_false", TopicId = "t1", Difficulty = 3, Prompt = "p3" },
            new() { Id = "d4", Type = "true_false", TopicId = "t1", Difficulty = 4, Prompt = "p4" },
            new() { Id = "bad", Type = "true_false", TopicId = "t1", Difficulty = 3, Prompt = "bad", Review = new ExerciseReviewPayload { Status = "disputed" } }
        ];
        var next = AdaptiveExerciseSelector.SelectNext(pool, estimatedMastery: 0.5, recentExerciseIds: new HashSet<string> { "d3" }, lastWasCorrect: true);
        Assert.Equal("d4", next?.Id);
    }
}
