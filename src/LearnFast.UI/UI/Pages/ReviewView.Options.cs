using System.Globalization;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.Core.Scheduling;

namespace LearnFast.App.UI.Pages;

/// <summary>复习队列的课程切换、每日额度和自由复习入口。输入中的草稿不改变调度。</summary>
public sealed partial class ReviewView
{
    private string? _limitText;
    private string? _freeText;
    private bool _invalidCount;
    private bool _chooseCourse;

    private Node ReviewSummary()
    {
        var p = Palette;
        var column = new Div { Style = "display:flex; flex-direction:column; gap:8px; width:100%;" };
        var row = Row();
        if (!string.IsNullOrWhiteSpace(CourseTitle))
            row.Children.Add(new Text(CourseTitle) { Style = $"font-size:14px; font-weight:700; color:{p.Ink};" });
        if (Library.Count > 1)
            row.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(_chooseCourse ? "common.collapse" : "review.switch"),
                UiButtonVariant.Ghost, () => { _chooseCourse = !_chooseCourse; Invalidate(); }, compact: true));
        if (State.IsFree)
            row.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("review.back_daily"), UiButtonVariant.Secondary, () =>
            {
                var now = DateTimeOffset.UtcNow;
                State.LoadDailyQueue(now, CourseWorkspace.LocalDate(now));
                OnStateChanged?.Invoke();
            }, compact: true));
        row.Children.Add(UiPrimitives.Badge(p, AppStrings.Format("review.summary", State.StudiedToday, State.DailyLimit,
            DailyPlanScheduler.ReviewMinutes(State.RemainingCount)), UiTone.Info));
        column.Children.Add(row);

        if (_chooseCourse)
        {
            var choices = Row();
            foreach (var item in Library)
                choices.Children.Add(UiPrimitives.Button(p, Layout, item.Manifest.Title, UiButtonVariant.Secondary,
                    () => OnChooseCourse?.Invoke(item.Manifest.Id), compact: true));
            column.Children.Add(choices);
        }
        if (State.NextDueUtc is { } due && !State.IsFree)
            column.Children.Add(new Text(AppStrings.Format("review.next_due", due.ToLocalTime().ToString("g", CultureInfo.CurrentCulture)))
                { Style = $"font-size:13px; color:{p.MutedInk};" });
        return column;
    }

    private Node ReviewOptions()
    {
        var p = Palette;
        if (State.CardCatalog.Count == 0) return new Div();
        var options = new Div { Style = "display:flex; flex-direction:column; gap:8px; width:100%;" };
        var row = Row();
        _limitText ??= State.DailyLimit.ToString(CultureInfo.InvariantCulture);
        _freeText ??= Math.Min(State.CardCatalog.Count, 10).ToString(CultureInfo.InvariantCulture);
        AddCount("review.limit", _limitText, v => _limitText = v, "review.set_limit", 0, n => OnDailyLimit?.Invoke(n));
        AddCount("review.free_count", _freeText, v => _freeText = v, "review.free_mode", 1, n =>
        {
            State.StartFreeReview(n);
            OnStateChanged?.Invoke();
        });
        options.Children.Add(row);
        options.Children.Add(new Text(AppStrings.Format("review.free_hint", State.CardCatalog.Count))
            { Style = $"font-size:12px; line-height:1.45; color:{p.MutedInk};" });
        if (_invalidCount) options.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("review.invalid_count"), UiTone.Warning));
        return options;

        void AddCount(string label, string value, Action<string> change, string button, int minimum, Action<int> apply)
        {
            var group = Row();
            var title = AppStrings.Get(label);
            group.Children.Add(new Text(title) { Style = $"font-size:13px; color:{p.Ink};" });
            group.Children.Add(new Input
            {
                Key = label, AriaLabel = title, Value = value,
                Style = $"width:68px; padding:8px; border-radius:8px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border};",
                OnInput = ev => { value = ev.Value ?? ""; change(value); }
            });
            group.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(button), UiButtonVariant.Secondary, () =>
            {
                _invalidCount = !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < minimum;
                if (!_invalidCount) apply(count);
                Invalidate();
            }, compact: true));
            row.Children.Add(group);
        }
    }

    private static Div Row() => new() { Style = "display:flex; flex-direction:row; align-items:center; flex-wrap:wrap; gap:9px;" };
}
