using LearnFast.Core.Layout;
using Xunit;

namespace LearnFast.Tests;

/// <summary>
/// 验证跨桌面与 Android 手机/平板的单一响应式断点与安全区规则（Material 3 WindowSizeClass）。
/// </summary>
public sealed class AdaptiveLayoutProfileTests
{
    [Fact]
    public void Resolve_PhonePortrait_SelectsBottomBarStackedLayoutAnd48pxTouchTargets()
    {
        var profile = AdaptiveLayoutProfile.Resolve(ViewportMetrics.AndroidPhonePortrait);

        Assert.Equal(FormFactorClass.PhoneCompact, profile.FormFactor);
        Assert.Equal(NavigationChromeKind.BottomBar, profile.NavigationChrome);
        Assert.True(profile.IsCompactPhone);
        Assert.False(profile.IsTablet);
        Assert.True(profile.IsTouchLayout);
        Assert.False(profile.UseTwoColumnStudySidebar);
        Assert.False(profile.UseSplitIngestReview);
        Assert.Equal(48, profile.MinTouchTargetPx);
        Assert.Equal(2, profile.MetricCardColumns);
        Assert.False(profile.ShowKeyboardShortcutHints);
        Assert.Equal(44, profile.SafeArea.Top);
        Assert.Equal(24, profile.SafeArea.EffectiveBottom);
    }

    [Fact]
    public void Resolve_PhoneLandscapeShortHeight_AvoidsTwoColumnStudyCrushing()
    {
        var profile = AdaptiveLayoutProfile.Resolve(ViewportMetrics.AndroidPhoneLandscape);

        // 横屏手机虽宽达 844dp，但高度仅 390dp，必须压制为 TabletMedium，不强开左右双栏学习侧栏。
        Assert.Equal(FormFactorClass.TabletMedium, profile.FormFactor);
        Assert.Equal(NavigationChromeKind.NavigationRail, profile.NavigationChrome);
        Assert.False(profile.UseTwoColumnStudySidebar);
        Assert.True(profile.UseSplitIngestReview);
        Assert.Equal(44, profile.SafeArea.Left);
    }

    [Fact]
    public void Resolve_TabletPortrait_SelectsNavigationRailWithSplitIngestAndStackedStudy()
    {
        var profile = AdaptiveLayoutProfile.Resolve(ViewportMetrics.AndroidTabletPortrait);

        Assert.Equal(FormFactorClass.TabletMedium, profile.FormFactor);
        Assert.Equal(NavigationChromeKind.NavigationRail, profile.NavigationChrome);
        Assert.True(profile.IsTablet);
        Assert.True(profile.IsTouchLayout);
        Assert.True(profile.UseSplitIngestReview);
        Assert.False(profile.UseTwoColumnStudySidebar);
        Assert.Equal(48, profile.MinTouchTargetPx);
        Assert.Equal(4, profile.MetricCardColumns);
        Assert.False(profile.ShowKeyboardShortcutHints);
    }

    [Fact]
    public void Resolve_TabletLandscape_SelectsNavigationRailAndTwoColumnStudySidebar()
    {
        var profile = AdaptiveLayoutProfile.Resolve(ViewportMetrics.AndroidTabletLandscape);

        Assert.Equal(FormFactorClass.TabletExpanded, profile.FormFactor);
        Assert.Equal(NavigationChromeKind.NavigationRail, profile.NavigationChrome);
        Assert.True(profile.IsTablet);
        Assert.True(profile.UseSplitIngestReview);
        Assert.True(profile.UseTwoColumnStudySidebar);
        Assert.Equal(48, profile.MinTouchTargetPx);
        Assert.Equal(280, profile.StudySidebarWidthPx);
    }

    [Fact]
    public void Resolve_DesktopDefault_PreservesTopBarAndKeyboardShortcutHints()
    {
        var profile = AdaptiveLayoutProfile.Resolve(ViewportMetrics.DesktopDefault);

        Assert.Equal(FormFactorClass.Desktop, profile.FormFactor);
        Assert.Equal(NavigationChromeKind.TopBar, profile.NavigationChrome);
        Assert.False(profile.IsTouchLayout);
        Assert.True(profile.UseSplitIngestReview);
        Assert.True(profile.UseTwoColumnStudySidebar);
        Assert.Equal(32, profile.MinTouchTargetPx);
        Assert.True(profile.ShowKeyboardShortcutHints);
    }

    [Fact]
    public void SafeAreaInsets_EffectiveBottomAccountsForImeKeyboardAndClampsNegatives()
    {
        var withKeyboard = new SafeAreaInsets(Top: 44, Bottom: 24, KeyboardBottom: 310);
        Assert.Equal(310, withKeyboard.EffectiveBottom);

        var withoutKeyboard = new SafeAreaInsets(Top: 44, Bottom: 24, KeyboardBottom: 0);
        Assert.Equal(24, withoutKeyboard.EffectiveBottom);

        var negative = new SafeAreaInsets(Bottom: -10, KeyboardBottom: -5);
        Assert.Equal(0, negative.EffectiveBottom);
    }
}
