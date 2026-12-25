using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// FSRS-6 闪卡复习页（M1.7）：翻转、1–4 评分、Z 撤销与自由复习。
/// </summary>
public sealed class ReviewView : Component
{
    public required ReviewSessionState State { get; init; }
    public required ThemePalette Palette { get; init; }
    public Action<int>? OnRate { get; init; }
    public Action? OnUndo { get; init; }
    public Action? OnFreeReview { get; init; }
    public Action? OnStateChanged { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };
        root.Children.Add(new Text(AppStrings.Format("review.title", State.RemainingCount)) { Style = $"font-size: 22px; font-weight: 700; color: {p.Ink};" });

        var card = State.CurrentCard;
        if (card is null)
        {
            var empty = new Div
            {
                Style = $"padding: 28px; border-radius: 12px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 12px;",
                Children =
                {
                    new Text(AppStrings.Get("review.empty_title")) { Style = $"font-size: 18px; font-weight: 600; color: {p.Ink};" },
                    new Text(AppStrings.Get("review.empty_desc")) { Style = $"font-size: 14px; color: {p.MutedInk};" },
                    Btn(p, AppStrings.Get("review.free_mode"), p.Indigo, () => OnFreeReview?.Invoke())
                }
            };
            root.Children.Add(empty);
            return root;
        }

        var flash = new Div
        {
            Style = $"padding: 32px; border-radius: 12px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 14px;",
            Children =
            {
                new Text(card.Front) { Style = $"font-size: 20px; font-weight: 600; color: {p.Ink};" },
                State.ShowingBack
                    ? new Text(card.Back) { Style = $"font-size: 16px; color: {p.Indigo};" }
                    : new Text(AppStrings.Get("review.flip_hint")) { Style = $"font-size: 13px; color: {p.MutedInk};" }
            }
        };
        root.Children.Add(flash);

        var actions = new Div { Style = "display: flex; flex-direction: row; gap: 8px; flex-wrap: wrap;" };
        actions.Children.Add(Btn(p, AppStrings.Get("review.flip"), p.Indigo, () => { State.Flip(); OnStateChanged?.Invoke(); }));
        if (State.ShowingBack)
        {
            actions.Children.Add(Btn(p, AppStrings.Get("review.again"), p.Cinnabar, () => OnRate?.Invoke(1)));
            actions.Children.Add(Btn(p, AppStrings.Get("review.hard"), p.Ochre, () => OnRate?.Invoke(2)));
            actions.Children.Add(Btn(p, AppStrings.Get("review.good"), p.Moss, () => OnRate?.Invoke(3)));
            actions.Children.Add(Btn(p, AppStrings.Get("review.easy"), p.Indigo, () => OnRate?.Invoke(4)));
        }

        if (State.CanUndo)
        {
            actions.Children.Add(Btn(p, AppStrings.Get("review.undo"), p.MutedInk, () => OnUndo?.Invoke()));
        }

        root.Children.Add(actions);
        return root;
    }

    private static Node Btn(ThemePalette p, string text, string bg, Action onClick) => new Div
    {
        Style = $"padding: 8px 14px; border-radius: 8px; background-color: {bg}; cursor: pointer;",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 13px; color: {p.Card};" } }
    };
}
