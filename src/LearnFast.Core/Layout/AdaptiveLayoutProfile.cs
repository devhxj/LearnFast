namespace LearnFast.Core.Layout;

/// <summary>
/// 系统安全区与软键盘遮挡留白（逻辑像素 / dp，适配 Android 刘海屏、手势导航栏、横屏挖孔与 IME 软键盘）。
/// </summary>
public sealed record SafeAreaInsets(
    double Top = 0,
    double Bottom = 0,
    double Left = 0,
    double Right = 0,
    double KeyboardBottom = 0)
{
    public static SafeAreaInsets Zero { get; } = new();

    /// <summary>底部实际须避让高度（取系统导航栏与弹出软键盘较大值）。</summary>
    public double EffectiveBottom => Math.Max(Math.Max(0, Bottom), Math.Max(0, KeyboardBottom));
}

/// <summary>
/// 窗口/屏幕形态分级（遵循 Material 3 / Android WindowSizeClass 标准断点：Compact &lt; 600dp、Medium 600–839dp、Expanded ≥ 840dp）。
/// </summary>
public enum FormFactorClass
{
    /// <summary>手机竖屏或窄分屏（宽度 &lt; 600 dp）。</summary>
    PhoneCompact,

    /// <summary>平板竖屏、折叠屏展开或 50/50 分屏（600 ≤ 宽度 &lt; 840 dp）。</summary>
    TabletMedium,

    /// <summary>平板横屏或触控大屏（宽度 ≥ 840 dp 且以触控为主）。</summary>
    TabletExpanded,

    /// <summary>桌面窗口（宽度 ≥ 840 dp 且以键鼠为主）。</summary>
    Desktop
}

/// <summary>主导航容器形态。</summary>
public enum NavigationChromeKind
{
    /// <summary>手机底部 5 入口导航栏 + 精简顶栏。</summary>
    BottomBar,

    /// <summary>平板左侧竖排导航轨（释放学习/白板垂直高度）。</summary>
    NavigationRail,

    /// <summary>桌面顶部 5 入口导航栏。</summary>
    TopBar
}

/// <summary>宿主窗口当前视口度量（单一输入源，跨桌面与 Android 手机/平板统一消费）。</summary>
public sealed record ViewportMetrics(
    double WidthDp,
    double HeightDp,
    double DensityScale = 1.0,
    SafeAreaInsets? SafeArea = null,
    bool IsTouchPrimary = false,
    bool HasHardwareKeyboard = true)
{
    public static ViewportMetrics DesktopDefault { get; } = new(1024, 680, 1.0, SafeAreaInsets.Zero, IsTouchPrimary: false, HasHardwareKeyboard: true);

    public static ViewportMetrics AndroidPhonePortrait { get; } = new(
        390, 844, 3.0, new SafeAreaInsets(Top: 44, Bottom: 24), IsTouchPrimary: true, HasHardwareKeyboard: false);

    public static ViewportMetrics AndroidPhoneLandscape { get; } = new(
        844, 390, 3.0, new SafeAreaInsets(Top: 0, Bottom: 16, Left: 44, Right: 24), IsTouchPrimary: true, HasHardwareKeyboard: false);

    public static ViewportMetrics AndroidTabletPortrait { get; } = new(
        768, 1024, 2.0, new SafeAreaInsets(Top: 28, Bottom: 20), IsTouchPrimary: true, HasHardwareKeyboard: false);

    public static ViewportMetrics AndroidTabletLandscape { get; } = new(
        1280, 800, 2.0, new SafeAreaInsets(Top: 24, Bottom: 16), IsTouchPrimary: true, HasHardwareKeyboard: false);
}

/// <summary>
/// 响应式布局决策快照（纯 Core 规则，单一事实来源；所有视图消费本快照，避免在各页面散落宽度硬编码判断）。
/// </summary>
public sealed record AdaptiveLayoutProfile
{
    public const double CompactMaxExclusiveDp = 600.0;
    public const double MediumMaxExclusiveDp = 840.0;

    public required ViewportMetrics Viewport { get; init; }
    public required FormFactorClass FormFactor { get; init; }
    public required NavigationChromeKind NavigationChrome { get; init; }
    public required SafeAreaInsets SafeArea { get; init; }
    public bool UseTwoColumnStudySidebar { get; init; }
    public bool UseSplitIngestReview { get; init; }
    public int MinTouchTargetPx { get; init; }
    public int ContentPaddingHorizontalPx { get; init; }
    public int ContentPaddingVerticalPx { get; init; }
    public int SectionGapPx { get; init; }
    public int CardPaddingPx { get; init; }
    public int HeadingFontSizePx { get; init; }
    public int MetricCardColumns { get; init; }
    public int StudySidebarWidthPx { get; init; }
    public int IngestListWidthPx { get; init; }
    public bool ShowKeyboardShortcutHints { get; init; }

    public bool IsCompactPhone => FormFactor == FormFactorClass.PhoneCompact;
    public bool IsTablet => FormFactor is FormFactorClass.TabletMedium or FormFactorClass.TabletExpanded;
    public bool IsTouchLayout => Viewport.IsTouchPrimary || IsCompactPhone;

    public static AdaptiveLayoutProfile DesktopDefault { get; } = Resolve(ViewportMetrics.DesktopDefault);

    /// <summary>依据当前视口度量解析唯一的自适应布局策略。</summary>
    public static AdaptiveLayoutProfile Resolve(ViewportMetrics? viewport)
    {
        var v = viewport ?? ViewportMetrics.DesktopDefault;
        var width = Math.Max(240.0, double.IsFinite(v.WidthDp) ? v.WidthDp : 1024.0);
        var height = Math.Max(240.0, double.IsFinite(v.HeightDp) ? v.HeightDp : 680.0);
        var safeArea = v.SafeArea ?? SafeAreaInsets.Zero;
        var normalized = v with { WidthDp = width, HeightDp = height, SafeArea = safeArea };

        // 横屏手机高度较矮（< 500dp）即便宽度略超 600dp 仍按紧凑/平板中档避让，确保不把左右双栏压扁。
        var effectiveWidth = v.IsTouchPrimary && height < 500.0 ? Math.Min(width, MediumMaxExclusiveDp - 1.0) : width;

        FormFactorClass formFactor;
        NavigationChromeKind chrome;
        if (effectiveWidth < CompactMaxExclusiveDp)
        {
            formFactor = FormFactorClass.PhoneCompact;
            chrome = NavigationChromeKind.BottomBar;
        }
        else if (effectiveWidth < MediumMaxExclusiveDp)
        {
            formFactor = FormFactorClass.TabletMedium;
            chrome = NavigationChromeKind.NavigationRail;
        }
        else if (v.IsTouchPrimary)
        {
            formFactor = FormFactorClass.TabletExpanded;
            chrome = NavigationChromeKind.NavigationRail;
        }
        else
        {
            formFactor = FormFactorClass.Desktop;
            chrome = NavigationChromeKind.TopBar;
        }

        var isTouch = v.IsTouchPrimary || formFactor == FormFactorClass.PhoneCompact;

        return new AdaptiveLayoutProfile
        {
            Viewport = normalized,
            FormFactor = formFactor,
            NavigationChrome = chrome,
            SafeArea = safeArea,
            UseTwoColumnStudySidebar = effectiveWidth >= MediumMaxExclusiveDp,
            UseSplitIngestReview = effectiveWidth >= CompactMaxExclusiveDp,
            MinTouchTargetPx = isTouch ? 48 : 32,
            ContentPaddingHorizontalPx = formFactor switch
            {
                FormFactorClass.PhoneCompact => 12,
                FormFactorClass.TabletMedium => 20,
                FormFactorClass.TabletExpanded => 24,
                _ => 32
            },
            ContentPaddingVerticalPx = formFactor switch
            {
                FormFactorClass.PhoneCompact => 12,
                FormFactorClass.TabletMedium => 16,
                _ => 24
            },
            SectionGapPx = formFactor == FormFactorClass.PhoneCompact ? 10 : 14,
            CardPaddingPx = formFactor == FormFactorClass.PhoneCompact ? 12 : 16,
            HeadingFontSizePx = formFactor == FormFactorClass.PhoneCompact ? 18 : 22,
            MetricCardColumns = formFactor == FormFactorClass.PhoneCompact ? 2 : 4,
            StudySidebarWidthPx = formFactor == FormFactorClass.TabletExpanded ? 280 : 320,
            IngestListWidthPx = formFactor == FormFactorClass.TabletMedium ? 220 : 280,
            ShowKeyboardShortcutHints = v.HasHardwareKeyboard && !v.IsTouchPrimary
        };
    }
}
