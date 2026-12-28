using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Export;
using LearnFast.Core.Scheduling;
using Xunit;

namespace LearnFast.Tests;

/// <summary>
/// 对拍 open-spaced-repetition FSRS-6 公开规范默认权重与闭式方程，并验证封闭转义 HTML 试卷导出安全约束。
/// </summary>
public sealed class Fsrs6OfficialParityTests
{
    private static readonly DateTimeOffset BaseUtc = new(2026, 12, 25, 8, 0, 0, TimeSpan.Zero);

    /// <summary>独立数值基准取自 py-fsrs 的 test_review_card 和 test_memo_state，不用被测实现生成期望值。</summary>
    [Theory]
    [InlineData("review_when_due")]
    [InlineData("review_at_offsets")]
    public void UpstreamSequencesMatchWithFuzzingDisabled(string scenario)
    {
        using var stream = typeof(Fsrs6OfficialParityTests).Assembly.GetManifestResourceStream("fsrs6.json")!;
        using var doc = JsonDocument.Parse(stream);
        var test = doc.RootElement.GetProperty(scenario);
        var now = doc.RootElement.GetProperty("start_utc").GetDateTimeOffset();
        var card = new FsrsCardStatePayload { CardId = "a", DueUtc = now };
        var scheduler = new Fsrs6Scheduler();
        var offsets = test.TryGetProperty("elapsed_days", out var days);
        var intervals = new List<int>();
        foreach (var rating in test.GetProperty("ratings").EnumerateArray())
        {
            now = offsets ? now.AddDays(days[intervals.Count].GetInt32()) : card.DueUtc;
            (card, _) = scheduler.Review(card, rating.GetInt32(), now, $"r{intervals.Count}");
            intervals.Add((card.DueUtc - now).Days);
        }
        if (!offsets)
            Assert.Equal(test.GetProperty("interval_days").EnumerateArray().Select(n => n.GetInt32()), intervals);
        else
        {
            var tolerance = test.GetProperty("absolute_tolerance").GetDouble();
            Assert.Equal(test.GetProperty("final_stability").GetDouble(), card.Stability, tolerance);
            Assert.Equal(test.GetProperty("final_difficulty").GetDouble(), card.Difficulty, tolerance);
        }
    }

    // open-spaced-repetition FSRS-6 公开默认 21 参数（逐位核对）
    private static readonly double[] SpecWeights =
    [
        0.212, 1.2931, 2.3065, 8.2956,
        6.4133, 0.8334, 3.0194, 0.001,
        1.8722, 0.1666, 0.796, 1.4835,
        0.0614, 0.2629, 1.6483, 0.6014,
        1.8729, 0.5425, 0.0912, 0.0658,
        0.1542
    ];

    [Fact]
    public void DefaultWeights_MatchPublishedFsrs6SpecDigitForDigit()
    {
        Assert.Equal(21, Fsrs6Scheduler.DefaultWeights.Length);
        for (var i = 0; i < SpecWeights.Length; i++)
        {
            Assert.Equal(SpecWeights[i], Fsrs6Scheduler.DefaultWeights[i], precision: 12);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void InitialState_MatchesFsrs6InitStabilityAndDifficultyEquations(int rating)
    {
        var w = SpecWeights;
        var scheduler = new Fsrs6Scheduler(w);
        var fresh = new FsrsCardStatePayload { CardId = "k0", DueUtc = BaseUtc };

        var (next, _) = scheduler.Review(fresh, rating, BaseUtc, $"init-{rating}");
        var expectedS = Math.Max(0.001, w[rating - 1]);
        var expectedD = Math.Clamp(w[4] - Math.Exp(w[5] * (rating - 1)) + 1.0, 1.0, 10.0);

        Assert.Equal(expectedS, next.Stability, precision: 10);
        Assert.Equal(expectedD, next.Difficulty, precision: 10);
    }

    [Fact]
    public void ForgettingCurveAndInterval_MatchPowerLawDecayFormula()
    {
        var w = SpecWeights;
        var decay = -w[20];
        var factor = Math.Pow(0.9, 1.0 / decay) - 1.0;
        var scheduler90 = new Fsrs6Scheduler(w, desiredRetention: 0.9);
        var scheduler85 = new Fsrs6Scheduler(w, desiredRetention: 0.85);

        const double stability = 12.5;
        var card = new FsrsCardStatePayload
        {
            CardId = "k1",
            State = "review",
            Stability = stability,
            Difficulty = 5.0,
            LastReviewUtc = BaseUtc,
            DueUtc = BaseUtc.AddDays(stability)
        };

        foreach (var elapsed in new[] { 0.0, 1.0, stability, 2.5 * stability })
        {
            var expectedR = Math.Pow(1.0 + factor * elapsed / stability, decay);
            Assert.Equal(expectedR, scheduler90.Retrievability(card, BaseUtc.AddDays(elapsed)), precision: 10);
        }

        var expectedI90 = Math.Max(1, (int)Math.Round(stability / factor * (Math.Pow(0.9, 1.0 / decay) - 1.0)));
        var expectedI85 = Math.Max(1, (int)Math.Round(stability / factor * (Math.Pow(0.85, 1.0 / decay) - 1.0)));
        Assert.Equal(expectedI90, scheduler90.NextIntervalDays(stability));
        Assert.Equal(expectedI85, scheduler85.NextIntervalDays(stability));
        Assert.True(scheduler85.NextIntervalDays(stability) > scheduler90.NextIntervalDays(stability));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void SameDayAndCrossDayTransitions_MatchFsrs6ClosedFormEquations(int rating)
    {
        var w = SpecWeights;
        var scheduler = new Fsrs6Scheduler(w);
        var d0 = w[4] - Math.Exp(w[5] * (4 - 1)) + 1.0;
        var card = new FsrsCardStatePayload
        {
            CardId = "k2",
            State = "review",
            Stability = 10.0,
            Difficulty = 5.5,
            LastReviewUtc = BaseUtc,
            DueUtc = BaseUtc.AddDays(10)
        };

        var expectedDelta = -w[6] * (rating - 3);
        var expectedDamped = card.Difficulty + expectedDelta * ((10.0 - card.Difficulty) / 9.0);
        var expectedD = Math.Clamp(w[7] * d0 + (1.0 - w[7]) * expectedDamped, 1.0, 10.0);

        // 同日复习（间隔 2 小时 < 1 天）
        var (sameDayNext, _) = scheduler.Review(card, rating, BaseUtc.AddHours(2), $"sd-{rating}");
        var mult = Math.Exp(w[17] * (rating - 3 + w[18])) * Math.Pow(card.Stability, -w[19]);
        if (rating >= 2)
        {
            mult = Math.Max(1.0, mult);
        }

        var expectedSameDayS = Math.Max(0.001, card.Stability * mult);
        Assert.Equal(expectedSameDayS, sameDayNext.Stability, precision: 10);
        Assert.Equal(expectedD, sameDayNext.Difficulty, precision: 10);
        if (rating >= 2)
        {
            Assert.True(sameDayNext.Stability >= card.Stability);
        }

        // 跨日复习（间隔 10 天）
        var crossTime = BaseUtc.AddDays(10);
        var r = scheduler.Retrievability(card, crossTime);
        var (crossNext, _) = scheduler.Review(card, rating, crossTime, $"cd-{rating}");
        var forgetCap = Math.Max(0.001, Math.Min(card.Stability, card.Stability / Math.Exp(w[17] * w[18])));
        var expectedCrossS = rating == 1
            ? Math.Clamp(w[11] * Math.Pow(card.Difficulty, -w[12]) * (Math.Pow(card.Stability + 1.0, w[13]) - 1.0) * Math.Exp(w[14] * (1.0 - r)), 0.001, forgetCap)
            : Math.Max(0.001, card.Stability * (1.0 + Math.Exp(w[8]) * (11.0 - card.Difficulty) * Math.Pow(card.Stability, -w[9]) * (Math.Exp(w[10] * (1.0 - r)) - 1.0) * (rating == 2 ? w[15] : 1.0) * (rating == 4 ? w[16] : 1.0)));

        Assert.Equal(expectedCrossS, crossNext.Stability, precision: 10);
        Assert.Equal(expectedD, crossNext.Difficulty, precision: 10);
    }

    [Fact]
    public void NextForgetStability_EnforcesFsrs6PostLapseCeilingPreventingSameDayInflation()
    {
        var w = SpecWeights;
        var scheduler = new Fsrs6Scheduler(w);
        // 极低难度 + 刚跨日高保留率场景：原始遗忘公式若不截断至 s / exp(w[17] * w[18])，紧接一次同日 Good 会推高至原稳定度之上。
        var card = new FsrsCardStatePayload
        {
            CardId = "cap-1",
            State = "review",
            Stability = 1.0,
            Difficulty = 1.0,
            LastReviewUtc = BaseUtc,
            DueUtc = BaseUtc.AddDays(1)
        };

        var lapseTime = BaseUtc.AddDays(1.01);
        var (afterLapse, _) = scheduler.Review(card, rating: 1, lapseTime, "cap-lapse");
        var maxExpected = card.Stability / Math.Exp(w[17] * w[18]);
        Assert.True(afterLapse.Stability <= maxExpected + 1e-10, $"遗忘后稳定度 {afterLapse.Stability} 超出 FSRS-6 上限 {maxExpected}");

        // 遗忘后 10 分钟内再评 Good（同日复习），稳定度仍不应超过遗忘前的原始稳定度。
        var (afterSameDayGood, _) = scheduler.Review(afterLapse, rating: 3, lapseTime.AddMinutes(10), "cap-sd-good");
        Assert.True(afterSameDayGood.Stability <= card.Stability + 1e-6);
    }

    [Fact]
    public void ExportPrintableExamHtml_EscapesUntrustedMarkupAndTogglesAnswerKey()
    {
        using var ansDoc = JsonDocument.Parse("0");
        var manifest = new CourseManifestPayload
        {
            Id = "c-xss",
            Title = "Calc <script>alert(1)</script>",
            Language = "ja"
        };
        var ex = new ExercisePayload
        {
            Id = "e1",
            Type = LearnFastDomainConstants.ExerciseTypes.SingleChoice,
            TopicId = "t01",
            Prompt = "Compute <img src=x onerror=alert(2)>?",
            Options = ["<b>1</b>", "2"],
            Answer = ansDoc.RootElement.Clone(),
            Solution = "Because <script>bad()</script>."
        };
        var exam = new ExamInstancePayload { ExamId = "ex-1", CourseId = "c-xss", Seed = 42, QuestionIds = ["e1"], Status = LearnFastDomainConstants.ExamStatuses.Submitted };
        var map = new Dictionary<string, ExercisePayload> { ["e1"] = ex };

        var noKey = CourseExporter.ExportPrintableExamHtml(manifest, exam, map, includeAnswerKey: false);
        var withKey = CourseExporter.ExportPrintableExamHtml(manifest, exam, map, includeAnswerKey: true);

        Assert.Contains("<html lang=\"ja\">", withKey, StringComparison.Ordinal);
        Assert.Contains("@media print", withKey, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", withKey, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("<img ", withKey, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("http://", withKey, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("https://", withKey, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", withKey, StringComparison.Ordinal);
        Assert.Contains("&lt;img src=x onerror=alert(2)&gt;", withKey, StringComparison.Ordinal);
        Assert.DoesNotContain("Answer Key", noKey, StringComparison.Ordinal);
        Assert.Contains("Answer Key", withKey, StringComparison.Ordinal);
    }

    [Fact]
    public void MultiStepReviewSequence_FollowsFsrs6StateMachineAndRecurrence()
    {
        var w = SpecWeights;
        var scheduler = new Fsrs6Scheduler(w);
        var card = new FsrsCardStatePayload { CardId = "seq-1", DueUtc = BaseUtc };

        // 1) New -> Good (learning step 1, +10m)
        var (s1, _) = scheduler.Review(card, 3, BaseUtc, "m1");
        Assert.Equal("learning", s1.State);
        Assert.Equal(w[2], s1.Stability, precision: 10);
        Assert.Equal(BaseUtc.AddMinutes(10), s1.DueUtc);

        // 2) Learning -> Good (graduate to review)
        var t2 = BaseUtc.AddMinutes(10);
        var (s2, _) = scheduler.Review(s1, 3, t2, "m2");
        Assert.Equal("review", s2.State);
        Assert.True(s2.Stability >= s1.Stability);
        Assert.True(s2.DueUtc > t2);

        // 3) Review (due) -> Good (stability strictly increases)
        var t3 = s2.DueUtc;
        var (s3, _) = scheduler.Review(s2, 3, t3, "m3");
        Assert.Equal("review", s3.State);
        Assert.True(s3.Stability > s2.Stability);
        Assert.Equal(3, s3.Reps);
        Assert.Equal(0, s3.Lapses);

        // 4) Review (due) -> Again (relearning, lapses increments, stability drops but stays positive)
        var t4 = s3.DueUtc;
        var (s4, _) = scheduler.Review(s3, 1, t4, "m4");
        Assert.Equal("relearning", s4.State);
        Assert.Equal(1, s4.Lapses);
        Assert.InRange(s4.Stability, 0.001, s3.Stability);

        // 5) Relearning -> Easy (graduates back to review)
        var t5 = t4.AddMinutes(10);
        var (s5, _) = scheduler.Review(s4, 4, t5, "m5");
        Assert.Equal("review", s5.State);
        Assert.Equal(5, s5.Reps);
    }
}
