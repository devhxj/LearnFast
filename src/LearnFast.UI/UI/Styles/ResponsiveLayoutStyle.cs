using System.Text.RegularExpressions;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Styles;

/// <summary>
/// 将 <see cref="AdaptiveLayoutProfile"/> 映射为 AwAUI 内联样式与触控友好文案的统一样式辅助。
/// </summary>
public static partial class ResponsiveLayoutStyle
{
    /// <summary>为按钮返回适配触控（≥ 48px）或键鼠（紧凑）的内边距与最小高度。</summary>
    public static string ButtonMetrics(AdaptiveLayoutProfile layout, bool compact = false) =>
        layout.IsTouchLayout
            ? $"min-height: {layout.MinTouchTargetPx}px; padding: {(compact ? "10px 12px" : "12px 16px")}; display: flex; align-items: center; justify-content: center;"
            : $"padding: {(compact ? "5px 10px" : "8px 16px")};";

    /// <summary>为标签药丸返回触控友好或桌面紧凑尺寸。</summary>
    public static string PillMetrics(AdaptiveLayoutProfile layout) =>
        layout.IsTouchLayout
            ? "min-height: 44px; padding: 8px 14px; display: flex; align-items: center; justify-content: center;"
            : "padding: 4px 10px;";

    /// <summary>在无物理键盘的纯触控设备上移除尾部桌面快捷键提示（如 <c>(Ctrl+K)</c>、<c>(Space)</c>、<c>(1)</c>、<c>(Z)</c>）。</summary>
    public static string AdaptLabelForInputMode(AdaptiveLayoutProfile layout, string label)
    {
        if (layout.ShowKeyboardShortcutHints || string.IsNullOrEmpty(label))
        {
            return label;
        }

        return AsciiShortcutSuffixRegex().Replace(label, string.Empty).TrimEnd();
    }

    [GeneratedRegex(@"\s*\(\s*(?:Ctrl\+[A-Za-z0-9,]+|Space|[1-4]|Z)\s*\)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex AsciiShortcutSuffixRegex();
}
