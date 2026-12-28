using AwAUI.Platform;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Core.Validation;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 新建课程与大纲确认视图（M1.6）：分段切换来源/规模档位、细线大纲清单、等宽权重步进与费用预估横幅。
/// </summary>
public sealed partial class NewCourseAndOutlineView : Component
{
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public required string ScaleTier { get; set; }
    public required bool TopicSeedMode { get; set; }
    public OutlineEditorState? Editor { get; set; }
    public int Revision { get; set; }
    public ISourcePageReader? SourceReader { get; init; }
    public string? CourseId { get; init; }
    public Action? OnEdit { get; init; }
    public Action? OnReplan { get; init; }
    public Action? OnReviewSources { get; set; }
    public decimal? InputPricePerMillion { get; init; }
    public decimal? OutputPricePerMillion { get; init; }
    public Action<string>? OnSelectScale { get; init; }
    public Action<bool>? OnToggleSeedMode { get; init; }
    public Action? OnCapturePhoto { get; init; }
    public string SeedText { get; set; } = string.Empty;
    public string? PastedText { get; set; }
    public string? WebAddress { get; set; }
    public Action<string>? OnPasteChanged { get; init; }
    public Action<string>? OnWebChanged { get; init; }
    public Action? OnTogglePaste { get; init; }
    public Action? OnToggleWeb { get; init; }
    public string ExamDate { get; set; } = string.Empty;
    public Action<string>? OnExamDateChanged { get; init; }
    public int? TargetDifficulty { get; set; }
    public Action<int?>? OnSelectDifficulty { get; init; }
    public IReadOnlyList<string> Files { get; set; } = [];
    public Action<string>? OnSeedChanged { get; init; }
    public Action? OnAddFile { get; init; }
    public Action<IReadOnlyList<string>>? OnDropFiles { get; init; }
    public bool Reading { get; set; }
    public Action<string>? OnRemoveFile { get; init; }
    public Action? OnProceedToReview { get; init; }
    public Action? OnApproveOutlineAndCook { get; init; }
    public Action<CourseCoverDraft>? OnGenerateCover { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var scale = CourseScaleProfile.Resolve(ScaleTier);
        var replan = Editor is not null && Editor.Scale != scale;
        var est = OutlineEstimateCalculator.Estimate(replan ? null : Editor?.Draft, ScaleTier, InputPricePerMillion, OutputPricePerMillion);
        var costText = est.PriceKnown
            ? AppStrings.Format("outline.cost_estimate", $"{est.EstimatedCost:F4}", est.EstimatedTokens.ToString("N0"))
            : AppStrings.Get("outline.cost_unknown");

        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };
        root.Children.Add(UiPrimitives.PageHeader(
            p,
            layout,
            Editor is null ? AppStrings.Get("new_course.title") : AppStrings.Get("outline.title"),
            AppStrings.Format("outline.scale_estimate", est.EstimatedExercises, est.EstimatedCards, est.EstimatedMinutes, costText),
            trailing: Editor is not null && OnReviewSources is { } review
                ? UiPrimitives.Button(p, layout, AppStrings.Get("outline.review_sources"), UiButtonVariant.Secondary, review) : null));

        var choices = new List<Node>();
        if (Editor is null)
        {
            choices.Add(UiPrimitives.AlignedRow(p, layout,
                AppStrings.Get("new_course.mode_files") + " / " + AppStrings.Get("new_course.mode_seed"), null,
                UiPrimitives.SegmentedControl(p, layout,
                [
                    new(AppStrings.Get("new_course.mode_files"), !TopicSeedMode, () => OnToggleSeedMode?.Invoke(false)),
                    new(AppStrings.Get("new_course.mode_seed"), TopicSeedMode, () => OnToggleSeedMode?.Invoke(true))
                ])));
            choices.Add(UiPrimitives.AlignedRow(p, layout, AppStrings.Get("new_course.exam_date"),
                AppStrings.Get("new_course.date_hint"), new Input
                {
                    AriaLabel = AppStrings.Get("new_course.exam_date"), Placeholder = "YYYY-MM-DD", Value = ExamDate,
                    Style = $"width:170px; padding:9px 12px; border:1px solid {p.Border}; border-radius:8px; color:{p.Ink}; background-color:{p.Paper};",
                    OnInput = ev => OnExamDateChanged?.Invoke(ev.Value ?? string.Empty)
                }));
            if (TopicSeedMode)
            {
                var levels = new List<UiSegmentItem>
                {
                    new(AppStrings.Get("new_course.auto"), TargetDifficulty is null, () => OnSelectDifficulty?.Invoke(null))
                };
                levels.AddRange(Enumerable.Range(1, 5).Select(i =>
                    new UiSegmentItem(i.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        TargetDifficulty == i, () => OnSelectDifficulty?.Invoke(i))));
                choices.Add(UiPrimitives.AlignedRow(p, layout, AppStrings.Get("new_course.difficulty"),
                    AppStrings.Get("new_course.levels"), UiPrimitives.SegmentedControl(p, layout, levels)));
            }
        }
        choices.Add(UiPrimitives.AlignedRow(p, layout, AppStrings.Get("new_course.scale"),
            AppStrings.Format("outline.quota", scale.Topics, scale.Lessons, scale.Blocks, scale.MinVisuals),
            UiPrimitives.SegmentedControl(p, layout, CourseScaleProfile.All.Select(s => new UiSegmentItem(
                AppStrings.Get("new_course.scale_" + s.Tier), s == scale, () => OnSelectScale?.Invoke(s.Tier))).ToList())));
        root.Children.Add(UiPrimitives.HairlineList(p, choices));

        if (Editor is null)
        {
            var nextActions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
            if (TopicSeedMode)
            {
                root.Children.Add(new TextArea
                {
                    Value = SeedText, Placeholder = AppStrings.Get("new_course.mode_seed"),
                    Style = $"min-height:120px; width:100%; padding:12px; border-radius:8px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border};",
                    OnInput = ev => OnSeedChanged?.Invoke(ev.Value ?? string.Empty)
                });
            }
            else
            {
                if (OnDropFiles is not null)
                {
                    root.OnDragEnter = AcceptFileDrag;
                    root.OnDragOver = AcceptFileDrag;
                    root.OnDrop = DropFiles;
                    root.Children.Add(new Div
                    {
                        Style = $"padding:20px; width:100%; border:1px dashed {p.Border}; border-radius:8px; background-color:{p.Card};",
                        Children = { new Text(AppStrings.Get("new_course.drop")) { Style = $"color:{p.MutedInk}; font-size:14px;" } }
                    });
                }
                foreach (var path in Files)
                    root.Children.Add(UiPrimitives.Button(p, layout, Path.GetFileName(path) + " ×", UiButtonVariant.Secondary,
                        () => OnRemoveFile?.Invoke(path)));
                nextActions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("new_course.mode_files"),
                    UiButtonVariant.Secondary, () => OnAddFile?.Invoke()));
                if (OnTogglePaste is not null)
                    nextActions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("new_course.paste"),
                        PastedText is null ? UiButtonVariant.Secondary : UiButtonVariant.TintInfo, OnTogglePaste));
                if (OnToggleWeb is not null)
                    nextActions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("new_course.web"),
                        WebAddress is null ? UiButtonVariant.Secondary : UiButtonVariant.TintInfo, OnToggleWeb));
                var style = $"width:100%; padding:10px 12px; border-radius:8px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border};";
                if (PastedText is not null)
                    root.Children.Add(new TextArea
                    {
                        Key = "paste", AriaLabel = AppStrings.Get("new_course.paste"), Placeholder = AppStrings.Get("new_course.paste"),
                        Value = PastedText, Style = "min-height:100px; " + style, OnInput = ev => OnPasteChanged?.Invoke(ev.Value ?? "")
                    });
                if (WebAddress is not null)
                {
                    root.Children.Add(new Input
                    {
                        Key = "web", AriaLabel = AppStrings.Get("new_course.web"), Placeholder = "https://",
                        Value = WebAddress, Style = style, OnInput = ev => OnWebChanged?.Invoke(ev.Value ?? "")
                    });
                    root.Children.Add(new Text(AppStrings.Get("new_course.web_hint")) { Style = $"color:{p.MutedInk}; font-size:13px;" });
                }
            }
            if (!TopicSeedMode && OnCapturePhoto is not null)
            {
                nextActions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("new_course.capture_photo"), UiButtonVariant.Secondary, () => OnCapturePhoto?.Invoke()));
            }

            nextActions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("new_course.to_review") + " →", UiButtonVariant.Primary, () => OnProceedToReview?.Invoke()));
            root.Children.Add(nextActions);
            return root;
        }

        if (replan)
        {
            root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("outline.replan_notice"), UiTone.Warning));
            root.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("outline.replan"), UiButtonVariant.Primary,
                () => OnReplan?.Invoke()));
        }
        else
        {
            root.Children.Add(new OutlineEditorView
            {
                Key = Editor, Editor = Editor, Layout = layout, Palette = p, Revision = Revision,
                Reader = SourceReader, CourseId = CourseId, OnEdit = OnEdit, OnApprove = OnApproveOutlineAndCook,
                OnGenerateCover = OnGenerateCover
            });
        }
        return root;
    }

    private void AcceptFileDrag(DragEvent e)
    {
        // Wayland 在进入和悬停时只发送格式占位，直到松手才实际从管道读取路径。
        if (!Reading && (e.Data.Files.Count != 0 || e.Data.Uris.Any(uri => uri.IsAbsoluteUri && uri.IsFile)))
            e.Effect = e.AllowedEffects & DragDropEffects.Copy;
    }

    private void DropFiles(DragEvent e)
    {
        if (Reading || OnDropFiles is null || (e.AllowedEffects & DragDropEffects.Copy) == 0) return;
        var comparison = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var paths = e.Data.Files.Select(file => file.Path)
            .Concat(e.Data.Uris.Where(uri => uri.IsAbsoluteUri && uri.IsFile && uri.IsLoopback &&
                uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0).Select(uri => uri.LocalPath))
            .OfType<string>().Where(path => Path.IsPathFullyQualified(path) && SourceFileFormats.SupportsPath(path) && File.Exists(path))
            .Select(Path.GetFullPath).Distinct(comparison).ToArray();
        if (paths.Length == 0) return;
        e.Effect = DragDropEffects.Copy;
        OnDropFiles(paths);
    }
}
