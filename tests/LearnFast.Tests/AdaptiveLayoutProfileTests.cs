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

    [Fact]
    public void NavigationHistoryStack_DeduplicatesCapsDepthAndPopsCleanly()
    {
        var stack = new NavigationHistoryStack("today", maxDepth: 4);
        Assert.False(stack.CanGoBack);
        Assert.False(stack.Push("today"));

        Assert.True(stack.Push("courses"));
        Assert.True(stack.Push("study"));
        Assert.True(stack.Push("settings"));
        Assert.True(stack.Push("review")); // 超过上限 4，丢弃最早的 "today"
        Assert.Equal(4, stack.Depth);
        Assert.True(stack.CanGoBack);

        Assert.True(stack.TryPop(out var p1));
        Assert.Equal("settings", p1);
        Assert.True(stack.TryPop(out var p2));
        Assert.Equal("study", p2);
        Assert.True(stack.TryPop(out var p3));
        Assert.Equal("courses", p3);
        Assert.False(stack.TryPop(out _));

        stack.ResetTo("today");
        Assert.Equal("today", stack.Current);
        Assert.False(stack.CanGoBack);
    }

    [Fact]
    public void ReviewGestureController_DistinguishesTapSwipesAndDiagonalRejection()
    {
        // 轻触始终翻转
        Assert.Equal(ReviewGestureAction.Flip, ReviewGestureController.Evaluate(100, 100, 106, 104, showingBack: false));
        Assert.Equal(ReviewGestureAction.Flip, ReviewGestureController.Evaluate(100, 100, 100, 100, showingBack: true));

        // 未翻开背面时滑动不误评分
        Assert.Equal(ReviewGestureAction.None, ReviewGestureController.Evaluate(200, 100, 50, 100, showingBack: false));

        // 已翻开背面时四向滑动对应 FSRS 1..4 档
        Assert.Equal(1, ReviewGestureController.ToFsrsRating(ReviewGestureController.Evaluate(200, 100, 80, 105, showingBack: true)));
        Assert.Equal(3, ReviewGestureController.ToFsrsRating(ReviewGestureController.Evaluate(80, 100, 200, 105, showingBack: true)));
        Assert.Equal(4, ReviewGestureController.ToFsrsRating(ReviewGestureController.Evaluate(100, 220, 105, 100, showingBack: true)));
        Assert.Equal(2, ReviewGestureController.ToFsrsRating(ReviewGestureController.Evaluate(100, 100, 105, 220, showingBack: true)));

        // 对角线斜滑与短抖动被拒绝，不触发误操作
        Assert.Equal(ReviewGestureAction.None, ReviewGestureController.Evaluate(100, 100, 180, 175, showingBack: true));
        Assert.Equal(ReviewGestureAction.None, ReviewGestureController.Evaluate(100, 100, 130, 100, showingBack: true));
    }
}
