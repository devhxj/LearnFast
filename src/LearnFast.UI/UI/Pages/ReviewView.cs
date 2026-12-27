using AwA.Arc;
using AwA.Arc.Motion;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// FSRS-6 闪卡复习页（灵动水彩绘本风）：
/// 760px 居中对称专注栏 + 柔光渐变水彩闪卡 + AwA.Arc 弹簧翻面弹入 + 4 列弹性浮起图标评分卡。
/// </summary>
public sealed partial class ReviewView : Component
{
    private (double X, double Y)? _pointerDownPos;

    public required ReviewSessionState State { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public ArcMotionLevel MotionLevel { get; init; } = ArcMotionLevel.Full;
    public Action<int>? OnRate { get; init; }
    public Action? OnUndo { get; init; }
    public Action? OnFreeReview { get; init; }
    public Action? OnStateChanged { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div
        {
            Style = UiDesignTokens.WorkspaceContainerStyle(layout, UiDesignTokens.FocusMaxWidthPx)
        };

        var trailing = State.CanUndo
            ? UiPrimitives.Button(
                p,
                layout,
                ResponsiveLayoutStyle.AdaptLabelForInputMode(layout, AppStrings.Get("review.undo")),
                UiButtonVariant.Secondary,
                () => OnUndo?.Invoke(),
                compact: true,
                icon: UiIconKind.Refresh)
            : null;

        root.Children.Add(UiPrimitives.PageHeader(
            p,
            layout,
            AppStrings.Format("review.title", State.RemainingCount),
            trailing: trailing,
            leadingIcon: UiIconKind.Star,
            iconTone: UiTone.Warning));

        var card = State.CurrentCard;
        if (card is null)
        {
            root.Children.Add(UiPrimitives.EmptyPanel(
                p,
                layout,
                AppStrings.Get("review.empty_title"),
                AppStrings.Get("review.empty_desc"),
                AppStrings.Get("review.free_mode"),
                () => OnFreeReview?.Invoke()));
            return root;
        }

        // 顶部柔和渐变进度轨（与闪卡和 4 列评分卡严格左右齐平）
        var total = Math.Max(1, State.RemainingCount + (State.CanUndo ? 1 : 0));
        var progress = Math.Clamp((double)(total - State.RemainingCount) / total, 0.12, 1.0);
        root.Children.Add(UiPrimitives.ProgressBar(p, progress, p.Moss, heightPx: 7));

        var cardPad = layout.IsCompactPhone ? 22 : 30;
        var cardMinHeight = layout.IsCompactPhone ? 268 : 344;
        var flashInner = new Div
        {
            Style = $"padding: {cardPad}px; display: flex; flex-direction: column; justify-content: space-between; gap: 18px; flex: 1; width: 100%; box-sizing: border-box;"
        };

        // 上半部：居中水彩胶囊 + 轻轻浮动的水彩小插画 + 居中醒目问题
        var frontArea = new Div { Style = "display: flex; flex-direction: column; align-items: center; gap: 13px; width: 100%;" };
        frontArea.Children.Add(UiPrimitives.Badge(p, AppStrings.Get("review.card_front_label"), UiTone.Info, centered: true));
        frontArea.Children.Add(new ArcLivingFloat
        {
            MotionLevel = MotionLevel,
            Mode = LivingFloatMode.GentleBob,
            AmplitudePx = 3f,
            PeriodSeconds = 5.0,
            Child = WatercolorIllustrations.CourseCoverArt(p, sizePx: layout.IsCompactPhone ? 74 : 90)
        });
        frontArea.Children.Add(new Text(UiPrimitives.CleanInlineMarkdown(card.Front))
        {
            Style = $"font-size: {(layout.IsCompactPhone ? 18 : 23)}px; font-weight: 700; color: {p.Ink}; text-align: center; line-height: 1.45;"
        });
        flashInner.Children.Add(frontArea);

        // 下半部：柔线分隔 + 居中解答
        var backArea = new Div
        {
            Style = $"padding-top: 18px; border-top: 1px solid {p.DividerSoft}; display: flex; flex-direction: column; align-items: center; gap: 10px; width: 100%;"
        };
        if (State.ShowingBack)
        {
            backArea.Children.Add(UiPrimitives.Badge(p, AppStrings.Get("review.card_back_label"), UiTone.Success, centered: true));
            backArea.Children.Add(new Text(UiPrimitives.FormatMathDisplay(UiPrimitives.CleanInlineMarkdown(card.Back)))
            {
                Style = $"font-size: {(layout.IsCompactPhone ? 16 : 20)}px; font-weight: 700; color: {p.MossText}; text-align: center; line-height: 1.5;"
            });
        }
        else
        {
            backArea.Children.Add(new Text(AppStrings.Get("review.flip_hint"))
            {
                Style = $"font-size: 13px; color: {p.MutedInk}; text-align: center;"
            });
        }

        if (layout.IsTouchLayout)
        {
            backArea.Children.Add(new Text(AppStrings.Get("review.touch_gesture_hint"))
            {
                Style = $"font-size: 11px; color: {p.MutedInk}; text-align: center;"
            });
        }

        flashInner.Children.Add(backArea);

        var flash = new Div
        {
            Class = "lf-flashcard",
            Style = $"min-height: {cardMinHeight}px; border-radius: {UiDesignTokens.RadiusLg + 12}px; background-color: {p.ReadingPaper}; background-image: {p.FlashcardGradient}; backdrop-filter: blur(14px); border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowHero}; overflow: hidden; display: flex; flex-direction: column; cursor: pointer; width: 100%; box-sizing: border-box;",
            OnPointerDown = ev => _pointerDownPos = (ev.Position.X, ev.Position.Y),
            OnPointerUp = ev =>
            {
                if (_pointerDownPos is not { } start)
                {
                    return;
                }

                _pointerDownPos = null;
                var action = ReviewGestureController.Evaluate(start.X, start.Y, ev.Position.X, ev.Position.Y, State.ShowingBack);
                if (action == ReviewGestureAction.Flip)
                {
                    State.Flip();
                    OnStateChanged?.Invoke();
                }
                else if (ReviewGestureController.ToFsrsRating(action) is { } rating)
                {
                    OnRate?.Invoke(rating);
                }
            },
            Children =
            {
                new Div { Style = $"height: 4px; width: 100%; background: linear-gradient(90deg, {p.Indigo} 0%, {p.Moss} 52%, {p.Ochre} 100%);" },
                new ArcSpringStage
                {
                    TransitionKey = $"{card.Id}:{State.ShowingBack}",
                    MotionLevel = MotionLevel,
                    SpringPreset = ArcSpring.Snappy,
                    SlideDistancePx = 8f,
                    Style = "flex: 1; display: flex; flex-direction: column; width: 100%;",
                    Child = flashInner
                }
            }
        };
        root.Children.Add(flash);

        // 底部动作栏：翻面前单个主翻转按钮；翻面后为 4 列严格等宽带弹簧浮起与图标的评分卡
        if (!State.ShowingBack)
        {
            root.Children.Add(UiPrimitives.Button(
                p,
                layout,
                ResponsiveLayoutStyle.AdaptLabelForInputMode(layout, AppStrings.Get("review.flip")),
                UiButtonVariant.Primary,
                () => { State.Flip(); OnStateChanged?.Invoke(); },
                fullWidth: true,
                icon: UiIconKind.Refresh));
        }
        else
        {
            var ratingCols = layout.IsCompactPhone ? 2 : 4;
            var cleanLayout = layout with { ShowKeyboardShortcutHints = false };
            root.Children.Add(UiPrimitives.EqualGrid(ratingCols, 12,
            [
                RatingTile(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(cleanLayout, AppStrings.Get("review.again")), UiIconKind.Refresh, "1", UiTone.Danger, () => OnRate?.Invoke(1)),
                RatingTile(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(cleanLayout, AppStrings.Get("review.hard")), UiIconKind.Clock, "2", UiTone.Warning, () => OnRate?.Invoke(2)),
                RatingTile(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(cleanLayout, AppStrings.Get("review.good")), UiIconKind.Sprout, "3", UiTone.Success, () => OnRate?.Invoke(3)),
                RatingTile(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(cleanLayout, AppStrings.Get("review.easy")), UiIconKind.Rocket, "4", UiTone.Info, () => OnRate?.Invoke(4))
            ]));
        }

        return root;
    }

    private static Node RatingTile(ThemePalette p, AdaptiveLayoutProfile layout, string text, UiIconKind icon, string keyCap, UiTone tone, Action onClick)
    {
        var (bg, border, fg) = UiPrimitives.ResolveToneSurface(p, tone);
        var height = layout.IsTouchLayout ? 76 : 74;
        var topRow = new Div
        {
            Style = "display: flex; flex-direction: row; align-items: center; justify-content: center; gap: 7px; width: 100%;",
            Children = { WatercolorIllustrations.Icon(icon, fg, border, 22) }
        };
        if (layout.ShowKeyboardShortcutHints)
        {
            topRow.Children.Add(new Div
            {
                Style = $"width: 21px; height: 21px; border-radius: 6px; background-color: {p.CardGlass}; border: 1px solid {UiPrimitives.SoftHexBorder(border, 0.42)}; display: flex; align-items: center; justify-content: center;",
                Children = { new Text(keyCap) { Style = $"font-size: 11px; font-weight: 700; color: {fg};" } }
            });
        }

        var tileBg = UiPrimitives.SoftHexBorder(border, p.IsDark ? 0.18 : 0.12);
        return new Div
        {
            Class = "lf-rating-tile",
            Style = $"height: {height}px; padding: 9px 10px; border-radius: {UiDesignTokens.RadiusLg + 6}px; background-color: {tileBg}; backdrop-filter: blur(10px); border: 1px solid {UiPrimitives.SoftHexBorder(border, 0.34)}; box-shadow: {p.ShadowCard}; cursor: pointer; display: flex; flex-direction: column; align-items: center; justify-content: center; gap: 6px; box-sizing: border-box;",
            OnClick = _ => onClick(),
            Children =
            {
                topRow,
                new Text(text) { Style = $"font-size: 13px; font-weight: 700; color: {fg}; white-space: nowrap;" }
            }
        };
    }
}