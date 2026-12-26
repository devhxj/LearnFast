using System.Collections.Immutable;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;

namespace LearnFast.Core.Scheduling;

/// <summary>
/// FSRS-6 间隔重复调度器（纯函数，显式传入 <c>utcNow</c>）。
/// </summary>
/// <remarks>
/// 使用 FSRS-6 21 参数模型（含可训练幂律衰减指数 <c>w[20]</c> 与同日复习稳定度 <c>w[17..19]</c>）。
/// 默认参数对应 <c>open-spaced-repetition</c> 公开 FSRS-6 默认权重；
/// 当前单元测试校验了不变量与单调性，后续待导入官方 FSRS-6 测试向量 JSON 做逐位对拍。
/// </remarks>
public sealed class Fsrs6Scheduler : IFsrsScheduler
{
    public const double DefaultDesiredRetention = 0.9;
    public const int MaxIntervalDays = 36_500;
    private static readonly int[] LearningStepsMinutes = [1, 10];
    private static readonly int[] RelearningStepsMinutes = [10];

    // FSRS-6 默认 21 参数向量 w[0..20]（不可变数组，防外部误改全局静态权重）
    public static readonly ImmutableArray<double> DefaultWeights =
    [
        0.212, 1.2931, 2.3065, 8.2956,
        6.4133, 0.8334, 3.0194, 0.001,
        1.8722, 0.1666, 0.796, 1.4835,
        0.0614, 0.2629, 1.6483, 0.6014,
        1.8729, 0.5425, 0.0912, 0.0658,
        0.1542
    ];

    private readonly double[] _w;
    private readonly double _desiredRetention;
    private readonly double _decay;
    private readonly double _factor;

    public Fsrs6Scheduler(double[]? weights = null, double desiredRetention = DefaultDesiredRetention)
    {
        if (!double.IsFinite(desiredRetention) || desiredRetention is <= 0.7 or >= 0.99)
        {
            throw new ArgumentOutOfRangeException(nameof(desiredRetention), "目标保留率须为有限数且在 (0.7, 0.99) 内。");
        }

        if (weights is null)
        {
            _w = [.. DefaultWeights];
        }
        else
        {
            if (weights.Length != 21)
            {
                throw new ArgumentException("FSRS-6 需要精确 21 个权重参数。", nameof(weights));
            }

            foreach (var v in weights)
            {
                if (!double.IsFinite(v))
                {
                    throw new ArgumentException("FSRS-6 权重参数必须全部为有限数值。", nameof(weights));
                }
            }

            if (weights[20] <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(weights), "FSRS-6 衰减指数 w[20] 必须大于 0。");
            }

            _w = (double[])weights.Clone();
        }

        _desiredRetention = desiredRetention;
        _decay = -_w[20];
        _factor = Math.Pow(0.9, 1.0 / _decay) - 1.0;
    }

    public double Retrievability(FsrsCardStatePayload card, DateTimeOffset utcNow)
    {
        if (card.State == "new" || card.LastReviewUtc is null || card.Stability <= 0)
        {
            return 0.0;
        }

        var elapsedDays = Math.Max(0.0, (utcNow - card.LastReviewUtc.Value).TotalDays);
        return Math.Pow(1.0 + _factor * elapsedDays / card.Stability, _decay);
    }

    public (FsrsCardStatePayload Next, ReviewLogEntryPayload Log) Review(
        FsrsCardStatePayload card,
        int rating,
        DateTimeOffset utcNow,
        string entryId)
    {
        ArgumentNullException.ThrowIfNull(card);
        if (rating is < 1 or > 4)
        {
            throw new ArgumentOutOfRangeException(nameof(rating), "FSRS 评分必须为 1(重来)、2(困难)、3(良好) 或 4(容易)。");
        }

        var before = card;
        FsrsCardStatePayload next;

        if (card.State == "new")
        {
            var s0 = InitStability(rating);
            var d0 = InitDifficulty(rating);
            next = rating switch
            {
                1 => card with { State = "learning", Step = 0, Stability = s0, Difficulty = d0, DueUtc = utcNow.AddMinutes(LearningStepsMinutes[0]), LastReviewUtc = utcNow, Reps = card.Reps + 1 },
                2 => card with { State = "learning", Step = 0, Stability = s0, Difficulty = d0, DueUtc = utcNow.AddMinutes((LearningStepsMinutes[0] + LearningStepsMinutes[1]) / 2.0), LastReviewUtc = utcNow, Reps = card.Reps + 1 },
                3 => card with { State = "learning", Step = 1, Stability = s0, Difficulty = d0, DueUtc = utcNow.AddMinutes(LearningStepsMinutes[1]), LastReviewUtc = utcNow, Reps = card.Reps + 1 },
                _ => Graduate(card, s0, d0, utcNow)
            };
        }
        else if (card.State is "learning" or "relearning")
        {
            var steps = card.State == "learning" ? LearningStepsMinutes : RelearningStepsMinutes;
            var elapsedDays = card.LastReviewUtc is { } last ? Math.Max(0.0, (utcNow - last).TotalDays) : 0.0;
            var d = NextDifficulty(card.Difficulty, rating);
            var safeS = Math.Max(0.01, card.Stability);
            var s = elapsedDays < 1.0
                ? SameDayStability(safeS, rating)
                : rating == 1
                    ? NextForgetStability(d, safeS, Retrievability(card, utcNow))
                    : NextRecallStability(d, safeS, Retrievability(card, utcNow), rating);

            if (rating == 1)
            {
                next = card with { Step = 0, Stability = s, Difficulty = d, DueUtc = utcNow.AddMinutes(steps[0]), LastReviewUtc = utcNow, Reps = card.Reps + 1 };
            }
            else if (rating == 2)
            {
                var idx = Math.Clamp(card.Step, 0, steps.Length - 1);
                next = card with { Stability = s, Difficulty = d, DueUtc = utcNow.AddMinutes(steps[idx] * 1.5), LastReviewUtc = utcNow, Reps = card.Reps + 1 };
            }
            else if (rating == 3 && card.Step + 1 < steps.Length)
            {
                var nextStep = card.Step + 1;
                next = card with { Step = nextStep, Stability = s, Difficulty = d, DueUtc = utcNow.AddMinutes(steps[nextStep]), LastReviewUtc = utcNow, Reps = card.Reps + 1 };
            }
            else
            {
                next = Graduate(card, s, d, utcNow);
            }
        }
        else
        {
            // review 状态：按距上次复习天数区分同日与跨日公式。
            var elapsedDays = card.LastReviewUtc is { } last ? Math.Max(0.0, (utcNow - last).TotalDays) : 0.0;
            var d = NextDifficulty(card.Difficulty, rating);
            var s = elapsedDays < 1.0
                ? SameDayStability(Math.Max(0.01, card.Stability), rating)
                : rating == 1
                    ? NextForgetStability(d, Math.Max(0.01, card.Stability), Retrievability(card, utcNow))
                    : NextRecallStability(d, Math.Max(0.01, card.Stability), Retrievability(card, utcNow), rating);

            if (rating == 1)
            {
                next = card with
                {
                    State = "relearning",
                    Step = 0,
                    Stability = s,
                    Difficulty = d,
                    DueUtc = utcNow.AddMinutes(RelearningStepsMinutes[0]),
                    LastReviewUtc = utcNow,
                    Reps = card.Reps + 1,
                    Lapses = card.Lapses + 1
                };
            }
            else
            {
                var intervalDays = NextIntervalDays(s);
                next = card with
                {
                    State = "review",
                    Step = 0,
                    Stability = s,
                    Difficulty = d,
                    DueUtc = utcNow.AddDays(intervalDays),
                    LastReviewUtc = utcNow,
                    Reps = card.Reps + 1
                };
            }
        }

        var log = new ReviewLogEntryPayload
        {
            EntryId = entryId,
            CardId = card.CardId,
            Rating = rating,
            ReviewedAtUtc = utcNow,
            Before = before,
            After = next
        };

        return (next, log);
    }

    /// <summary>单步撤销：返回恢复到评分前的卡片快照及撤销日志条目。</summary>
    public static (FsrsCardStatePayload Restored, ReviewLogEntryPayload UndoLog) Undo(
        ReviewLogEntryPayload lastEntry,
        DateTimeOffset utcNow,
        string undoEntryId)
    {
        ArgumentNullException.ThrowIfNull(lastEntry);
        var undoLog = new ReviewLogEntryPayload
        {
            EntryId = undoEntryId,
            CardId = lastEntry.CardId,
            Rating = lastEntry.Rating,
            ReviewedAtUtc = utcNow,
            Before = lastEntry.After,
            After = lastEntry.Before,
            IsUndo = true
        };
        return (lastEntry.Before, undoLog);
    }

    /// <summary>构建当日复习队列：到期复习卡与分钟级学习步优先，新卡受每日上限控制。</summary>
    public IReadOnlyList<FsrsCardStatePayload> BuildDailyQueue(
        ReviewsSnapshotPayload snapshot,
        DateTimeOffset utcNow,
        string localDate,
        int dailyNewLimit = 20)
    {
        var alreadyNew = string.Equals(snapshot.LastNewCardLocalDate, localDate, StringComparison.Ordinal)
            ? snapshot.NewCardsStudiedToday
            : 0;
        var remainingNew = Math.Max(0, dailyNewLimit - alreadyNew);
        var learningCutoff = utcNow.AddMinutes(20);

        var dueLearning = new List<FsrsCardStatePayload>();
        var dueReview = new List<(FsrsCardStatePayload Card, double Retrievability)>();
        var newCards = remainingNew > 0 ? new List<FsrsCardStatePayload>() : null;

        // 单遍分区避免对 Cards.Values 的三次完整扫描，并预计算每张到期卡的 Retrievability 避免排序中重复幂运算。
        foreach (var card in snapshot.Cards.Values)
        {
            if (card.State is "learning" or "relearning")
            {
                if (card.DueUtc <= learningCutoff)
                {
                    dueLearning.Add(card);
                }
            }
            else if (card.State == "review")
            {
                if (card.DueUtc <= utcNow)
                {
                    dueReview.Add((card, Retrievability(card, utcNow)));
                }
            }
            else if (newCards is not null && card.State == "new")
            {
                newCards.Add(card);
            }
        }

        dueLearning.Sort(static (a, b) => a.DueUtc.CompareTo(b.DueUtc));
        dueReview.Sort(static (a, b) =>
        {
            var cmp = a.Retrievability.CompareTo(b.Retrievability);
            return cmp != 0 ? cmp : a.Card.DueUtc.CompareTo(b.Card.DueUtc);
        });

        var takeNew = 0;
        if (newCards is { Count: > 0 })
        {
            newCards.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.CardId, b.CardId));
            takeNew = Math.Min(remainingNew, newCards.Count);
        }

        var result = new List<FsrsCardStatePayload>(dueLearning.Count + dueReview.Count + takeNew);
        result.AddRange(dueLearning);
        for (var i = 0; i < dueReview.Count; i++)
        {
            result.Add(dueReview[i].Card);
        }

        for (var i = 0; i < takeNew; i++)
        {
            result.Add(newCards![i]);
        }

        return result;
    }

    public int NextIntervalDays(double stability)
    {
        var raw = stability / _factor * (Math.Pow(_desiredRetention, 1.0 / _decay) - 1.0);
        if (!double.IsFinite(raw) || raw <= 1.0)
        {
            return 1;
        }

        return (int)Math.Clamp(Math.Round(raw), 1.0, MaxIntervalDays);
    }

    private FsrsCardStatePayload Graduate(FsrsCardStatePayload card, double s, double d, DateTimeOffset utcNow)
    {
        var intervalDays = NextIntervalDays(s);
        return card with
        {
            State = "review",
            Step = 0,
            Stability = s,
            Difficulty = d,
            DueUtc = utcNow.AddDays(intervalDays),
            LastReviewUtc = utcNow,
            Reps = card.Reps + 1
        };
    }

    private double InitStability(int rating) => Math.Max(0.1, _w[rating - 1]);

    private double InitDifficulty(int rating) =>
        Math.Clamp(_w[4] - Math.Exp(_w[5] * (rating - 1)) + 1.0, 1.0, 10.0);

    private double NextDifficulty(double d, int rating)
    {
        var delta = -_w[6] * (rating - 3);
        var damped = d + delta * ((10.0 - d) / 9.0);
        var meanReverted = _w[7] * InitDifficulty(4) + (1.0 - _w[7]) * damped;
        return Math.Clamp(meanReverted, 1.0, 10.0);
    }

    private double SameDayStability(double s, int rating)
    {
        var mult = Math.Exp(_w[17] * (rating - 3 + _w[18])) * Math.Pow(s, -_w[19]);
        if (rating >= 3)
        {
            mult = Math.Max(1.0, mult);
        }

        return Math.Max(0.01, s * mult);
    }

    private double NextRecallStability(double d, double s, double r, int rating)
    {
        var hardPenalty = rating == 2 ? _w[15] : 1.0;
        var easyBonus = rating == 4 ? _w[16] : 1.0;
        var growth = Math.Exp(_w[8])
            * (11.0 - d)
            * Math.Pow(s, -_w[9])
            * (Math.Exp(_w[10] * (1.0 - r)) - 1.0)
            * hardPenalty
            * easyBonus;
        return Math.Max(0.01, s * (1.0 + growth));
    }

    private double NextForgetStability(double d, double s, double r)
    {
        var post = _w[11]
            * Math.Pow(d, -_w[12])
            * (Math.Pow(s + 1.0, _w[13]) - 1.0)
            * Math.Exp(_w[14] * (1.0 - r));
        // FSRS-6 遗忘上限约束：s_f 不得超过 s / exp(w[17] * w[18])，避免遗忘后立即同日 Good 反而推高稳定度。
        var sMinCap = s / Math.Exp(_w[17] * _w[18]);
        var upperBound = Math.Max(0.01, Math.Min(s, sMinCap));
        return Math.Clamp(post, 0.01, upperBound);
    }
}
