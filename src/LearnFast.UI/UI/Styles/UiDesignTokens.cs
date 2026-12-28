using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Styles;

/// <summary>
/// 全仓统一的 8px 栅格设计令牌：集中定义容器最大宽、控件等高尺度、圆角、字号阶梯与间距节奏，
/// 消除各视图硬编码像素值导致的参差与错位。
/// </summary>
public static class UiDesignTokens
{
    /// <summary>正文行高仅影响段落和提示框。CSS 数字固定用小数点，保留旧配置中的有效自定义数值。</summary>
    public static readonly IReadOnlyList<double> ReadingHeights = [1.4, LearnFast.Contracts.App.UiThemePayload.DefaultLineHeight, 1.9, 2.2];
    public static double ResolveReadingHeight(double height) => double.IsFinite(height)
        ? Math.Clamp(height, ReadingHeights[0], ReadingHeights[^1]) : LearnFast.Contracts.App.UiThemePayload.DefaultLineHeight;
    public static string ReadingLineHeight(double height) =>
        ResolveReadingHeight(height).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    public const int SpaceXs = 4;
    public const int SpaceSm = 8;
    public const int SpaceMd = 12;
    public const int SpaceLg = 16;
    public const int SpaceXl = 24;
    public const int Space2Xl = 32;

    public const int RadiusSm = 6;
    public const int RadiusMd = 10;
    public const int RadiusLg = 12;
    public const int RadiusPill = 999;

    /// <summary>桌面与宽屏工作台统一居中内容栏宽度（与顶栏内层左右边缘严格对齐）。</summary>
    public const int WorkspaceMaxWidthPx = 1120;

    /// <summary>专注模式居中栏宽度（闪卡复习、首次启动向导等单栏聚焦界面）。</summary>
    public const int FocusMaxWidthPx = 760;

    public const int TopBarHeightPx = 56;
    public const int PhoneHeaderHeightPx = 52;
    public const int TabletRailWidthPx = 88;
    public const int StudySubBarHeightPx = 48;

    public const int ButtonHeightDesktopPx = 36;
    public const int ButtonHeightCompactDesktopPx = 30;
    public const int ButtonHeightTouchPx = 48;
    public const int ButtonHeightCompactTouchPx = 44;

    public const int SegmentItemHeightDesktopPx = 28;
    public const int SegmentItemHeightTouchPx = 40;

    public const int InputHeightDesktopPx = 36;
    public const int InputHeightTouchPx = 46;

    public const int FontSizeMeta = 11;
    public const int FontSizeCaption = 12;
    public const int FontSizeBody = 14;
    public const int FontSizeSection = 15;
    public const int FontSizeCardTitle = 16;

    /// <summary>解析当前形态下的统一按钮高度（px）。</summary>
    public static int ButtonHeight(AdaptiveLayoutProfile layout, bool compact = false) =>
        layout.IsTouchLayout
            ? (compact ? ButtonHeightCompactTouchPx : ButtonHeightTouchPx)
            : (compact ? ButtonHeightCompactDesktopPx : ButtonHeightDesktopPx);

    /// <summary>解析当前形态下分段控制器单选项高度（px）。</summary>
    public static int SegmentHeight(AdaptiveLayoutProfile layout) =>
        layout.IsTouchLayout ? SegmentItemHeightTouchPx : SegmentItemHeightDesktopPx;

    /// <summary>解析当前形态下输入框最小高度（px）。</summary>
    public static int InputHeight(AdaptiveLayoutProfile layout) =>
        layout.IsTouchLayout ? InputHeightTouchPx : InputHeightDesktopPx;

    /// <summary>返回居中对齐的工作台容器样式。</summary>
    public static string WorkspaceContainerStyle(AdaptiveLayoutProfile layout, int maxWidthPx = WorkspaceMaxWidthPx) =>
        $"width: 100%; max-width: {maxWidthPx}px; margin: 0 auto; display: flex; flex-direction: column; gap: {layout.SectionGapPx}px; box-sizing: border-box;";
}
