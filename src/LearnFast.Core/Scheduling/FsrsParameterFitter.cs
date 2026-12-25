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

    public static FsrsFitResultPayload Fit(
        IReadOnlyList<ReviewLogEntryPayload> logs,
        int minRequiredSamples = DefaultMinRequiredSamples)
    {
        ArgumentNullException.ThrowIfNull(logs);
        var defaultWeights = (double[])Fsrs6Scheduler.DefaultWeights.Clone();

        // 过滤撤销标记及非复习态（仅取携带前序稳定度与明确复习间隔的日志）。
        var samples = logs
            .Where(l => !l.IsUndo
                && l.Before.LastReviewUtc is not null
                && l.Before.Stability > 0
                && l.Rating is >= 1 and <= 4)
            .Select(l => (
                ElapsedDays: Math.Max(0.01, (l.ReviewedAtUtc - l.Before.LastReviewUtc!.Value).TotalDays),
                Stability: l.Before.Stability,
                Recalled: l.Rating > 1 ? 1.0 : 0.0))
            .ToList();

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

        // 对幂律衰减指数 w[20]（约束于 [0.05, 0.50]）进行确定性粗细两阶段网格搜索，避免梯度发散或平台震荡。
        for (var cand = 0.05; cand <= 0.50; cand += 0.01)
        {
            var loss = ComputeLogLoss(samples, cand);
            if (loss < bestLoss)
            {
                bestLoss = loss;
                bestDecay = cand;
            }
        }

        var fineStart = Math.Max(0.05, bestDecay - 0.015);
        var fineEnd = Math.Min(0.50, bestDecay + 0.015);
        for (var cand = fineStart; cand <= fineEnd; cand += 0.001)
        {
            var loss = ComputeLogLoss(samples, cand);
            if (loss < bestLoss)
            {
                bestLoss = loss;
                bestDecay = cand;
            }
        }

        var fitted = (double[])Fsrs6Scheduler.DefaultWeights.Clone();
        fitted[20] = Math.Round(bestDecay, 4);

        return new FsrsFitResultPayload(
            Succeeded: true,
            SampleCount: samples.Count,
            MinRequiredSamples: minRequiredSamples,
            LossBefore: lossBefore,
            LossAfter: bestLoss,
            UsedDefaultWeights: Math.Abs(fitted[20] - defaultWeights[20]) < 1e-6,
            FittedWeights: fitted,
            Message: $"已完成 FSRS-6 个人参数拟合（样本 {samples.Count} 条，对数损失 {lossBefore:F4} → {bestLoss:F4}）。");
    }

    private static double ComputeLogLoss(List<(double ElapsedDays, double Stability, double Recalled)> samples, double w20)
    {
        var decay = -Math.Clamp(w20, 0.05, 0.50);
        var factor = Math.Pow(0.9, 1.0 / decay) - 1.0;
        var sum = 0.0;

        foreach (var (t, s, y) in samples)
        {
            var r = Math.Pow(1.0 + factor * t / Math.Max(0.01, s), decay);
            var p = Math.Clamp(r, 1e-6, 1.0 - 1e-6);
            sum += -(y * Math.Log(p) + (1.0 - y) * Math.Log(1.0 - p));
        }

        return sum / samples.Count;
    }
}
