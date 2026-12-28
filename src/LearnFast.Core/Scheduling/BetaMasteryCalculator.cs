using System.Collections.Immutable;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;

namespace LearnFast.Core.Scheduling;

/// <summary>
/// 带遗忘衰减的 Beta 分布掌握度模型（纯函数，显式传入时钟）。
/// </summary>
/// <remarks>
/// 每个主题从 <c>Beta(1, 1)</c> 先验起步；旧证据按半衰期衰减回先验。
/// 模拟考权重大于普通练习，闪卡评分权重更小且计数封顶，避免只刷卡造成掌握度虚高。
/// </remarks>
public sealed class BetaMasteryCalculator : IMasteryCalculator
{
    public const double DefaultHalfLifeDays = 21.0;
    public const int MaxFlashcardEvidenceCount = 6;
    private static readonly double[] LogGammaCoeffs =
    [
        676.5203681218851, -1259.1392167224028, 771.32342877765313,
        -176.61502916214059, 12.507343278686905, -0.13857109526572012,
        9.9843695780195716e-6, 1.5056327351493116e-7
    ];
    private readonly double _halfLifeDays;

    public BetaMasteryCalculator(double halfLifeDays = DefaultHalfLifeDays)
    {
        if (!double.IsFinite(halfLifeDays) || halfLifeDays <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(halfLifeDays));
        }

        _halfLifeDays = halfLifeDays;
    }

    public TopicMasteryPayload RecordAttempt(
        TopicMasteryPayload current,
        double score,
        int difficulty,
        bool usedHint,
        string contextKind,
        DateTimeOffset utcNow)
    {
        var decayed = ApplyDecay(current, utcNow);
        var clampedScore = double.IsFinite(score) ? Math.Clamp(score, 0.0, 1.0) : 0.0;
        var diffFactor = 0.7 + Math.Clamp(difficulty, 1, 5) * 0.15;
        var hintFactor = usedHint ? 0.5 : 1.0;

        double contextWeight;
        var flashcardCount = decayed.FlashcardEvidenceCount;

        if (string.Equals(contextKind, "flashcard", StringComparison.OrdinalIgnoreCase))
        {
            if (flashcardCount >= MaxFlashcardEvidenceCount)
            {
                // 闪卡单独能贡献的证据已封顶，必须通过练习或模拟考继续提升掌握度。
                return decayed;
            }

            contextWeight = 0.35;
            flashcardCount++;
        }
        else
        {
            if (string.Equals(contextKind, "exam", StringComparison.OrdinalIgnoreCase))
            {
                contextWeight = 1.8;
            }
            else if (string.Equals(contextKind, "practice", StringComparison.OrdinalIgnoreCase))
            {
                contextWeight = 1.0;
            }
            else if (string.Equals(contextKind, "ask", StringComparison.OrdinalIgnoreCase))
            {
                contextWeight = 0.25;
            }
            else
            {
                contextWeight = 0.8;
            }
        }

        var weight = contextWeight * diffFactor * hintFactor;
        return new TopicMasteryPayload
        {
            Alpha = decayed.Alpha + clampedScore * weight,
            Beta = decayed.Beta + (1.0 - clampedScore) * weight,
            LastDecayUtc = utcNow,
            FlashcardEvidenceCount = flashcardCount
        };
    }

    /// <summary>闪卡按 FSRS 的回忆成功定义计分。没有题库难度时取中等，沿用闪卡低权重与封顶规则。</summary>
    public TopicMasteryPayload RecordReview(TopicMasteryPayload? previous, ReviewLogEntryPayload review) =>
        RecordAttempt(previous ?? new(), review.Rating > 1 ? 1 : 0, 3, false, "flashcard", review.ReviewedAtUtc);

    /// <summary>只移除这次复习的增量，保留之后练习或考试的证据。没有中间操作时精确恢复原值（含未学习状态）。</summary>
    public TopicMasteryPayload? UndoReview(TopicMasteryPayload current, TopicMasteryPayload? before, TopicMasteryPayload after)
    {
        if (current == after) return before;
        if (current.LastDecayUtc is not { } time || after.LastDecayUtc is not { } reviewed) return current;
        // 两个快照必须先衰减到同一时刻再相减，避免将撤销之后的练习证据一起删除。
        var baseline = ApplyDecay(ApplyDecay(before ?? new(), reviewed), time);
        var withRating = ApplyDecay(after, time);
        return current with
        {
            Alpha = Math.Max(1.0, current.Alpha - (withRating.Alpha - baseline.Alpha)),
            Beta = Math.Max(1.0, current.Beta - (withRating.Beta - baseline.Beta)),
            FlashcardEvidenceCount = Math.Max(0, current.FlashcardEvidenceCount -
                (withRating.FlashcardEvidenceCount - baseline.FlashcardEvidenceCount))
        };
    }

    public MasterySummary Summarize(TopicMasteryPayload state, DateTimeOffset utcNow)
    {
        var decayed = ApplyDecay(state, utcNow);
        var alpha = double.IsFinite(decayed.Alpha) && decayed.Alpha > 0 ? decayed.Alpha : 1.0;
        var beta = double.IsFinite(decayed.Beta) && decayed.Beta > 0 ? decayed.Beta : 1.0;
        var total = alpha + beta;
        var mean = total <= 0 ? 0.5 : alpha / total;
        var lower = BetaQuantile(0.10, alpha, beta);
        var upper = BetaQuantile(0.90, alpha, beta);
        var evidence = Math.Max(0.0, total - 2.0);

        var level = evidence < 0.2
            ? "unseen"
            : mean switch
            {
                < 0.40 => "learning",
                < 0.65 => "practicing",
                < 0.82 => "solid",
                _ => "mastered"
            };

        return new MasterySummary(mean, lower, upper, level);
    }

    public PredictedScoreSummary PredictCourseScore(
        IReadOnlyList<TopicSummaryPayload> topics,
        IReadOnlyDictionary<string, TopicMasteryPayload> masteryByTopic,
        DateTimeOffset utcNow)
    {
        if (topics.Count == 0)
        {
            return new PredictedScoreSummary(0, 0, 0, 0, []);
        }

        var totalWeight = 0;
        double expectedSum = 0, lowerSum = 0, upperSum = 0, attemptedWeight = 0;
        var weakCandidates = new List<(string Id, double Gap)>(topics.Count);

        for (var i = 0; i < topics.Count; i++)
        {
            var topic = topics[i];
            var w = Math.Max(1, topic.Weight);
            totalWeight += w;
            var state = masteryByTopic.TryGetValue(topic.Id, out var s) ? s : new TopicMasteryPayload();
            var summary = Summarize(state, utcNow);

            expectedSum += w * summary.Mean;
            lowerSum += w * summary.Lower80;
            upperSum += w * summary.Upper80;
            if (summary.Level != "unseen")
            {
                attemptedWeight += w;
            }

            weakCandidates.Add((topic.Id, w * (1.0 - summary.Mean)));
        }

        weakCandidates.Sort(static (a, b) => b.Gap.CompareTo(a.Gap));
        var weakCount = Math.Min(5, weakCandidates.Count);
        var weakest = new List<string>(weakCount);
        for (var i = 0; i < weakCount; i++)
        {
            weakest.Add(weakCandidates[i].Id);
        }

        return new PredictedScoreSummary(
            expectedSum / totalWeight,
            lowerSum / totalWeight,
            upperSum / totalWeight,
            attemptedWeight / totalWeight,
            weakest);
    }

    private TopicMasteryPayload ApplyDecay(TopicMasteryPayload state, DateTimeOffset utcNow)
    {
        if (state.LastDecayUtc is null)
        {
            return state with { LastDecayUtc = utcNow };
        }

        var elapsedDays = Math.Max(0.0, (utcNow - state.LastDecayUtc.Value).TotalDays);
        if (elapsedDays <= 1e-6)
        {
            return state;
        }

        var factor = Math.Pow(0.5, elapsedDays / _halfLifeDays);
        return state with
        {
            Alpha = 1.0 + Math.Max(0.0, state.Alpha - 1.0) * factor,
            Beta = 1.0 + Math.Max(0.0, state.Beta - 1.0) * factor,
            LastDecayUtc = utcNow
        };
    }

    /// <summary>纯托管二分求正则化不完全 Beta 函数分位数（误差 &lt; 1e-5，提前提升 LogBeta 消除 40 次重复 Lanczos 计算）。</summary>
    private static double BetaQuantile(double p, double a, double b)
    {
        // Uniform(0,1) = Beta(1,1) 先验具有精确闭式分位数，无需做 40 次连分式二分。
        if (Math.Abs(a - 1.0) < 1e-12 && Math.Abs(b - 1.0) < 1e-12)
        {
            return p;
        }

        var logBeta = LogGamma(a) + LogGamma(b) - LogGamma(a + b);
        var split = (a + 1.0) / (a + b + 2.0);
        var lo = 0.0;
        var hi = 1.0;
        for (var i = 0; i < 40; i++)
        {
            var mid = 0.5 * (lo + hi);
            if (RegularizedIncompleteBeta(mid, a, b, logBeta, split) < p)
            {
                lo = mid;
            }
            else
            {
                hi = mid;
            }
        }

        return 0.5 * (lo + hi);
    }

    private static double RegularizedIncompleteBeta(double x, double a, double b, double logBeta, double split)
    {
        if (x <= 0.0) return 0.0;
        if (x >= 1.0) return 1.0;

        var bt = Math.Exp(-logBeta + a * Math.Log(x) + b * Math.Log(1.0 - x));
        return x < split
            ? bt * BetaContinuedFraction(a, b, x) / a
            : 1.0 - bt * BetaContinuedFraction(b, a, 1.0 - x) / b;
    }

    private static double BetaContinuedFraction(double a, double b, double x)
    {
        const double eps = 1e-10;
        const double fpMin = 1e-30;
        var qab = a + b;
        var qap = a + 1.0;
        var qam = a - 1.0;
        var c = 1.0;
        var d = 1.0 - qab * x / qap;
        if (Math.Abs(d) < fpMin) d = fpMin;
        d = 1.0 / d;
        var h = d;

        for (var m = 1; m <= 100; m++)
        {
            var m2 = 2 * m;
            var aa = m * (b - m) * x / ((qam + m2) * (a + m2));
            d = 1.0 + aa * d;
            if (Math.Abs(d) < fpMin) d = fpMin;
            c = 1.0 + aa / c;
            if (Math.Abs(c) < fpMin) c = fpMin;
            d = 1.0 / d;
            h *= d * c;

            aa = -(a + m) * (qab + m) * x / ((a + m2) * (qap + m2));
            d = 1.0 + aa * d;
            if (Math.Abs(d) < fpMin) d = fpMin;
            c = 1.0 + aa / c;
            if (Math.Abs(c) < fpMin) c = fpMin;
            d = 1.0 / d;
            var del = d * c;
            h *= del;
            if (Math.Abs(del - 1.0) < eps) break;
        }

        return h;
    }

    private static double LogGamma(double z)
    {
        if (z < 0.5)
        {
            return Math.Log(Math.PI / Math.Sin(Math.PI * z)) - LogGamma(1.0 - z);
        }

        z -= 1.0;
        var x = 0.99999999999980993;
        for (var i = 0; i < LogGammaCoeffs.Length; i++)
        {
            x += LogGammaCoeffs[i] / (z + i + 1);
        }

        var t = z + LogGammaCoeffs.Length - 0.5;
        return 0.5 * Math.Log(2.0 * Math.PI) + (z + 0.5) * Math.Log(t) - t + Math.Log(x);
    }
}

/// <summary>错题重现纯逻辑调度器（单一事实来源：固定间隔 1、3、7、16、35 天，五阶段答对后移出）。</summary>
public static class MistakeBookScheduler
{
    public static readonly ImmutableArray<int> IntervalsDays = [1, 3, 7, 16, 35];

    public static MistakeEntryPayload? ApplyAttempt(
        MistakeEntryPayload? existing,
        string exerciseId,
        string topicId,
        bool isCorrect,
        DateTimeOffset utcNow)
    {
        if (!isCorrect)
        {
            var wrongCount = (existing?.WrongCount ?? 0) + 1;
            return new MistakeEntryPayload
            {
                ExerciseId = exerciseId,
                TopicId = topicId,
                StageIndex = 0,
                WrongCount = wrongCount,
                NextDueUtc = utcNow.AddDays(IntervalsDays[0])
            };
        }

        if (existing is null)
        {
            return null;
        }

        var nextStage = existing.StageIndex + 1;
        if (nextStage >= IntervalsDays.Length)
        {
            return null; // 连续走完五阶段后移出错题本。
        }

        return existing with
        {
            StageIndex = nextStage,
            NextDueUtc = utcNow.AddDays(IntervalsDays[nextStage])
        };
    }
}

/// <summary>分步引导学习下概念掌握追踪器（两次独立首答正确才算掌握）。</summary>
public static class ConceptMasteryTracker
{
    public static ConceptStatePayload RecordCheck(
        ConceptStatePayload current,
        string exerciseId,
        bool isFirstTryIndependentCorrect)
    {
        // 重做同一道题不能成为第二次独立验证，也不能把首答错误改写成首答正确。
        if (current.UsedExerciseIds.Contains(exerciseId, StringComparer.Ordinal)) return current;
        IReadOnlyList<string> used = [.. current.UsedExerciseIds, exerciseId];

        if (isFirstTryIndependentCorrect)
        {
            return current with
            {
                ConsecutiveFirstTryCorrect = Math.Min(2, current.ConsecutiveFirstTryCorrect + 1),
                PassedUnchecked = false,
                NeedsReteach = false,
                UsedExerciseIds = used
            };
        }

        return current with
        {
            ConsecutiveFirstTryCorrect = 0,
            PassedUnchecked = false,
            NeedsReteach = true,
            UsedExerciseIds = used
        };
    }

    public static bool IsMastered(ConceptStatePayload state) =>
        state.ConsecutiveFirstTryCorrect >= 2 && !state.NeedsReteach;

    /// <summary>跳过检查只记录通读，不能替代两次独立验证，已掌握的概念也不因再次浏览而降级。</summary>
    public static ConceptStatePayload Skip(ConceptStatePayload state) => IsMastered(state)
        ? state : state with { PassedUnchecked = true, NeedsReteach = false };
}
