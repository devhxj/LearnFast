using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Phase3;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 三期 M3.1 / M3.2 综合工作区视图：Moodle/Canvas 只读同步、跨课程学习日历、Markdown/Anki 导出与个人 FSRS-6 参数拟合。
/// </summary>
public sealed class Phase3WorkspaceView : Component
{
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public IReadOnlyList<CalendarEventPayload> CalendarEvents { get; init; } = [];
    public FsrsFitResultPayload? FitResult { get; init; }
    public string? StatusMessage { get; init; }
    public Action<string>? OnSyncLms { get; init; }
    public Action? OnExportIcs { get; init; }
    public Action? OnExportMarkdown { get; init; }
    public Action? OnExportExam { get; init; }
    public Action? OnExportAnki { get; init; }
    public Action? OnImportCsv { get; init; }
    public Action? OnFitFsrs { get; init; }
    public Action? OnResetFsrs { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };
        root.Children.Add(new Text(AppStrings.Get("phase3.title")) { Style = $"font-size: 20px; font-weight: 700; color: {p.Ink};" });

        // 1. LMS Read-Only Sync
        var lmsRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        lmsRow.Children.Add(Btn(p, "Moodle · " + AppStrings.Get("phase3.lms_sync"), p.Indigo, () => OnSyncLms?.Invoke("moodle")));
        lmsRow.Children.Add(Btn(p, "Canvas · " + AppStrings.Get("phase3.lms_sync"), p.Moss, () => OnSyncLms?.Invoke("canvas")));
        root.Children.Add(Card(p, AppStrings.Get("phase3.lms_heading"), lmsRow));

        // 2. Study Calendar
        var calChildren = new List<Node>();
        if (CalendarEvents.Count == 0)
        {
            calChildren.Add(new Text(AppStrings.Get("phase3.calendar_empty")) { Style = $"font-size: 12px; color: {p.MutedInk};" });
        }
        else
        {
            foreach (var ev in CalendarEvents.Take(10))
            {
                calChildren.Add(new Text($"{ev.LocalDate} · [{ev.Kind}] {ev.Title} ({ev.Count})") { Style = $"font-size: 12px; color: {p.Ink};" });
            }
        }

        calChildren.Add(Btn(p, AppStrings.Get("phase3.calendar_export_ics"), p.Indigo, () => OnExportIcs?.Invoke()));
        root.Children.Add(Card(p, AppStrings.Format("phase3.calendar_heading", CalendarEvents.Count), calChildren.ToArray()));

        // 3. Export & Anki
        var expRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        expRow.Children.Add(Btn(p, AppStrings.Get("phase3.export_md"), p.Indigo, () => OnExportMarkdown?.Invoke()));
        expRow.Children.Add(Btn(p, AppStrings.Get("phase3.export_exam"), p.Ochre, () => OnExportExam?.Invoke()));
        expRow.Children.Add(Btn(p, AppStrings.Get("phase3.export_anki"), p.Moss, () => OnExportAnki?.Invoke()));
        expRow.Children.Add(Btn(p, AppStrings.Get("phase3.import_csv"), p.MutedInk, () => OnImportCsv?.Invoke()));
        root.Children.Add(Card(p, AppStrings.Get("phase3.export_heading"), expRow));

        // 4. FSRS-6 Personal Parameter Fitting
        var fsrsChildren = new List<Node>();
        if (FitResult is not null)
        {
            fsrsChildren.Add(new Text(AppStrings.Format("phase3.fsrs_summary", FitResult.SampleCount, FitResult.MinRequiredSamples, $"{FitResult.LossBefore:F4}", $"{FitResult.LossAfter:F4}"))
            {
                Style = $"font-size: 12px; color: {p.Indigo};"
            });
        }

        var fsrsRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
        fsrsRow.Children.Add(Btn(p, AppStrings.Get("phase3.fsrs_fit"), p.Indigo, () => OnFitFsrs?.Invoke()));
        fsrsRow.Children.Add(Btn(p, AppStrings.Get("phase3.fsrs_reset"), p.MutedInk, () => OnResetFsrs?.Invoke()));
        fsrsChildren.Add(fsrsRow);
        root.Children.Add(Card(p, AppStrings.Get("phase3.fsrs_heading"), fsrsChildren.ToArray()));

        if (!string.IsNullOrWhiteSpace(StatusMessage))
        {
            root.Children.Add(new Div
            {
                Style = $"padding: 10px 14px; border-radius: 8px; background-color: {p.Card}; border: 1px solid {p.Indigo};",
                Children = { new Text(StatusMessage) { Style = $"font-size: 12px; color: {p.Ink};" } }
            });
        }

        return root;
    }

    private static Node Card(ThemePalette p, string title, params Node[] items)
    {
        var box = new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;",
            Children = { new Text(title) { Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};" } }
        };
        foreach (var item in items)
        {
            box.Children.Add(item);
        }

        return box;
    }

    private static Node Btn(ThemePalette p, string text, string bg, Action onClick) => new Div
    {
        Style = $"padding: 6px 12px; border-radius: 6px; background-color: {bg}; cursor: pointer;",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {p.Card};" } }
    };
}
