using System.Text.RegularExpressions;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Styles;

/// <summary>
/// 将 <see cref="AdaptiveLayoutProfile"/> 与 <see cref="UiDesignTokens"/> 映射为 AwAUI 内联样式与触控友好文案的统一样式辅助。
/// </summary>
public static partial class ResponsiveLayoutStyle
{
    /// <summary>为按钮返回适配触控（≥ 44/48px）或键鼠（30/36px）的严格等高盒模型与居中对齐样式。</summary>
    public static string ButtonMetrics(AdaptiveLayoutProfile layout, bool compact = false)
    {
        var h = UiDesignTokens.ButtonHeight(layout, compact);
        var padX = layout.IsTouchLayout
            ? (compact ? UiDesignTokens.SpaceMd : UiDesignTokens.SpaceLg)
            : (compact ? UiDesignTokens.SpaceMd : UiDesignTokens.SpaceLg);
        return $"height: {h}px; min-height: {h}px; padding: 0 {padX}px; box-sizing: border-box; display: flex; flex-direction: row; align-items: center; justify-content: center; gap: 6px; white-space: nowrap; flex-shrink: 0;";
    }

    /// <summary>为标签药丸/紧凑切换项返回严格等高与居中对齐样式。</summary>
    public static string PillMetrics(AdaptiveLayoutProfile layout)
    {
        var h = UiDesignTokens.SegmentHeight(layout);
        var padX = layout.IsTouchLayout ? UiDesignTokens.SpaceMd : 10;
        return $"height: {h}px; min-height: {h}px; padding: 0 {padX}px; box-sizing: border-box; display: flex; flex-direction: row; align-items: center; justify-content: center; gap: 6px; white-space: nowrap; flex-shrink: 0;";
    }

    /// <summary>在无物理键盘的纯触控设备上移除尾部桌面快捷键提示（如 <c>(Ctrl+K)</c>、<c>(Space)</c>、<c>(1)</c>、<c>(Z)</c>）。</summary>
    public static string AdaptLabelForInputMode(AdaptiveLayoutProfile layout, string label)
    {
        if (layout.ShowKeyboardShortcutHints || string.IsNullOrEmpty(label))
        {
            return label;
        }

        return AsciiShortcutSuffixRegex().Replace(label, string.Empty).TrimEnd();
    }

    [GeneratedRegex(@"\s*[\(（]\s*(?:Ctrl\+[A-Za-z0-9,]+|Space|[1-4]|Z)\s*[\)）]\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex AsciiShortcutSuffixRegex();
}
