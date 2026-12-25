namespace LearnFast.App.UI.Localization;

/// <summary>
/// 将底层服务与核心规则产出的稳定诊断码映射为当前界面语言（zh-Hans / ja / ko / en）的用户提示。
/// </summary>
/// <remarks>
/// 业务层与安全层（<c>LmsActionSafetyClassifier</c>、<c>TtsService</c>、<c>HybridSpeechRecognizer</c>、<c>GradingEngine</c> 等）
/// 仅输出语言无关的稳定诊断码及默认回退消息；界面展示时经本类型按 <c>diag.&lt;code&gt;</c> 查表本地化，
/// 避免把中文错误文本散落硬编码在 UI 或将界面文案反向耦合进领域判定。
/// </remarks>
public static class DiagnosticLocalizer
{
    private const string KeyPrefix = "diag.";

    /// <summary>按当前上下文语言格式化稳定诊断码；未知码回退至 <paramref name="fallbackMessage"/> 或原码本身。</summary>
    public static string Format(string? code, string? fallbackMessage = null)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return !string.IsNullOrWhiteSpace(fallbackMessage)
                ? fallbackMessage
                : AppStrings.Get("common.unknown");
        }

        var normalized = code.Trim();
        var key = KeyPrefix + normalized;
        var localized = AppStrings.Get(key);
        if (!string.Equals(localized, key, StringComparison.Ordinal))
        {
            return localized;
        }

        return !string.IsNullOrWhiteSpace(fallbackMessage) ? fallbackMessage : normalized;
    }

    /// <summary>按显式指定的语言标签格式化诊断码（纯查表，不修改全局语言状态）。</summary>
    public static string FormatForCulture(string? code, string cultureTag, string? fallbackMessage = null)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return !string.IsNullOrWhiteSpace(fallbackMessage)
                ? fallbackMessage
                : AppStrings.GetForCulture("common.unknown", cultureTag);
        }

        var normalized = code.Trim();
        var key = KeyPrefix + normalized;
        var localized = AppStrings.GetForCulture(key, cultureTag);
        if (!string.Equals(localized, key, StringComparison.Ordinal))
        {
            return localized;
        }

        return !string.IsNullOrWhiteSpace(fallbackMessage) ? fallbackMessage : normalized;
    }
}
