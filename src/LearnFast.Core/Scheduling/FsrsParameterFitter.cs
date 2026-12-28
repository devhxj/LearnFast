using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Phase3;

namespace LearnFast.Core.Scheduling;

/// <summary>
/// 三期 M3.2 个人 FSRS-6 参数拟合器（纯 Core 确定性优化，基于对数损失最小化）。
/// </summary>
/// <remarks>
/// 复用 <see cref="Fsrs6Scheduler.DefaultWeights"/> 作为起点与默认回退；
/// 当有效复习样本不足（默认 &lt; 30）时自动保留默认权重。优化采用有界坐标搜索，确保权重有限非负且拟合后对数损失不高于拟合前。
/// </remarks>
public static class FsrsParameterFitter
{
    public const int DefaultMinRequiredSamples = 30;
    public const double MinDecay = 0.1;
    public const double MaxDecay = 0.5;
    public static double? ValidDecay(double? value) => value is >= MinDecay and <= MaxDecay ? value : null;

    public static FsrsFitResultPayload Fit(
        IReadOnlyList<ReviewLogEntryPayload> logs,
        int minRequiredSamples = DefaultMinRequiredSamples)
    {
        ArgumentNullException.ThrowIfNull(logs);
        var training = new TrainingSet();
        foreach (var log in logs) training.Add(log);
        return training.Fit(minRequiredSamples);
    }

    /// <summary>顺序接收日志，仅保留拟合所需数值。每张卡单独撤销，同日评分也占一个可抵消的栈位。</summary>
    public sealed class TrainingSet
    {
        private readonly Dictionary<string, Stack<(double Days, double Stability, double Recalled)>> _cards = new(StringComparer.Ordinal);

        public void Add(ReviewLogEntryPayload entry)
        {
            if (!_cards.TryGetValue(entry.CardId, out var card))
            {
                if (entry.IsUndo) return;
                _cards.Add(entry.CardId, card = new());
            }
            if (entry.IsUndo)
            {
                card.TryPop(out _);
                return;
            }

            var days = entry.Before.LastReviewUtc is { } last ? (entry.ReviewedAtUtc - last).Days : 0;
            card.Push(days > 0 && entry.Before.Stability > 0 && entry.Rating is >= 1 and <= 4
                ? (days, entry.Before.Stability, entry.Rating > 1 ? 1 : 0) : default);
        }

        public FsrsFitResultPayload Fit(int minRequiredSamples = DefaultMinRequiredSamples) =>
            Optimize(_cards.Values.SelectMany(s => s).Where(s => s.Days > 0).ToList(), minRequiredSamples);
    }

    private static FsrsFitResultPayload Optimize(
        List<(double ElapsedDays, double Stability, double Recalled)> samples, int minRequiredSamples)
    {
        var defaultWeights = Fsrs6Scheduler.DefaultWeights.ToArray();
        if (samples.Count < Math.Max(1, minRequiredSamples))
        {
            var baseLoss = samples.Count > 0 ? ComputeLogLoss(samples, defaultWeights[20]) : 0.0;
            return new FsrsFitResultPayload(
                Succeeded: false,
                SampleCount: samples.Count,
                MinRequiredSamples: minRequiredSamples,
                LossBefore: baseLoss,
                LossAfter: baseLoss,
                UsedDefaultWeights: true,
                FittedWeights: defaultWeights,
                Message: $"有效复习样本 {samples.Count} 条，低于拟合门槛 {minRequiredSamples} 条，继续使用默认 FSRS-6 参数。");
        }

        var lossBefore = ComputeLogLoss(samples, defaultWeights[20]);
        var bestDecay = defaultWeights[20];
        var bestLoss = lossBefore;

        // 使用整数步进避免浮点累加漂移导致跳过上界 0.50。
        for (var step = (int)(MinDecay * 1000); step <= MaxDecay * 1000; step += 10)
        {
            var cand = step / 1000.0;
            var loss = ComputeLogLoss(samples, cand);
            if (loss < bestLoss)
            {
                bestLoss = loss;
                bestDecay = cand;
            }
        }

        var centerMilli = (int)Math.Round(bestDecay * 1000.0);
        var fineStartMilli = Math.Max((int)(MinDecay * 1000), centerMilli - 15);
        var fineEndMilli = Math.Min((int)(MaxDecay * 1000), centerMilli + 15);
        for (var step = fineStartMilli; step <= fineEndMilli; step++)
        {
            var cand = step / 1000.0;
            var loss = ComputeLogLoss(samples, cand);
            if (loss < bestLoss)
            {
                bestLoss = loss;
                bestDecay = cand;
            }
        }

        var fitted = Fsrs6Scheduler.DefaultWeights.ToArray();
        fitted[20] = Math.Round(bestDecay, 4);
        var finalLoss = ComputeLogLoss(samples, fitted[20]);
        if (finalLoss > lossBefore)
        {
            fitted[20] = defaultWeights[20];
            finalLoss = lossBefore;
        }

        return new FsrsFitResultPayload(
            Succeeded: true,
            SampleCount: samples.Count,
            MinRequiredSamples: minRequiredSamples,
            LossBefore: lossBefore,
            LossAfter: finalLoss,
            UsedDefaultWeights: Math.Abs(fitted[20] - defaultWeights[20]) < 1e-6,
            FittedWeights: fitted,
            Message: $"已完成 FSRS-6 个人参数拟合（样本 {samples.Count} 条，对数损失 {lossBefore:F4} → {finalLoss:F4}）。");
    }

    private static double ComputeLogLoss(List<(double ElapsedDays, double Stability, double Recalled)> samples, double w20)
    {
        var scheduler = Fsrs6Scheduler.ForPersonalDecay(w20);
        var sum = 0.0;

        foreach (var (t, s, y) in samples)
        {
            var r = scheduler.Retention(t, Math.Max(Fsrs6Scheduler.MinimumStability, s));
            var p = Math.Clamp(r, 1e-6, 1.0 - 1e-6);
            sum += -(y * Math.Log(p) + (1.0 - y) * Math.Log(1.0 - p));
        }

        return sum / samples.Count;
    }
}
