using AwA.Arc;
using AwA.Arc.Motion;
using AwAUI.Svg;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Layout;
using LearnFast.Core.Validation;
using LearnFast.Core.Diagrams;
using LearnFast.Core.Watercolor;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 灵动水彩绘本学习页：
/// 半透明温润画纸阅读面 + AwA.Arc 弹簧切步舞台 + 无硬框水彩单位圆插画与动画帧 + 会呼吸的小猫头鹰书童导师栏。
/// </summary>
public sealed class StudyView : Component
{
    public required StudyPageState State { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public ArcMotionLevel MotionLevel { get; init; } = ArcMotionLevel.Full;
    public TutorPageState? EmbeddedTutorState { get; init; }
    public Node? TutorPanel { get; init; }
    public Action? OnToggleTutor { get; init; }
    public bool ShowTutorSidebar { get; set; }
    public Action? OnStateChanged { get; init; }
    public Action<string>? OnOpenSideQuestion { get; init; }
    public Action? OnReadAloudStep { get; init; }
    public IReadOnlyList<TopicFilePayload> Lessons { get; init; } = [];
    public IReadOnlyList<ExerciseCardState> PracticeCards { get; init; } = [];
    public Action<ExerciseCardState>? OnAnswerFocus { get; init; }
    public Action<ExerciseCardState>? OnSubmitPractice { get; init; }
    public Action<string, string>? OnSelectLesson { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var totalSteps = Math.Max(1, State.Lesson.Steps.Count);
        var currentStep = Math.Clamp(State.CurrentStepIndex + 1, 1, totalSteps);
        var root = new Div { Style = $"display: flex; flex-direction: column; gap: {layout.SectionGapPx + 2}px; width: 100%;" };

        // 1. 去框化浮空学习题头（直接立于晴空与桦林之间，底缘以水墨游丝细线轻轻托住）
        var subBar = new Div
        {
            Style = $"padding: {(layout.IsCompactPhone ? "6px 2px 12px 2px" : "6px 4px 14px 4px")}; border-bottom: 1px solid {p.DividerSoft}; display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 12px; width: 100%; box-sizing: border-box;"
        };

        var leftMeta = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px; flex: 1; min-width: 180px;" };
        leftMeta.Children.Add(WatercolorIllustrations.IconBadge(UiIconKind.Book, p.IndigoTint, p.Indigo, p.Indigo, boxSizePx: 32, iconSizePx: 17, borderHex: p.Indigo));
        leftMeta.Children.Add(new Text(State.Lesson.Title)
        {
            Style = $"font-size: {(layout.IsCompactPhone ? 15 : 17)}px; font-weight: 700; color: {p.Ink};"
        });
        leftMeta.Children.Add(WatercolorIllustrations.StarRow(p, currentStep, totalSteps, starSizePx: 15));
        leftMeta.Children.Add(UiPrimitives.Badge(p, $"{currentStep} / {totalSteps}", UiTone.Info));
        subBar.Children.Add(leftMeta);

        var rightTools = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 8px;" };
        rightTools.Children.Add(UiPrimitives.SegmentedControl(p, layout,
        [
            new(AppStrings.Get("study.mode_guided"), State.Mode == StudyWalkMode.Guided, () => { State.Mode = StudyWalkMode.Guided; OnStateChanged?.Invoke(); }),
            new(AppStrings.Get("study.mode_free"), State.Mode == StudyWalkMode.Free, () => { State.Mode = StudyWalkMode.Free; OnStateChanged?.Invoke(); }),
            new(AppStrings.Get("study.mode_reading"), State.Mode == StudyWalkMode.Reading, () => { State.Mode = StudyWalkMode.Reading; OnStateChanged?.Invoke(); })
        ]));
        rightTools.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("study.read_aloud"), UiButtonVariant.Secondary, () => OnReadAloudStep?.Invoke(), compact: true, icon: UiIconKind.Speaker));
        rightTools.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("nav.tutor"), ShowTutorSidebar ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary, () =>
        {
            if (OnToggleTutor is not null) OnToggleTutor();
            else { ShowTutorSidebar = !ShowTutorSidebar; OnStateChanged?.Invoke(); }
        }, compact: true, icon: UiIconKind.Owl));
        subBar.Children.Add(rightTools);
        root.Children.Add(subBar);
        if (Lessons.Count > 0)
        {
            var choices = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
            foreach (var topic in Lessons)
            foreach (var lesson in topic.Lessons)
            {
                var active = topic.TopicId == State.Topic.TopicId && lesson.Id == State.Lesson.Id;
                choices.Children.Add(UiPrimitives.Button(p, layout, lesson.Title, active ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                    () => OnSelectLesson?.Invoke(topic.TopicId, lesson.Id), compact: true));
            }
            root.Children.Add(choices);
        }

        // 2. 主体双栏（宽屏左右顶齐，手机与竖屏平板纵向堆叠）
        var bodyRow = new Div
        {
            Style = $"display: flex; flex-direction: {(layout.UseTwoColumnStudySidebar ? "row" : "column")}; align-items: flex-start; gap: 20px; width: 100%;"
        };

        var mainColumn = new Div { Style = "flex: 1; min-width: 0; width: 100%; display: flex; flex-direction: column; gap: 14px;" };

        var blocks = State.Mode == StudyWalkMode.Reading
            ? State.Lesson.Steps.SelectMany(s => s).ToList()
            : State.CurrentBlocks;

        // 建立本页引用编号表（展示简洁编号 [1]/[2] 而非原始技术键 [cit_ref]）
        var citationIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var b in blocks)
        {
            foreach (var r in b.Refs)
            {
                if (!citationIndex.ContainsKey(r))
                {
                    citationIndex[r] = citationIndex.Count + 1;
                }
            }
        }

        var sheetPad = layout.IsCompactPhone ? 20 : 30;
        var sheet = new Div
        {
            Style = $"padding: {sheetPad}px; border-radius: {UiDesignTokens.RadiusLg + 8}px; background-color: {p.ReadingPaper}; backdrop-filter: blur(14px); border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: column; gap: 18px; width: 100%; box-sizing: border-box;"
        };

        for (var i = 0; i < blocks.Count; i++)
        {
            sheet.Children.Add(RenderEditorialBlock(p, layout, blocks[i], citationIndex));

        }

        mainColumn.Children.Add(new ArcSpringStage
        {
            TransitionKey = $"{State.CurrentStepIndex}:{State.Mode}",
            MotionLevel = MotionLevel,
            SpringPreset = ArcSpring.Gentle,
            SlideDistancePx = 10f,
            Child = sheet
        });

        // 底部无框浮空步进栏（轻盈落于湖岸留白处，取消多余底部矩形盒）
        if (State.Mode != StudyWalkMode.Reading)
        {
            var blocked = State.CurrentStepHasBlockingAsk;
            var footer = new Div
            {
                Style = $"padding: 10px 4px; display: flex; flex-direction: row; flex-wrap: wrap; justify-content: space-between; align-items: center; gap: 12px; width: 100%; box-sizing: border-box;"
            };

            footer.Children.Add(UiPrimitives.Button(
                p,
                layout,
                "← " + AppStrings.Get("study.prev_step"),
                UiButtonVariant.Secondary,
                () => { State.TryPrevStep(); OnStateChanged?.Invoke(); },
                enabled: State.CurrentStepIndex > 0));

            if (blocked)
            {
                footer.Children.Add(new Text(AppStrings.Get("study.ask_gate"))
                {
                    Style = $"font-size: 12px; font-weight: 600; color: {p.CinnabarText};"
                });
            }
            else
            {
                var dots = new Div { Style = "display: flex; flex-direction: row; align-items: center; gap: 8px;" };
                string[] dotColors = [p.Cinnabar, p.Indigo, p.Moss, p.Ochre, p.Lavender];
                for (var idx = 0; idx < totalSteps; idx++)
                {
                    var isCur = idx == State.CurrentStepIndex;
                    var dotColor = isCur ? dotColors[idx % dotColors.Length] : (idx < State.CurrentStepIndex ? p.Moss : p.BorderStrong);
                    dots.Children.Add(new Div
                    {
                        Style = $"width: {(isCur ? 24 : 8)}px; height: 8px; border-radius: 999px; background-color: {dotColor};"
                    });
                }

                footer.Children.Add(dots);
            }

            footer.Children.Add(UiPrimitives.Button(
                p,
                layout,
                AppStrings.Get("study.next_step") + " →",
                UiButtonVariant.Success,
                () => { State.TryNextStep(); OnStateChanged?.Invoke(); },
                enabled: !blocked && State.CurrentStepIndex < totalSteps - 1));

            mainColumn.Children.Add(footer);
        }

        bodyRow.Children.Add(mainColumn);

        // 3. 右侧「小导师与出处」检查器侧栏（会轻轻呼吸浮动的小猫头鹰对话气泡 + 柔和引用摘录）
        var hasInspector = State.ActiveCitation is not null || (ShowTutorSidebar && EmbeddedTutorState is not null);
        if (hasInspector)
        {
            var sideWidth = layout.UseTwoColumnStudySidebar
                ? $"width: {layout.StudySidebarWidthPx}px; flex-shrink: 0;"
                : "width: 100%;";
            var sidebar = new Div
            {
                Style = $"{sideWidth} display: flex; flex-direction: column; gap: 14px;"
            };

            if (State.ActiveCitation is { } cit)
            {
                var mascotBubble = new Div
                {
                    Style = $"padding: 13px; border-radius: 14px; background-color: {p.HeroWash}; background-image: {p.HeroGradient}; border: 1px solid {p.BorderSoft}; display: flex; flex-direction: row; align-items: center; gap: 11px;",
                    Children =
                    {
                        new ArcLivingFloat
                        {
                            MotionLevel = MotionLevel,
                            Mode = LivingFloatMode.GentleBob,
                            AmplitudePx = 2.6f,
                            PeriodSeconds = 4.6,
                            Child = WatercolorIllustrations.OwlMascot(p, sizePx: 48)
                        },
                        new Text(AppStrings.Get("study.tutor_cheer"))
                        {
                            Style = $"font-size: 13px; font-weight: 500; color: {p.Ink}; line-height: 1.5; flex: 1;"
                        }
                    }
                };

                sidebar.Children.Add(UiPrimitives.SectionCard(
                    p,
                    layout,
                    title: AppStrings.Get("study.tutor_tip_title"),
                    subtitle: AppStrings.Format("study.source_label", cit.SourceId, cit.Locator.Page ?? cit.Locator.Slide ?? 1),
                    headerRight: UiPrimitives.Button(p, layout, AppStrings.Get("common.collapse"), UiButtonVariant.Secondary, () => { State.ActiveCitationId = null; OnStateChanged?.Invoke(); }, compact: true),
                    children:
                    [
                        mascotBubble,
                        UiPrimitives.AccentCallout(
                            p.SurfaceSubtleGlass,
                            p.Indigo,
                            p.Border,
                            new Text(cit.Quote ?? AppStrings.Get("study.no_quote"))
                            {
                                Style = $"font-size: 13px; color: {p.Ink}; line-height: 1.6;"
                            })
                    ]));
            }

            if (ShowTutorSidebar && EmbeddedTutorState is not null)
            {
                sidebar.Children.Add(new Div
                {
                    Style = $"padding: 16px; border-radius: {UiDesignTokens.RadiusLg + 4}px; background-color: {p.CardGlass}; backdrop-filter: blur(10px); border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; box-sizing: border-box;",
                    Children =
                    {
                        TutorPanel ?? new TutorView
                        {
                            State = EmbeddedTutorState,
                            Palette = p,
                            Layout = layout,
                            OnStateChanged = OnStateChanged
                        }
                    }
                });
            }

            bodyRow.Children.Add(sidebar);
        }

        root.Children.Add(bodyRow);
        if (State.Mode != StudyWalkMode.Reading && !State.CurrentStepHasBlockingAsk)
        {
            var next = PracticeCards.FirstOrDefault(c => !State.ConceptState.UsedExerciseIds.Contains(c.Exercise.Id));
            if (State.ConceptState.NeedsReteach && next is not null)
            {
                var explanation = next.Exercise.Hints.FirstOrDefault() ?? State.Lesson.Steps.SelectMany(step => step)
                    .FirstOrDefault(block => block.Type == LearnFastDomainConstants.BlockTypes.Text)?.Markdown;
                root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("study.retry_concept") + " " + explanation, UiTone.Info));
            }
            else if (LearnFast.Core.Scheduling.ConceptMasteryTracker.IsMastered(State.ConceptState))
                root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("study.mastered"), UiTone.Success));
            foreach (var card in PracticeCards.OrderByDescending(c => State.ConceptState.NeedsReteach && c == next))
                root.Children.Add(ExerciseResponse.Practice(p, layout, card, c => OnSubmitPractice?.Invoke(c), () => OnStateChanged?.Invoke(), () => OnAnswerFocus?.Invoke(card)));
        }
        return root;
    }

    private Node RenderEditorialBlock(ThemePalette p, AdaptiveLayoutProfile layout, ContentBlockPayload b, IReadOnlyDictionary<string, int> citationIndex)
    {
        var section = new Div { Style = "display: flex; flex-direction: column; gap: 11px; width: 100%;" };

        switch (b.Type)
        {
            case LearnFastDomainConstants.BlockTypes.Heading:
                section.Children.Add(new Div
                {
                    Style = $"padding-bottom: 12px; border-bottom: 1px solid {p.DividerSoft}; display: flex; flex-direction: row; align-items: center; gap: 11px;",
                    Children =
                    {
                        WatercolorIllustrations.RedSealStamp(p, (State.CurrentStepIndex + 1).ToString("D2", System.Globalization.CultureInfo.InvariantCulture), solid: true, sizePx: 30),
                        new Text(UiPrimitives.CleanInlineMarkdown(b.Text))
                        {
                            Style = $"font-size: {(layout.IsCompactPhone ? 18 : 22)}px; font-weight: 700; color: {p.Ink}; line-height: 1.3;"
                        }
                    }
                });
                return section;

            case LearnFastDomainConstants.BlockTypes.Text:
                section.Children.Add(new Text(UiPrimitives.CleanInlineMarkdown(b.Markdown ?? b.Text))
                {
                    Style = $"font-size: 15px; color: {p.Ink}; line-height: 1.75;"
                });
                break;

            case LearnFastDomainConstants.BlockTypes.Callout:
            {
                var (tone, variantLabel, icon) = b.Variant switch
                {
                    "pitfall" => (UiTone.Warning, AppStrings.Get("study.callout_pitfall"), UiIconKind.Lightbulb),
                    "tip" => (UiTone.Info, AppStrings.Get("study.callout_tip"), UiIconKind.Sparkles),
                    _ => (UiTone.Success, AppStrings.Get("study.callout_key_point"), UiIconKind.Sprout)
                };
                var (tintBg, borderAccent, fg) = UiPrimitives.ResolveToneSurface(p, tone);
                var rawTitle = (b.Title ?? string.Empty).Trim();
                var titleText = string.IsNullOrEmpty(rawTitle) || string.Equals(rawTitle, variantLabel, StringComparison.OrdinalIgnoreCase)
                    ? variantLabel
                    : $"{variantLabel} · {rawTitle}";

                var titleRow = new Div
                {
                    Style = "display: flex; flex-direction: row; align-items: center; gap: 6px;",
                    Children =
                    {
                        WatercolorIllustrations.Icon(icon, fg, borderAccent, 16),
                        new Text(titleText) { Style = $"font-size: 13px; font-weight: 700; color: {fg};" }
                    }
                };
                section.Children.Add(UiPrimitives.AccentCallout(
                    tintBg,
                    borderAccent,
                    p.Border,
                    titleRow,
                    new Text(UiPrimitives.CleanInlineMarkdown(b.Markdown)) { Style = $"font-size: 14px; color: {p.Ink}; line-height: 1.6;" }));
                break;
            }

            case LearnFastDomainConstants.BlockTypes.Formula:
            {
                var prettyFormula = UiPrimitives.FormatMathDisplay(b.Latex);
                var formulaNodes = new List<Node>
                {
                    new Text(prettyFormula) { Style = $"font-size: 20px; font-weight: 700; color: {p.Indigo}; letter-spacing: 0.4px;" }
                };
                if (!string.IsNullOrWhiteSpace(b.SpokenText))
                {
                    formulaNodes.Add(new Text(b.SpokenText)
                    {
                        Style = $"font-size: 13px; color: {p.MutedInk};"
                    });
                }

                section.Children.Add(UiPrimitives.AccentCallout(p.IndigoTint, p.Indigo, p.Border, formulaNodes.ToArray()));
                break;
            }

            case LearnFastDomainConstants.BlockTypes.Diagram:
            case LearnFastDomainConstants.BlockTypes.FunctionPlot:
            {
                var plot = b.Type == LearnFastDomainConstants.BlockTypes.FunctionPlot;
                var svg = plot
                    ? LessonContent.ValidPlot(b) ? BuiltinWatercolorObjects.RenderFunctionPlotSvg(b.Expression!, b.XMin!.Value, b.XMax!.Value, p.ModeId) : null
                    : b.Kind switch
                    {
                        LearnFastDomainConstants.AssetSourceKinds.Builtin when b.Variant == "unit_circle" => BuiltinWatercolorObjects.RenderUnitCircleSvg(p.ModeId),
                        LearnFastDomainConstants.AssetSourceKinds.Primitives when LessonContent.ResolveDiagram(b) is { } spec =>
                            DiagramSerializer.RenderToSvg(spec, BuiltinWatercolorObjects.ToCorePalette(p.ModeId)),
                        LearnFastDomainConstants.AssetSourceKinds.Svg => LessonContent.ValidSvg(b),
                        _ => null
                    };
                var fallback = AppStrings.Format("study.unknown_block", b.Type);
                section.Children.Add(svg is null ? new Text(b.Title ?? fallback) { Style = $"color:{p.MutedInk};" }
                    : RenderVisualFrame(p, b.Title ?? AppStrings.Get(plot ? "study.default_plot_title" : "study.default_diagram_title"),
                        svg, layout.IsCompactPhone ? 250 : 340, 200, fallback));
                break;
            }

            case LearnFastDomainConstants.BlockTypes.Ask:
            {
                var askBox = new Div
                {
                    Style = $"padding: 20px; border-radius: 16px; background-color: {p.HeroWash}; background-image: {p.HeroGradient}; border: 1px solid {UiPrimitives.SoftHexBorder(p.Ochre, 0.42)}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: column; gap: 14px;"
                };
                var badgeTitle = AppStrings.Get("study.default_ask_title");
                var promptText = UiPrimitives.CleanInlineMarkdown(b.Prompt ?? badgeTitle).Trim();
                if (promptText.StartsWith(badgeTitle, StringComparison.OrdinalIgnoreCase))
                {
                    var trimmed = promptText[badgeTitle.Length..].TrimStart(':', '：', '—', '-', ' ');
                    if (!string.IsNullOrEmpty(trimmed))
                    {
                        promptText = trimmed;
                    }
                }

                askBox.Children.Add(new Div
                {
                    Style = "display: flex; flex-direction: row; align-items: center; gap: 10px;",
                    Children =
                    {
                        WatercolorIllustrations.IconBadge(UiIconKind.Lightbulb, p.OchreTint, p.OchreText, p.Ochre, boxSizePx: 34, iconSizePx: 19, borderHex: p.Ochre),
                        new Text(promptText)
                        {
                            Style = $"font-size: 15px; font-weight: 700; color: {p.Ink}; flex: 1;"
                        }
                    }
                });

                var options = (b.Options ?? [])
                    .Select((opt, i) => UiPrimitives.Button(p, layout, opt, UiButtonVariant.Secondary, () => { State.AnswerAsk(b, i); OnStateChanged?.Invoke(); }, fullWidth: true))
                    .ToList();
                if (options.Count > 0)
                {
                    var optCols = layout.IsCompactPhone ? 1 : (options.Count == 3 ? 3 : 2);
                    askBox.Children.Add(UiPrimitives.EqualGrid(optCols, 10, options));
                }

                if (State.AnswerFor(b) is { } result)
                    askBox.Children.Add(UiPrimitives.AlertBanner(p, result.Feedback ?? result.Outcome,
                        result.Score == 1 ? UiTone.Success : UiTone.Warning));
                section.Children.Add(askBox);
                break;
            }

            case LearnFastDomainConstants.BlockTypes.Film:
            {
                var frame = State.EvaluateFilmFrame(b, MotionLevel != ArcMotionLevel.Full);
                var lastFrame = Math.Max(1, State.FilmLength(b) - 1);
                var scene = b.Scenes is { Count: > 0 } ? b.Scenes[Math.Clamp(frame.SceneIndex, 0, b.Scenes.Count - 1)] : null;
                var filmBox = new Div
                {
                    Style = $"padding: 18px; border-radius: 16px; background-color: {p.SurfaceSubtleGlass}; border: 1px solid {p.BorderSoft}; display: flex; flex-direction: column; align-items: center; gap: 12px;"
                };
                filmBox.Children.Add(new Div
                {
                    Style = "display: flex; flex-direction: row; justify-content: space-between; align-items: center; width: 100%; gap: 8px;",
                    Children =
                    {
                        new Text(b.Title ?? string.Empty) { Style = $"font-size: 15px; font-weight: 700; color: {p.Ink};" },
                        UiPrimitives.Badge(p, $"{frame.SceneIndex + 1} · {frame.GlobalFrame}f", UiTone.Info)
                    }
                });

                if (WatercolorIllustrations.FilmFrameArt(p, b, frame, widthPx: layout.IsCompactPhone ? 250 : 300,
                    heightPx: layout.IsCompactPhone ? 184 : 218) is { } frameArt) filmBox.Children.Add(frameArt);

                if (scene is not null)
                {
                    filmBox.Children.Add(new Text($"{scene.Title} · {scene.Caption}") { Style = $"font-size: 13px; color: {p.Ink}; text-align: center; line-height: 1.5;" });
                }

                filmBox.Children.Add(new AwAUI.Controls.Slider
                {
                    Minimum = 0, Maximum = lastFrame, SmallChange = 1, Value = frame.GlobalFrame,
                    ValueChanged = value =>
                    {
                        State.FilmStepPageMode = true;
                        State.FilmGlobalFrame = (int)Math.Round(value);
                        OnStateChanged?.Invoke();
                    }
                });
                var filmCtrl = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; justify-content: center; gap: 8px;" };
                filmCtrl.Children.Add(UiPrimitives.Button(p, layout, State.FilmStepPageMode ? AppStrings.Get("study.film_play") : AppStrings.Get("study.film_pages"), UiButtonVariant.Primary, () => { State.FilmStepPageMode = !State.FilmStepPageMode; OnStateChanged?.Invoke(); }, compact: true, icon: UiIconKind.Play));
                filmCtrl.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("study.film_next_frames"), UiButtonVariant.Secondary, () => { State.FilmGlobalFrame = Math.Min(lastFrame, frame.GlobalFrame + (State.FilmStepPageMode
                    ? frame.SceneTotalFrames - frame.SceneLocalFrame : WatercolorFilmClock.Fps)); OnStateChanged?.Invoke(); }, compact: true));
                filmCtrl.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("study.film_reset"), UiButtonVariant.Ghost, () => { State.FilmGlobalFrame = 0; OnStateChanged?.Invoke(); }, compact: true, icon: UiIconKind.Refresh));
                filmBox.Children.Add(filmCtrl);
                section.Children.Add(filmBox);
                break;
            }

            default:
                section.Children.Add(new Text(AppStrings.Format("study.unknown_block", b.Type))
                {
                    Style = $"font-size: 12px; color: {p.MutedInk};"
                });
                break;
        }

        // 用干净的圆润数字书签胶囊 [1] 替代原始技术 ID [cit_ref]
        if (b.Refs.Count > 0 || (OnOpenSideQuestion is not null && !string.IsNullOrWhiteSpace(b.Markdown ?? b.Prompt)))
        {
            var refRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 7px;" };
            foreach (var r in b.Refs)
            {
                var isSelected = string.Equals(State.ActiveCitationId, r, StringComparison.Ordinal);
                var num = citationIndex.TryGetValue(r, out var n) ? n : 1;
                refRow.Children.Add(new Div
                {
                    Class = "lf-pill-chip",
                    Style = $"height: 25px; padding: 0 10px; border-radius: 999px; background-color: {(isSelected ? p.Indigo : p.IndigoTint)}; border: 1px solid {(isSelected ? p.Indigo : UiPrimitives.SoftHexBorder(p.Indigo))}; cursor: pointer; display: flex; flex-direction: row; align-items: center; gap: 4px;",
                    OnClick = _ => { State.ActiveCitationId = r; OnStateChanged?.Invoke(); },
                    Children =
                    {
                        WatercolorIllustrations.Icon(UiIconKind.Book, isSelected ? p.TextOnAccent : p.Indigo, isSelected ? p.TextOnAccent : p.Indigo, 12),
                        new Text($"[{num}]") { Style = $"font-size: 11px; font-weight: 700; color: {(isSelected ? p.TextOnAccent : p.Indigo)};" }
                    }
                });
            }

            var excerpt = UiPrimitives.CleanInlineMarkdown(b.Markdown ?? b.Text ?? b.Prompt).Trim();
            if (!string.IsNullOrEmpty(excerpt) && OnOpenSideQuestion is not null)
            {
                refRow.Children.Add(new Div
                {
                    Class = "lf-pill-chip",
                    Style = $"height: 25px; padding: 0 10px; border-radius: 999px; background-color: {p.LavenderTint}; border: 1px solid {UiPrimitives.SoftHexBorder(p.Lavender)}; cursor: pointer; display: flex; flex-direction: row; align-items: center; gap: 4px;",
                    OnClick = _ =>
                    {
                        ShowTutorSidebar = true;
                        OnOpenSideQuestion(excerpt.Length > 120 ? excerpt[..120] : excerpt);
                        OnStateChanged?.Invoke();
                    },
                    Children =
                    {
                        WatercolorIllustrations.Icon(UiIconKind.Owl, p.LavenderText, p.Lavender, 12),
                        new Text(AppStrings.Get("tutor.tab_side")) { Style = $"font-size: 11px; font-weight: 600; color: {p.LavenderText};" }
                    }
                });
            }

            section.Children.Add(refRow);
        }

        return section;
    }

    private static Node RenderVisualFrame(ThemePalette p, string title, string svgMarkup, int widthPx, int heightPx, string fallbackSummary)
    {
        var frame = new Div
        {
            Style = $"padding: 16px; border-radius: 16px; background-color: {p.SurfaceSubtleGlass}; border: 1px solid {p.BorderSoft}; display: flex; flex-direction: column; align-items: center; gap: 10px;"
        };
        frame.Children.Add(new Text(title) { Style = $"font-size: 14px; font-weight: 700; color: {p.Ink}; align-self: flex-start;" });

        if (SvgDocument.TryParse(svgMarkup, out var doc, out _) && doc is not null)
        {
            frame.Children.Add(new Svg(doc) { Width = widthPx, Height = heightPx });
        }
        else
        {
            frame.Children.Add(new Text(fallbackSummary) { Style = $"font-size: 12px; color: {p.MutedInk};" });
        }

        return frame;
    }
}
