using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Security;
using LearnFast.Infrastructure.Persistence;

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

/// <summary>同一时刻的运行面板读数。单价未配置或历史调用无法计价时费用为 null。</summary>
public readonly record struct BudgetTotals(long InputTokens, long OutputTokens, decimal? Cost)
{
    public long? RemainingTokens { get; init; }
    public decimal? RunLimit { get; init; }
    public decimal? RemainingCost { get; init; }
    public decimal? DailyLimit { get; init; }
    public decimal? RemainingDailyCost { get; init; }
}

/// <summary>
/// 课程生成任务预算账本（V13）：同时管控单次运行（轮次、Token、金额）与可选全局每日金额上限。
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
    private readonly decimal _dailyCostSpentBeforeRun;
    private readonly string _date;
    private Dictionary<string, decimal> _dailyCosts = new(StringComparer.Ordinal);
    public Dictionary<string, decimal> DailyCosts { get { lock (_gate) return new(_dailyCosts, StringComparer.Ordinal); } }

    public BudgetLedger(
        ModelPricing pricing,
        long? maxRunTokens = null,
        decimal? maxRunCost = null,
        decimal? maxDailyCost = null,
        decimal dailyCostSpentBeforeRun = 0m, string? localDate = null)
    {
        _pricing = pricing;
        _date = localDate ?? DateTime.Today.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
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

    /// <summary>只读预览与执行使用相同的限额和本地日期。执行时由编排器在写锁内恢复本次账本。</summary>
    public static async Task<BudgetLedger> OpenAsync(FileSystemCourseRepository repository, LlmProviderConfigPayload config,
        string courseId, string runId, string date, bool preview = false, CancellationToken ct = default)
    {
        var other = config.MaxDailyCost.HasValue
            ? await repository.ReadOtherRunCostsAsync(date, courseId, runId, ct).ConfigureAwait(false) : 0;
        var pricing = new ModelPricing(config.InputPricePerMillion, config.OutputPricePerMillion,
            config.CachedInputPricePerMillion, config.PriceSource, config.PriceVerifiedDate);
        var ledger = new BudgetLedger(pricing, config.MaxRunTokens, config.MaxRunCost, config.MaxDailyCost, other, date);
        if (preview)
        {
            PathSandbox.ValidateSafeIdentifier(runId, nameof(runId));
            var path = PathSandbox.ResolveSafePath(repository.GetCourseDirectory(courseId), $"runs/{runId}/usage.json");
            if ((await AtomicJsonStore.ReadAsync(path, ContractsJsonContext.Default.CookUsageSummaryPayload, ct).ConfigureAwait(false)).Value is { } saved)
            {
                if (saved.RunId != runId) throw new InvalidDataException(nameof(saved.RunId));
                ledger.Restore(saved);
            }
        }
        return ledger;
    }

    /// <summary>在同一把锁下读取并行角色的 Token 与费用，避免混用两次记账或读到更新中的 decimal。</summary>
    public BudgetTotals ReadTotals()
    {
        lock (_gate)
        {
            var spent = _pricing.IsKnown && !HasUnknownPriceUsage ? KnownCostSpent : null;
            return new(TotalInputTokens, TotalOutputTokens, spent)
            {
                RemainingTokens = _maxRunTokens is { } tokens ? Math.Max(0, tokens - TotalInputTokens - TotalOutputTokens) : null,
                RunLimit = _maxRunCost,
                RemainingCost = _maxRunCost is { } cost && spent.HasValue ? Math.Max(0, cost - spent.Value) : null,
                DailyLimit = _maxDailyCost,
                RemainingDailyCost = _maxDailyCost is { } daily && spent.HasValue
                    ? Math.Max(0, daily - _dailyCostSpentBeforeRun - _dailyCosts.GetValueOrDefault(_date)) : null
            };
        }
    }

    /// <summary>以持久化账本为准。恢复同一实例时覆盖计数，审批、暂停和重开都不会重复扣费。</summary>
    internal void Restore(CookUsageSummaryPayload previous)
    {
        lock (_gate)
        {
            TotalInputTokens = previous.TotalInputTokens;
            TotalOutputTokens = previous.TotalOutputTokens;
            TotalCachedInputTokens = previous.TotalCachedInputTokens;
            HasUnknownPriceUsage = previous.HasUnknownPriceUsage;
            KnownCostSpent = previous.KnownCostSpent;
            _dailyCosts = new(previous.DailyCosts, StringComparer.Ordinal);
        }
    }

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

            cachedInputTokens = Math.Clamp(cachedInputTokens, 0, Math.Max(0, inputTokens));
            var billableUncached = Math.Max(0, inputTokens - Math.Max(0, cachedInputTokens));
            var cachedRate = _pricing.CachedInputPerMillion ?? _pricing.InputPerMillion!.Value;
            var callCost =
                billableUncached / 1_000_000m * _pricing.InputPerMillion!.Value
                + Math.Max(0, cachedInputTokens) / 1_000_000m * cachedRate
                + Math.Max(0, outputTokens) / 1_000_000m * _pricing.OutputPerMillion!.Value;

            if (!HasUnknownPriceUsage) KnownCostSpent = (KnownCostSpent ?? 0m) + callCost;
            _dailyCosts[_date] = _dailyCosts.GetValueOrDefault(_date) + callCost;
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

            if ((_maxRunCost.HasValue || _maxDailyCost.HasValue) && (!_pricing.IsKnown || HasUnknownPriceUsage))
                return new BudgetDecision(false, "存在未知价格，无法按金额限制费用。请检查单价或改用 Token 上限。");
            if (KnownCostSpent is { } spent)
            {
                if (_maxRunCost is { } runLimit && spent >= runLimit)
                {
                    return new BudgetDecision(false, $"已达单次运行金额预算上限（{spent:F4}/{runLimit:F4}）。");
                }

                if (_maxDailyCost is { } dailyLimit && _dailyCostSpentBeforeRun + _dailyCosts.GetValueOrDefault(_date) >= dailyLimit)
                {
                    return new BudgetDecision(false, $"已达全局每日金额上限（{_dailyCostSpentBeforeRun + _dailyCosts.GetValueOrDefault(_date):F4}/{dailyLimit:F4}）。");
                }
            }

            return new BudgetDecision(true);
        }
    }
}
