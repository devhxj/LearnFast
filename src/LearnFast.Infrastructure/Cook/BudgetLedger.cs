using LearnFast.Contracts;

namespace LearnFast.Infrastructure.Cook;

/// <summary>单个模型的 Token 单价定义（单位：货币/百万 Token）。</summary>
public sealed record ModelPricing(
    decimal? InputPerMillion,
    decimal? OutputPerMillion,
    decimal? CachedInputPerMillion,
    string Source = LearnFastDomainConstants.PriceSources.Unknown,
    string? VerifiedDate = null)
{
    public bool IsKnown => InputPerMillion.HasValue && OutputPerMillion.HasValue;
    public static ModelPricing Unknown { get; } = new(null, null, null, LearnFastDomainConstants.PriceSources.Unknown);
}

/// <summary>单次运行与全局每日预算检查结果。</summary>
public sealed record BudgetDecision(bool Allowed, string? PauseReason = null);

/// <summary>
/// 做熟运行预算账本（V13）：同时管控单次运行（轮次、Token、金额）与可选全局每日金额上限。
/// </summary>
/// <remarks>
/// 失败或取消的调用同样记账；单价未知时只累计 Token，不把未知金额记作 0，并在汇总中显式标记 <c>unknown</c>。
/// </remarks>
public sealed class BudgetLedger
{
    private readonly object _gate = new();
    private readonly ModelPricing _pricing;
    private readonly long? _maxRunTokens;
    private readonly decimal? _maxRunCost;
    private readonly decimal? _maxDailyCost;
    private decimal _dailyCostSpentBeforeRun;

    public BudgetLedger(
        ModelPricing pricing,
        long? maxRunTokens = null,
        decimal? maxRunCost = null,
        decimal? maxDailyCost = null,
        decimal dailyCostSpentBeforeRun = 0m)
    {
        _pricing = pricing;
        _maxRunTokens = maxRunTokens;
        _maxRunCost = maxRunCost;
        _maxDailyCost = maxDailyCost;
        _dailyCostSpentBeforeRun = dailyCostSpentBeforeRun;
    }

    public long TotalInputTokens { get; private set; }
    public long TotalOutputTokens { get; private set; }
    public long TotalCachedInputTokens { get; private set; }
    public decimal? KnownCostSpent { get; private set; } = 0m;
    public bool HasUnknownPriceUsage { get; private set; }
    public string PriceSource => _pricing.Source;

    public void RecordCall(int inputTokens, int outputTokens, int cachedInputTokens = 0)
    {
        lock (_gate)
        {
            TotalInputTokens += Math.Max(0, inputTokens);
            TotalOutputTokens += Math.Max(0, outputTokens);
            TotalCachedInputTokens += Math.Clamp(cachedInputTokens, 0, Math.Max(0, inputTokens));

            if (!_pricing.IsKnown)
            {
                HasUnknownPriceUsage = true;
                KnownCostSpent = null;
                return;
            }

            var billableUncached = Math.Max(0, inputTokens - Math.Max(0, cachedInputTokens));
            var cachedRate = _pricing.CachedInputPerMillion ?? _pricing.InputPerMillion!.Value;
            var callCost =
                billableUncached / 1_000_000m * _pricing.InputPerMillion!.Value
                + Math.Max(0, cachedInputTokens) / 1_000_000m * cachedRate
                + Math.Max(0, outputTokens) / 1_000_000m * _pricing.OutputPerMillion!.Value;

            KnownCostSpent = (KnownCostSpent ?? 0m) + callCost;
        }
    }

    public BudgetDecision CheckBeforeNextCall()
    {
        lock (_gate)
        {
            var totalTokens = TotalInputTokens + TotalOutputTokens;
            if (_maxRunTokens is { } tokenLimit && totalTokens >= tokenLimit)
            {
                return new BudgetDecision(false, $"已达单次运行 Token 预算上限（{totalTokens}/{tokenLimit}）。");
            }

            if (KnownCostSpent is { } spent)
            {
                if (_maxRunCost is { } runLimit && spent >= runLimit)
                {
                    return new BudgetDecision(false, $"已达单次运行金额预算上限（{spent:F4}/{runLimit:F4}）。");
                }

                if (_maxDailyCost is { } dailyLimit && _dailyCostSpentBeforeRun + spent >= dailyLimit)
                {
                    return new BudgetDecision(false, $"已达全局每日金额上限（{_dailyCostSpentBeforeRun + spent:F4}/{dailyLimit:F4}）。");
                }
            }

            return new BudgetDecision(true);
        }
    }
}
