using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Layout;
using LearnFast.Core.Watercolor;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 水彩风学习页（M1.7）：三种走法、8 类内容块、「先猜一猜」阻塞下一步、8 FPS 双模式水彩动画播放器与引用摘录侧栏。
/// </summary>
public sealed class StudyView : Component
{
    public required StudyPageState State { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public TutorPageState? EmbeddedTutorState { get; init; }
    public bool ShowTutorSidebar { get; set; }
    public Action? OnStateChanged { get; init; }
    public Action<string>? OnOpenSideQuestion { get; init; }
    public Action? OnReadAloudStep { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx}px;" };

        // 顶部栏：课标题 + 三种走法切换 + 步号进度（手机/平板自动换行）
        var top = new Div
        {
            Style = $"display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 8px; padding: {layout.CardPaddingPx}px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border};"
        };
        top.Children.Add(new Text(AppStrings.Format("study.step_progress", State.Lesson.Title, State.CurrentStepIndex + 1, Math.Max(1, State.Lesson.Steps.Count)))
        {
            Style = $"font-size: {(layout.IsCompactPhone ? 15 : 16)}px; font-weight: 700; color: {p.Ink};"
        });

        var modeRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 6px;" };
        modeRow.Children.Add(ModePill(p, layout, AppStrings.Get("study.mode_guided"), State.Mode == StudyWalkMode.Guided, () => { State.Mode = StudyWalkMode.Guided; OnStateChanged?.Invoke(); }));
        modeRow.Children.Add(ModePill(p, layout, AppStrings.Get("study.mode_free"), State.Mode == StudyWalkMode.Free, () => { State.Mode = StudyWalkMode.Free; OnStateChanged?.Invoke(); }));
        modeRow.Children.Add(ModePill(p, layout, AppStrings.Get("study.mode_reading"), State.Mode == StudyWalkMode.Reading, () => { State.Mode = StudyWalkMode.Reading; OnStateChanged?.Invoke(); }));
        modeRow.Children.Add(ModePill(p, layout, AppStrings.Get("nav.tutor"), ShowTutorSidebar, () => { ShowTutorSidebar = !ShowTutorSidebar; OnStateChanged?.Invoke(); }));
        modeRow.Children.Add(ModePill(p, layout, AppStrings.Get("study.read_aloud"), false, () => OnReadAloudStep?.Invoke()));
        top.Children.Add(modeRow);
        root.Children.Add(top);

        // 主体：横屏平板/桌面左右双栏，手机与竖屏平板堆叠展示引用/导师抽屉
        var bodyRow = new Div { Style = $"display: flex; flex-direction: {(layout.UseTwoColumnStudySidebar ? "row" : "column")}; gap: {layout.SectionGapPx}px;" };
        var contentCol = new Div { Style = "flex: 1; display: flex; flex-direction: column; gap: 12px;" };

        var blocks = State.Mode == StudyWalkMode.Reading
            ? State.Lesson.Steps.SelectMany(s => s).ToList()
            : State.CurrentBlocks;

        foreach (var block in blocks)
        {
            contentCol.Children.Add(RenderBlock(p, block));
        }

        bodyRow.Children.Add(contentCol);

        if (State.ActiveCitation is { } cit)
        {
            var citWidth = layout.UseTwoColumnStudySidebar ? $"width: {Math.Min(260, layout.StudySidebarWidthPx)}px;" : "width: 100%;";
            bodyRow.Children.Add(new Div
            {
                Style = $"{citWidth} padding: 14px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Indigo}; display: flex; flex-direction: column; gap: 8px;",
                Children =
                {
                    new Text(AppStrings.Get("study.citations_title")) { Style = $"font-size: 13px; font-weight: 600; color: {p.Indigo};" },
                    new Text(AppStrings.Format("study.source_label", cit.SourceId, cit.Locator.Page ?? cit.Locator.Slide ?? 1)) { Style = $"font-size: 12px; color: {p.MutedInk};" },
                    new Text(cit.Quote ?? AppStrings.Get("study.no_quote")) { Style = $"font-size: 13px; color: {p.Ink};" },
                    Btn(p, layout, AppStrings.Get("common.collapse"), p.MutedInk, () => { State.ActiveCitationId = null; OnStateChanged?.Invoke(); })
                }
            });
        }

        if (ShowTutorSidebar && EmbeddedTutorState is not null)
        {
            var tutorWidth = layout.UseTwoColumnStudySidebar ? $"width: {layout.StudySidebarWidthPx}px;" : "width: 100%;";
            bodyRow.Children.Add(new Div
            {
                Style = $"{tutorWidth} padding: 12px; border-radius: 10px; background-color: {p.Paper}; border: 1px solid {p.Indigo}; display: flex; flex-direction: column; gap: 8px;",
                Children =
                {
                    new TutorView
                    {
                        State = EmbeddedTutorState,
                        Palette = p,
                        Layout = layout,
                        OnStateChanged = OnStateChanged
                    }
                }
            });
        }

        root.Children.Add(bodyRow);

        // 底部步进控制条（分步模式下 ask 未答时阻塞下一步）
        if (State.Mode != StudyWalkMode.Reading)
        {
            var blocked = State.CurrentStepHasBlockingAsk;
            var footer = new Div
            {
                Style = $"padding: 10px {layout.CardPaddingPx}px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 8px;"
            };
            footer.Children.Add(Btn(p, layout, AppStrings.Get("study.prev_step"), p.MutedInk, () => { State.TryPrevStep(); OnStateChanged?.Invoke(); }));
            if (blocked)
            {
                footer.Children.Add(new Text(AppStrings.Get("study.ask_gate")) { Style = $"font-size: 12px; color: {p.Cinnabar};" });
            }

            footer.Children.Add(Btn(p, layout, AppStrings.Get("study.next_step"), blocked ? p.MutedInk : p.Moss, () => { State.TryNextStep(); OnStateChanged?.Invoke(); }));
            root.Children.Add(footer);
        }

        return root;
    }

    private Node RenderBlock(ThemePalette p, ContentBlockPayload b)
    {
        var card = new Div
        {
            Style = $"padding: 14px 16px; border-radius: 10px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 8px;"
        };

        switch (b.Type)
        {
            case LearnFastDomainConstants.BlockTypes.Heading:
                card.Children.Add(new Text(b.Text ?? string.Empty) { Style = $"font-size: 18px; font-weight: 700; color: {p.Ink};" });
                break;
            case LearnFastDomainConstants.BlockTypes.Text:
                card.Children.Add(new Text(b.Markdown ?? b.Text ?? string.Empty) { Style = $"font-size: 14px; color: {p.Ink};" });
                break;
            case LearnFastDomainConstants.BlockTypes.Callout:
                card.Children.Add(new Text($"[{b.Variant ?? "key_point"}] {b.Title}") { Style = $"font-size: 13px; font-weight: 600; color: {p.Ochre};" });
                card.Children.Add(new Text(b.Markdown ?? string.Empty) { Style = $"font-size: 13px; color: {p.Ink};" });
                break;
            case LearnFastDomainConstants.BlockTypes.Formula:
                card.Children.Add(new Text(b.Latex ?? string.Empty) { Style = $"font-size: 15px; font-weight: 600; color: {p.Indigo};" });
                if (!string.IsNullOrWhiteSpace(b.SpokenText))
                {
                    card.Children.Add(new Text(AppStrings.Format("study.spoken_slot", b.SpokenText)) { Style = $"font-size: 11px; color: {p.MutedInk};" });
                }

                break;
            case LearnFastDomainConstants.BlockTypes.Diagram:
                var svg = BuiltinWatercolorObjects.RenderUnitCircleSvg(p.ModeId);
                card.Children.Add(new Text(b.Title ?? AppStrings.Get("study.default_diagram_title")) { Style = $"font-size: 13px; font-weight: 600; color: {p.Ink};" });
                card.Children.Add(new Text(AppStrings.Format("study.diagram_summary", svg.Length, p.ModeId)) { Style = $"font-size: 11px; color: {p.MutedInk};" });
                break;
            case LearnFastDomainConstants.BlockTypes.FunctionPlot:
                var plotSvg = BuiltinWatercolorObjects.RenderFunctionPlotSvg("sin(x)", -Math.PI, Math.PI, p.ModeId);
                card.Children.Add(new Text(b.Title ?? AppStrings.Get("study.default_plot_title")) { Style = $"font-size: 13px; font-weight: 600; color: {p.Ink};" });
                card.Children.Add(new Text(AppStrings.Format("study.plot_summary", plotSvg.Length)) { Style = $"font-size: 11px; color: {p.MutedInk};" });
                break;
            case LearnFastDomainConstants.BlockTypes.Ask:
                card.Children.Add(new Text(b.Prompt ?? AppStrings.Get("study.default_ask_title")) { Style = $"font-size: 14px; font-weight: 600; color: {p.Indigo};" });
                var optRow = new Div { Style = "display: flex; flex-direction: row; gap: 8px; flex-wrap: wrap;" };
                foreach (var opt in b.Options ?? [])
                {
                    optRow.Children.Add(Btn(p, Layout, opt, p.Indigo, () => { State.AnswerAsk(); OnStateChanged?.Invoke(); }));
                }

                card.Children.Add(optRow);
                break;
            case LearnFastDomainConstants.BlockTypes.Film:
                var frame = State.EvaluateFilmFrame(b);
                var scene = b.Scenes is { Count: > 0 } ? b.Scenes[Math.Clamp(frame.SceneIndex, 0, b.Scenes.Count - 1)] : null;
                card.Children.Add(new Text(AppStrings.Format("study.film_header", b.Title ?? string.Empty, frame.SceneIndex + 1, frame.GlobalFrame))
                {
                    Style = $"font-size: 14px; font-weight: 600; color: {p.Ink};"
                });
                card.Children.Add(new Text($"{scene?.Title}: {scene?.Caption}") { Style = $"font-size: 13px; color: {p.MutedInk};" });
                var filmCtrl = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
                filmCtrl.Children.Add(Btn(p, Layout, State.FilmStepPageMode ? AppStrings.Get("study.film_play") : AppStrings.Get("study.film_pages"), p.Indigo, () => { State.FilmStepPageMode = !State.FilmStepPageMode; OnStateChanged?.Invoke(); }));
                filmCtrl.Children.Add(Btn(p, Layout, AppStrings.Get("study.film_next_frames"), p.Ochre, () => { State.FilmGlobalFrame += WatercolorFilmClock.Fps; OnStateChanged?.Invoke(); }));
                filmCtrl.Children.Add(Btn(p, Layout, AppStrings.Get("study.film_reset"), p.MutedInk, () => { State.FilmGlobalFrame = 0; OnStateChanged?.Invoke(); }));
                card.Children.Add(filmCtrl);
                break;
            default:
                // 未知未来块温和占位，不阻塞前后内容块。
                card.Children.Add(new Text(AppStrings.Format("study.unknown_block", b.Type)) { Style = $"font-size: 12px; color: {p.MutedInk};" });
                break;
        }

        if (b.Refs.Count > 0 || !string.IsNullOrWhiteSpace(b.Markdown ?? b.Text ?? b.Prompt))
        {
            var refRow = new Div { Style = "display: flex; flex-direction: row; gap: 6px; align-items: center;" };
            foreach (var r in b.Refs)
            {
                refRow.Children.Add(new Div
                {
                    Style = $"padding: 2px 6px; border-radius: 4px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer;",
                    OnClick = _ => { State.ActiveCitationId = r; OnStateChanged?.Invoke(); },
                    Children = { new Text($"[{r}]") { Style = $"font-size: 11px; color: {p.Indigo};" } }
                });
            }

            var excerpt = (b.Markdown ?? b.Text ?? b.Prompt ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(excerpt) && OnOpenSideQuestion is not null)
            {
                refRow.Children.Add(new Div
                {
                    Style = $"padding: 2px 6px; border-radius: 4px; background-color: {p.Paper}; border: 1px solid {p.Border}; cursor: pointer;",
                    OnClick = _ =>
                    {
                        ShowTutorSidebar = true;
                        OnOpenSideQuestion(excerpt.Length > 120 ? excerpt[..120] : excerpt);
                        OnStateChanged?.Invoke();
                    },
                    Children = { new Text(AppStrings.Get("tutor.tab_side")) { Style = $"font-size: 11px; color: {p.MutedInk};" } }
                });
            }

            card.Children.Add(refRow);
        }

        return card;
    }

    private static Node ModePill(ThemePalette p, AdaptiveLayoutProfile layout, string text, bool active, Action onClick) => new Div
    {
        Style = $"{ResponsiveLayoutStyle.PillMetrics(layout)} border-radius: 6px; cursor: pointer; background-color: {(active ? p.Indigo : p.Paper)}; border: 1px solid {(active ? p.Indigo : p.Border)};",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {(active ? p.Card : p.Ink)};" } }
    };

    private static Node Btn(ThemePalette p, AdaptiveLayoutProfile layout, string text, string bg, Action onClick) => new Div
    {
        Style = $"{ResponsiveLayoutStyle.ButtonMetrics(layout, compact: true)} border-radius: 6px; background-color: {bg}; cursor: pointer;",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 12px; color: {p.Card};" } }
    };
}
