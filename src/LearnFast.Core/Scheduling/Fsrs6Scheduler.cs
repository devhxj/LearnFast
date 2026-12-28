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
/// 测试夹具 fsrs6.json 独立核对 py-fsrs 的无随机扰动间隔与记忆状态序列。
/// </remarks>
public sealed class Fsrs6Scheduler : IFsrsScheduler
{
    public const double DefaultDesiredRetention = 0.9;
    public const double MinimumStability = 0.001;
    public const int MaxIntervalDays = 36_500;
    public const int DefaultDailyNewLimit = 20;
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

    /// <summary>连续时间的保留率估算用于卡片排序。评分和参数拟合按两次复习间完整的 24 小时数计算。</summary>
    public double Retrievability(FsrsCardStatePayload card, DateTimeOffset utcNow) =>
        card.State == "new" || card.LastReviewUtc is null || card.Stability <= 0 ? 0 :
        Retention(Math.Max(0.0, (utcNow - card.LastReviewUtc.Value).TotalDays), card.Stability);

    internal double Retention(double elapsedDays, double stability) =>
        Math.Pow(1.0 + _factor * elapsedDays / stability, _decay);

    /// <summary>只替换本地拟合器负责的衰减指数，其余 20 项保持基准值。无效配置按默认参数打开。</summary>
    public static Fsrs6Scheduler ForPersonalDecay(double? decay)
    {
        if (FsrsParameterFitter.ValidDecay(decay) is not { } value) return new();
        var weights = DefaultWeights.ToArray();
        weights[20] = value;
        return new(weights);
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
        // 稳定度与难度是同一份旧状态的两个输出。把本轮更新后的难度代回稳定度会在长间隔累积偏差。
        var fresh = card.State == "new";
        var stability = fresh ? Math.Max(MinimumStability, _w[rating - 1]) : UpdatedStability(card, rating, utcNow);
        var difficulty = fresh ? Math.Clamp(RawInitialDifficulty(rating), 1, 10) : NextDifficulty(card.Difficulty, rating);
        var next = card with { Stability = stability, Difficulty = difficulty, LastReviewUtc = utcNow, Reps = card.Reps + 1 };
        if (fresh || card.State is "learning" or "relearning")
        {
            var relearning = card.State == "relearning";
            var steps = relearning ? RelearningStepsMinutes : LearningStepsMinutes;
            var step = fresh ? 0 : Math.Clamp(card.Step, 0, steps.Length - 1);
            if (rating == 4 || rating == 3 && step + 1 == steps.Length)
                next = Graduate(next, utcNow);
            else
            {
                var target = rating switch { 1 => 0, 2 => step, _ => step + 1 };
                // 第一学习步的困难介于重来和良好之间。只剩一个重学步时，困难延长该步一半。
                var delay = rating == 2 && step == 0
                    ? steps.Length == 1 ? steps[0] * 1.5 : (steps[0] + steps[1]) / 2.0
                    : steps[target];
                next = next with { State = relearning ? "relearning" : "learning", Step = target, DueUtc = utcNow.AddMinutes(delay) };
            }
        }
        else if (rating == 1)
            next = next with { State = "relearning", Step = 0, DueUtc = utcNow.AddMinutes(RelearningStepsMinutes[0]), Lapses = card.Lapses + 1 };
        else
            next = Graduate(next, utcNow);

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

    /// <summary>按学习者的本地日期记账。跨日只重置可用额度，保留上一次快照供撤销。</summary>
    public static int StudiedToday(ReviewsSnapshotPayload snapshot, string localDate) =>
        snapshot.LastNewCardLocalDate == localDate ? Math.Max(0, snapshot.NewCardsStudiedToday) : 0;

    public static int DailyNewLimit(ReviewsSnapshotPayload snapshot) =>
        snapshot.DailyNewCardLimit is >= 0 and int limit ? limit : DefaultDailyNewLimit;

    /// <summary>下次需唤醒队列的时刻。新卡由本地日历控制，不按创建时间唤醒。</summary>
    public static DateTimeOffset? NextDue(ReviewsSnapshotPayload snapshot, DateTimeOffset utcNow) =>
        snapshot.Cards.Values.Where(c => c.State is "learning" or "relearning" or "review" && c.DueUtc > utcNow)
            .Min(c => (DateTimeOffset?)c.DueUtc);

    /// <summary>到期学习步在前，其余按遗忘风险排序并穿插新卡。倒计时未结束的卡片不会提前入队。</summary>
    public IReadOnlyList<FsrsCardStatePayload> BuildDailyQueue(
        ReviewsSnapshotPayload snapshot,
        DateTimeOffset utcNow,
        string localDate,
        int? dailyNewLimit = null)
    {
        var limit = Math.Max(0, dailyNewLimit ?? DailyNewLimit(snapshot));
        var remainingNew = Math.Max(0, limit - StudiedToday(snapshot, localDate));

        var dueLearning = new List<FsrsCardStatePayload>();
        var dueReview = new List<(FsrsCardStatePayload Card, double Retrievability)>();
        var newCards = remainingNew > 0 ? new List<FsrsCardStatePayload>() : null;

        // 单遍分区避免对 Cards.Values 的三次完整扫描，并预计算每张到期卡的 Retrievability 避免排序中重复幂运算。
        foreach (var card in snapshot.Cards.Values)
        {
            if (card.State is "learning" or "relearning")
            {
                if (card.DueUtc <= utcNow)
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

        static int ByDue(FsrsCardStatePayload a, FsrsCardStatePayload b)
        {
            var cmp = a.DueUtc.CompareTo(b.DueUtc);
            return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.CardId, b.CardId);
        }

        dueLearning.Sort(ByDue);
        dueReview.Sort(static (a, b) =>
        {
            var cmp = a.Retrievability.CompareTo(b.Retrievability);
            return cmp != 0 ? cmp : ByDue(a.Card, b.Card);
        });

        var takeNew = 0;
        if (newCards is { Count: > 0 })
        {
            newCards.Sort(static (a, b) => StringComparer.Ordinal.Compare(a.CardId, b.CardId));
            takeNew = Math.Min(remainingNew, newCards.Count);
        }

        var result = new List<FsrsCardStatePayload>(dueLearning.Count + dueReview.Count + takeNew);
        result.AddRange(dueLearning);
        // 每完成一张到期卡，补足相同比例的新卡。整除向下取整保证首张始终是到期卡。
        var added = 0;
        for (var i = 0; i < dueReview.Count; i++)
        {
            result.Add(dueReview[i].Card);
            var target = (long)(i + 1) * takeNew / dueReview.Count;
            while (added < target) result.Add(newCards![added++]);
        }

        while (added < takeNew) result.Add(newCards![added++]);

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

    private FsrsCardStatePayload Graduate(FsrsCardStatePayload next, DateTimeOffset utcNow) =>
        next with { State = "review", Step = 0, DueUtc = utcNow.AddDays(NextIntervalDays(next.Stability)) };

    private double UpdatedStability(FsrsCardStatePayload card, int rating, DateTimeOffset utcNow)
    {
        var days = card.LastReviewUtc is { } last ? (utcNow - last).Days : 0;
        var s = Math.Max(MinimumStability, card.Stability);
        if (days < 1) return SameDayStability(s, rating);
        var r = Retention(days, s);
        var d = Math.Clamp(card.Difficulty, 1.0, 10.0);
        return rating == 1 ? NextForgetStability(d, s, r) : NextRecallStability(d, s, r, rating);
    }

    // 只对卡片保存的难度限幅，均值回归的目标取 Easy 的原始初始值。
    private double RawInitialDifficulty(int rating) => _w[4] - Math.Exp(_w[5] * (rating - 1)) + 1.0;

    private double NextDifficulty(double d, int rating)
    {
        var delta = -_w[6] * (rating - 3);
        var damped = d + delta * ((10.0 - d) / 9.0);
        var meanReverted = _w[7] * RawInitialDifficulty(4) + (1.0 - _w[7]) * damped;
        return Math.Clamp(meanReverted, 1.0, 10.0);
    }

    private double SameDayStability(double s, int rating)
    {
        var mult = Math.Exp(_w[17] * (rating - 3 + _w[18])) * Math.Pow(s, -_w[19]);
        if (rating >= 2)
        {
            mult = Math.Max(1.0, mult);
        }

        return Math.Max(MinimumStability, s * mult);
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
        return Math.Max(MinimumStability, s * (1.0 + growth));
    }

    private double NextForgetStability(double d, double s, double r)
    {
        var post = _w[11]
            * Math.Pow(d, -_w[12])
            * (Math.Pow(s + 1.0, _w[13]) - 1.0)
            * Math.Exp(_w[14] * (1.0 - r));
        // FSRS-6 遗忘上限约束：s_f 不得超过 s / exp(w[17] * w[18])，避免遗忘后立即同日 Good 反而推高稳定度。
        var sMinCap = s / Math.Exp(_w[17] * _w[18]);
        return Math.Max(MinimumStability, Math.Min(post, sMinCap));
    }
}
