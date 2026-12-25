using System.Text.RegularExpressions;
using LearnFast.Contracts;
using LearnFast.Contracts.Tutor;

namespace LearnFast.Core.Tutor;

/// <summary>
/// 轻量学习记忆挑选策略（纯 Core 逻辑，时钟显式传入）。
/// </summary>
/// <remarks>
/// 记忆预览界面与实际导师回合提示词装配必须共用 <see cref="Select"/>，确保用户看到哪些记录入选与原因代码同真实发送一致。
/// </remarks>
public static partial class MemorySelectionPolicy
{
    public const int DefaultMaxChars = 1800;

    /// <summary>按确定性优先级与预算筛选本回合应注入提示词的记忆记录，并输出原因代码。</summary>
    public static MemorySelectionPreviewPayload Select(
        IReadOnlyList<MemoryEntryPayload> entries,
        string courseId,
        string? activeTopicId,
        DateTimeOffset utcNow,
        bool includeSensitiveWithConsent = false,
        int maxChars = DefaultMaxChars)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var budget = Math.Max(0, maxChars);

        // 先按优先级排序（短期重点 -> 匹配主题的课程笔记 -> 课程笔记 -> 全局偏好），同级按最新创建时间排序保持确定性。
        var ranked = entries
            .Select(e => new Candidate(e, EvaluateEligibility(e, courseId, activeTopicId, utcNow, includeSensitiveWithConsent)))
            .OrderByDescending(c => c.Result.Eligible)
            .ThenByDescending(c => c.Result.Priority)
            .ThenByDescending(c => c.Entry.CreatedAtUtc)
            .ThenBy(c => c.Entry.Id, StringComparer.Ordinal)
            .ToList();

        var included = new List<MemoryEntryPayload>();
        var items = new List<MemorySelectionItemPayload>(ranked.Count);
        var usedChars = 0;

        foreach (var candidate in ranked)
        {
            var entry = candidate.Entry;
            if (!candidate.Result.Eligible)
            {
                items.Add(new MemorySelectionItemPayload(
                    entry.Id,
                    entry.Layer,
                    entry.Content,
                    Included: false,
                    Sensitive: entry.Sensitive || LooksSensitive(entry.Content),
                    candidate.Result.Reasons));
                continue;
            }

            var cost = entry.Content.Length;
            if (usedChars + cost > budget)
            {
                var trimmedReasons = new List<string>(candidate.Result.Reasons) { LearnFastDomainConstants.MemoryReasonCodes.BudgetTrimmed };
                items.Add(new MemorySelectionItemPayload(
                    entry.Id,
                    entry.Layer,
                    entry.Content,
                    Included: false,
                    Sensitive: entry.Sensitive,
                    trimmedReasons));
                continue;
            }

            usedChars += cost;
            included.Add(entry);
            items.Add(new MemorySelectionItemPayload(
                entry.Id,
                entry.Layer,
                entry.Content,
                Included: true,
                Sensitive: entry.Sensitive,
                candidate.Result.Reasons));
        }

        return new MemorySelectionPreviewPayload(included, items, usedChars, budget);
    }

    /// <summary>识别潜在敏感信息（凭据、密钥、证件或手机号格式），命中时标记需二次确认且默认不自动注入。</summary>
    public static bool LooksSensitive(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return SecretKeywordRegex().IsMatch(text)
            || ChinaMobileRegex().IsMatch(text)
            || ChinaIdCardRegex().IsMatch(text)
            || ApiKeyLikeRegex().IsMatch(text);
    }

    private static Eligibility EvaluateEligibility(
        MemoryEntryPayload entry,
        string courseId,
        string? activeTopicId,
        DateTimeOffset utcNow,
        bool includeSensitiveWithConsent)
    {
        var reasons = new List<string>(2);
        if (entry.ExpiresAtUtc is { } exp && exp <= utcNow)
        {
            reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.Expired);
            return new Eligibility(false, 0, reasons);
        }

        var isSensitive = entry.Sensitive || LooksSensitive(entry.Content);
        if (isSensitive && !includeSensitiveWithConsent)
        {
            reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.SensitivityBlocked);
            return new Eligibility(false, 0, reasons);
        }

        switch (entry.Layer)
        {
            case LearnFastDomainConstants.MemoryLayers.Preference:
                reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.GlobalPreference);
                return new Eligibility(true, 10, reasons);

            case LearnFastDomainConstants.MemoryLayers.CourseNote:
                if (!string.Equals(entry.CourseId, courseId, StringComparison.Ordinal))
                {
                    reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.OtherCourse);
                    return new Eligibility(false, 0, reasons);
                }

                reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.CourseMatch);
                var priority = 20;
                if (!string.IsNullOrWhiteSpace(activeTopicId)
                    && entry.TopicIds.Contains(activeTopicId, StringComparer.Ordinal))
                {
                    reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.TopicMatch);
                    priority = 30;
                }

                return new Eligibility(true, priority, reasons);

            case LearnFastDomainConstants.MemoryLayers.ShortTermFocus:
                if (!string.IsNullOrWhiteSpace(entry.CourseId)
                    && !string.Equals(entry.CourseId, courseId, StringComparison.Ordinal))
                {
                    reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.OtherCourse);
                    return new Eligibility(false, 0, reasons);
                }

                reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.ActiveFocus);
                if (!string.IsNullOrWhiteSpace(activeTopicId)
                    && entry.TopicIds.Contains(activeTopicId, StringComparer.Ordinal))
                {
                    reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.TopicMatch);
                    return new Eligibility(true, 45, reasons);
                }

                return new Eligibility(true, 40, reasons);

            default:
                reasons.Add(LearnFastDomainConstants.MemoryReasonCodes.OtherCourse);
                return new Eligibility(false, 0, reasons);
        }
    }

    private sealed record Eligibility(bool Eligible, int Priority, List<string> Reasons);
    private sealed record Candidate(MemoryEntryPayload Entry, Eligibility Result);

    [GeneratedRegex(@"(?i)\b(api[_-]?key|password|secret|access[_-]?token|bearer\s+[a-z0-9._-]{8,})\b|密码|密钥|身份证|银行卡|手机号")]
    private static partial Regex SecretKeywordRegex();

    [GeneratedRegex(@"\bsk-[A-Za-z0-9]{12,}\b")]
    private static partial Regex ApiKeyLikeRegex();

    [GeneratedRegex(@"(?<!\d)1[3-9]\d{9}(?!\d)")]
    private static partial Regex ChinaMobileRegex();

    [GeneratedRegex(@"(?<!\d)\d{17}[\dXx](?!\d)")]
    private static partial Regex ChinaIdCardRegex();
}
