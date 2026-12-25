using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// FSRS-6 闪卡复习页（M1.7）：翻转、1–4 评分、Z 撤销与自由复习（触控端自动放大按钮并隐藏键鼠快捷键后缀）。
/// </summary>
public sealed class ReviewView : Component
{
    private (double X, double Y)? _pointerDownPos;

    public required ReviewSessionState State { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action<int>? OnRate { get; init; }
    public Action? OnUndo { get; init; }
    public Action? OnFreeReview { get; init; }
    public Action? OnStateChanged { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx}px;" };
        root.Children.Add(new Text(AppStrings.Format("review.title", State.RemainingCount)) { Style = $"font-size: {layout.HeadingFontSizePx}px; font-weight: 700; color: {p.Ink};" });

        var card = State.CurrentCard;
        if (card is null)
        {
            var empty = new Div
            {
                Style = $"padding: {(layout.IsCompactPhone ? 18 : 28)}px; border-radius: 12px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 12px;",
                Children =
                {
                    new Text(AppStrings.Get("review.empty_title")) { Style = $"font-size: 18px; font-weight: 600; color: {p.Ink};" },
                    new Text(AppStrings.Get("review.empty_desc")) { Style = $"font-size: 14px; color: {p.MutedInk};" },
                    Btn(p, layout, AppStrings.Get("review.free_mode"), p.Indigo, () => OnFreeReview?.Invoke())
                }
            };
            root.Children.Add(empty);
            return root;
        }

        var flash = new Div
        {
            Style = $"padding: {(layout.IsCompactPhone ? 18 : 32)}px; border-radius: 12px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 14px; cursor: pointer;",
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
                new Text(card.Front) { Style = $"font-size: {(layout.IsCompactPhone ? 18 : 20)}px; font-weight: 600; color: {p.Ink};" },
                State.ShowingBack
                    ? new Text(card.Back) { Style = $"font-size: 16px; color: {p.Indigo};" }
                    : new Text(AppStrings.Get("review.flip_hint")) { Style = $"font-size: 13px; color: {p.MutedInk};" }
            }
        };
        if (layout.IsTouchLayout)
        {
            flash.Children.Add(new Text(AppStrings.Get("review.touch_gesture_hint")) { Style = $"font-size: 11px; color: {p.MutedInk};" });
        }

        root.Children.Add(flash);

        var actions = new Div { Style = "display: flex; flex-direction: row; gap: 8px; flex-wrap: wrap;" };
        actions.Children.Add(Btn(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(layout, AppStrings.Get("review.flip")), p.Indigo, () => { State.Flip(); OnStateChanged?.Invoke(); }));
        if (State.ShowingBack)
        {
            actions.Children.Add(Btn(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(layout, AppStrings.Get("review.again")), p.Cinnabar, () => OnRate?.Invoke(1)));
            actions.Children.Add(Btn(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(layout, AppStrings.Get("review.hard")), p.Ochre, () => OnRate?.Invoke(2)));
            actions.Children.Add(Btn(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(layout, AppStrings.Get("review.good")), p.Moss, () => OnRate?.Invoke(3)));
            actions.Children.Add(Btn(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(layout, AppStrings.Get("review.easy")), p.Indigo, () => OnRate?.Invoke(4)));
        }

        if (State.CanUndo)
        {
            actions.Children.Add(Btn(p, layout, ResponsiveLayoutStyle.AdaptLabelForInputMode(layout, AppStrings.Get("review.undo")), p.MutedInk, () => OnUndo?.Invoke()));
        }

        root.Children.Add(actions);
        return root;
    }

    private static Node Btn(ThemePalette p, AdaptiveLayoutProfile layout, string text, string bg, Action onClick) => new Div
    {
        Style = $"{ResponsiveLayoutStyle.ButtonMetrics(layout)} border-radius: 8px; background-color: {bg}; cursor: pointer;{(layout.IsCompactPhone ? " flex: 1; min-width: 120px;" : string.Empty)}",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 13px; color: {p.Card};" } }
    };
}
