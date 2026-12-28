using Scales = LearnFast.Contracts.LearnFastDomainConstants.CourseScales;

namespace LearnFast.Core.Validation;

/// <summary>课程数量区间，包含两端。模型提示、宿主校验和大纲预估读取同一份取值。</summary>
public readonly record struct CountRange(int Min, int Max)
{
    public bool Contains(int value) => value >= Min && value <= Max;
    public override string ToString() => $"{Min}–{Max}";
}

/// <summary>写作阶段的独立提交范围。装配时重新校验整个主题。</summary>
public enum DraftPart { Lesson, Exercises, Cards }

/// <summary>02 课程规模与配额基线。仅适用于新生成内容，旧包和单独导入的卡片保留原有兼容性限额。</summary>
/// <remarks>耗时与 Token 为估算基线，实际结算以供应商回传的用量为准。</remarks>
public sealed record CourseScaleProfile(
    string Tier, CountRange Topics, CountRange Lessons, CountRange Blocks, int MinVisuals,
    CountRange Exercises, CountRange Cards, int MaxIterations, int MinutesPerTopic, int TokensPerTopic)
{
    public static CourseScaleProfile Compact { get; } = new(Scales.Compact, new(3, 6), new(1, 2), new(6, 12),
        1, new(5, 8), new(4, 8), 25, 15, 6_000);
    public static CourseScaleProfile Standard { get; } = new(Scales.Standard, new(6, 12), new(1, 3), new(10, 18),
        2, new(8, 14), new(8, 14), 40, 25, 11_000);
    public static CourseScaleProfile Deep { get; } = new(Scales.Deep, new(10, 20), new(2, 4), new(14, 24),
        3, new(14, 24), new(12, 20), 60, 35, 18_000);

    public static IReadOnlyList<CourseScaleProfile> All { get; } = Array.AsReadOnly([Compact, Standard, Deep]);
    public static CountRange TopicWeight { get; } = new(1, 10);

    public static CourseScaleProfile Resolve(string tier) =>
        All.FirstOrDefault(s => string.Equals(s.Tier, tier, StringComparison.OrdinalIgnoreCase))
        ?? throw new ArgumentOutOfRangeException(nameof(tier), "未知的课程规模。");
}
