namespace LearnFast.Core.Layout;

/// <summary>触控闪卡复习手势意图。</summary>
public enum ReviewGestureAction
{
    None,
    Flip,
    RateAgain,
    RateHard,
    RateGood,
    RateEasy
}

/// <summary>
/// 手机与平板闪卡复习触控手势判定器（纯 Core 逻辑，与 UI 事件类型解耦）。
/// </summary>
/// <remarks>
/// 规则：
/// 1) 移动距离小于 <see cref="TapMaxDistanceDp"/> 判为轻触翻转（<see cref="ReviewGestureAction.Flip"/>）；
/// 2) 卡片已翻开背面后，满足主轴位移 ≥ <see cref="SwipeThresholdDp"/> 且主副轴比 ≥ <see cref="DominantAxisRatio"/> 时：
///    左滑 → 重来 (1)、右滑 → 良好 (3)、上滑 → 容易 (4)、下滑 → 困难 (2)；
/// 3) 未翻开背面时的滑动不触发误评分，对角线或小幅抖动返回 <see cref="ReviewGestureAction.None"/>。
/// </remarks>
public static class ReviewGestureController
{
    public const double TapMaxDistanceDp = 12.0;
    public const double SwipeThresholdDp = 72.0;
    public const double DominantAxisRatio = 1.5;

    public static ReviewGestureAction Evaluate(
        double startX,
        double startY,
        double endX,
        double endY,
        bool showingBack)
    {
        var dx = endX - startX;
        var dy = endY - startY;
        var absX = Math.Abs(dx);
        var absY = Math.Abs(dy);

        if (absX <= TapMaxDistanceDp && absY <= TapMaxDistanceDp)
        {
            return ReviewGestureAction.Flip;
        }

        if (!showingBack)
        {
            return ReviewGestureAction.None;
        }

        if (absX >= SwipeThresholdDp && absX >= absY * DominantAxisRatio)
        {
            return dx < 0 ? ReviewGestureAction.RateAgain : ReviewGestureAction.RateGood;
        }

        if (absY >= SwipeThresholdDp && absY >= absX * DominantAxisRatio)
        {
            return dy < 0 ? ReviewGestureAction.RateEasy : ReviewGestureAction.RateHard;
        }

        return ReviewGestureAction.None;
    }

    public static int? ToFsrsRating(ReviewGestureAction action) => action switch
    {
        ReviewGestureAction.RateAgain => 1,
        ReviewGestureAction.RateHard => 2,
        ReviewGestureAction.RateGood => 3,
        ReviewGestureAction.RateEasy => 4,
        _ => null
    };
}
