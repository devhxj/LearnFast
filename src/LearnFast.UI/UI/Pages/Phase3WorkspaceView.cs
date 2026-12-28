using AwAUI.UI;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Phase3;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 三期 M3.1 / M3.2 综合工作区视图：统一等高动作组、细线日历清单与参数拟合卡片。
/// </summary>
public sealed partial class Phase3WorkspaceView : Component
{
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public IReadOnlyList<CalendarEventPayload> CalendarEvents { get; init; } = [];
    public double? PersonalDecay { get; init; }
    public FsrsFitResultPayload? FitResult { get; init; }
    public string? StatusMessage { get; init; }
    public Action<string, string>? OnBrowseLms { get; init; }
    public Action<string, string>? OnSyncLms { get; init; }
    public Action? OnExportIcs { get; init; }
    public Action? OnExportMarkdown { get; init; }
    public Action? OnExportExam { get; set; }
    public Action? OnExportExamWithAnswers { get; set; }
    public Action? OnExportAnki { get; init; }
    public Action? OnExportCsv { get; init; }
    public Action? OnImportCsv { get; init; }
    public Action? OnFitFsrs { get; init; }
    public Action? OnResetFsrs { get; init; }

    private string _url = string.Empty;

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };
        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("phase3.title")));

        var field = new Input
        {
            Style = $"padding:10px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border}; width:100%;",
            Value = _url, OnInput = ev => _url = ev.Value ?? string.Empty
        };
        var lmsRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
        lmsRow.Children.Add(UiPrimitives.Button(p, layout, "Moodle · " + AppStrings.Get("phase3.lms_sync"), UiButtonVariant.Primary, () => OnSyncLms?.Invoke(LearnFast.Contracts.LearnFastDomainConstants.LmsPlatforms.Moodle, _url)));
        lmsRow.Children.Add(UiPrimitives.Button(p, layout, "Canvas · " + AppStrings.Get("phase3.lms_sync"), UiButtonVariant.Secondary, () => OnSyncLms?.Invoke(LearnFast.Contracts.LearnFastDomainConstants.LmsPlatforms.Canvas, _url)));
        if (OnBrowseLms is not null)
        {
            lmsRow.Children.Add(UiPrimitives.Button(p, layout, "Moodle · " + AppStrings.Get("phase3.login"), UiButtonVariant.Secondary,
                () => OnBrowseLms(LearnFast.Contracts.LearnFastDomainConstants.LmsPlatforms.Moodle, _url)));
            lmsRow.Children.Add(UiPrimitives.Button(p, layout, "Canvas · " + AppStrings.Get("phase3.login"), UiButtonVariant.Secondary,
                () => OnBrowseLms(LearnFast.Contracts.LearnFastDomainConstants.LmsPlatforms.Canvas, _url)));
        }
        root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("phase3.lms_heading"), subtitle: AppStrings.Get("action.lms_url"), children: [field, lmsRow]));

        // 2. Study Calendar
        if (CalendarEvents.Count == 0)
        {
            root.Children.Add(UiPrimitives.SectionCard(
                p,
                layout,
                title: AppStrings.Format("phase3.calendar_heading", 0),
                headerRight: UiPrimitives.Button(p, layout, AppStrings.Get("phase3.calendar_export_ics"), UiButtonVariant.Secondary, () => OnExportIcs?.Invoke(), compact: true),
                children: [new Text(AppStrings.Get("phase3.calendar_empty")) { Style = $"font-size: 13px; color: {p.MutedInk};" }]));
        }
        else
        {
            var calRows = CalendarEvents.Take(10).Select<CalendarEventPayload, Node>(ev =>
                UiPrimitives.AlignedRow(
                    p,
                    layout,
                    ev.Title,
                    ev.LocalDate,
                    new Div
                    {
                        Style = "display: flex; flex-direction: row; align-items: center; gap: 6px;",
                        Children =
                        {
                            UiPrimitives.Badge(p, ev.Kind, UiTone.Info),
                            UiPrimitives.Badge(p, ev.Count.ToString(System.Globalization.CultureInfo.InvariantCulture), UiTone.Neutral)
                        }
                    })).ToList();
            root.Children.Add(UiPrimitives.SectionListCard(
                p,
                layout,
                title: AppStrings.Format("phase3.calendar_heading", CalendarEvents.Count),
                subtitle: null,
                headerRight: UiPrimitives.Button(p, layout, AppStrings.Get("phase3.calendar_export_ics"), UiButtonVariant.Secondary, () => OnExportIcs?.Invoke(), compact: true),
                rows: calRows));
        }

        // 3. Export & Anki
        var expRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
        expRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("phase3.export_md"), UiButtonVariant.Primary, () => OnExportMarkdown?.Invoke()));
        if (OnExportExam is not null)
            expRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("phase3.export_exam"), UiButtonVariant.Secondary, OnExportExam));
        if (OnExportExamWithAnswers is not null)
            expRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("phase3.export_exam_key"), UiButtonVariant.Secondary, OnExportExamWithAnswers));
        expRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("phase3.export_csv"), UiButtonVariant.Secondary, () => OnExportCsv?.Invoke()));
        expRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("phase3.export_anki"), UiButtonVariant.Secondary, () => OnExportAnki?.Invoke()));
        expRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("phase3.import_csv"), UiButtonVariant.Secondary, () => OnImportCsv?.Invoke()));
        root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("phase3.export_heading"), children: [expRow]));

        // 4. FSRS-6 Personal Parameter Fitting
        var fsrsChildren = new List<Node>
        {
            UiPrimitives.Badge(p, PersonalDecay is { } decay ? AppStrings.Format("phase3.fsrs_personal", $"{decay:F4}")
                : AppStrings.Get("phase3.fsrs_default"), PersonalDecay.HasValue ? UiTone.Success : UiTone.Info)
        };
        if (FitResult is not null)
        {
            fsrsChildren.Add(UiPrimitives.AlertBanner(
                p,
                FitResult.Succeeded
                    ? AppStrings.Format("phase3.fsrs_summary", FitResult.SampleCount, FitResult.MinRequiredSamples, $"{FitResult.LossBefore:F4}", $"{FitResult.LossAfter:F4}")
                    : AppStrings.Format("phase3.fsrs_insufficient", FitResult.SampleCount, FitResult.MinRequiredSamples),
                FitResult.Succeeded ? UiTone.Info : UiTone.Warning));
        }

        var fsrsRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
        fsrsRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("phase3.fsrs_fit"), UiButtonVariant.Primary, () => OnFitFsrs?.Invoke()));
        fsrsRow.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("phase3.fsrs_reset"), UiButtonVariant.Secondary, () => OnResetFsrs?.Invoke()));
        fsrsChildren.Add(fsrsRow);
        root.Children.Add(UiPrimitives.SectionCard(p, layout, title: AppStrings.Get("phase3.fsrs_heading"), children: fsrsChildren.ToArray()));

        if (!string.IsNullOrWhiteSpace(StatusMessage))
        {
            root.Children.Add(UiPrimitives.AlertBanner(p, StatusMessage, UiTone.Info));
        }

        return root;
    }
}
