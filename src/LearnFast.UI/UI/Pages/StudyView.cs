using AwA.Arc;
using AwA.Arc.Motion;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Layout;
using LearnFast.Core.Scheduling;
using LearnFast.Core.Validation;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 灵动水彩绘本学习页：
/// 半透明温润画纸阅读面 + AwA.Arc 弹簧切步舞台 + 无硬框水彩单位圆插画与动画帧 + 会呼吸的小猫头鹰书童导师栏。
/// </summary>
public sealed partial class StudyView : Component
{
    // AwAUI 的 init 属性变化会卸载整个子树。可更新的题池和回调不能成为身份的一部分，
    // 例如连续两次 Build 捕获的委托实例不同，点击输入框后的首次刷新也必须保留光标。
    public required StudyPageState State { get; init; }
    public LearnFast.Core.Abstractions.PagePreviewPixels? Cover { get; set; }
    public LearnFast.Core.Abstractions.ISourcePageReader? SourceReader { get; init; }
    public required ThemePalette Palette { get; init; }
    /// <summary>同一课节的进度版本。更换 State 时重建视图，进度或尺寸变化保留输入焦点。</summary>
    public int Revision { get; set; }
    public double ReadingHeight { get; set; } = LearnFast.Contracts.App.UiThemePayload.DefaultLineHeight;
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public ArcMotionLevel MotionLevel { get; init; } = ArcMotionLevel.Full;
    public TutorPageState? EmbeddedTutorState { get; init; }
    public Node? TutorPanel { get; set; }
    public Action? OnToggleTutor { get; set; }
    public bool ShowTutorSidebar { get; set; }
    public Action? OnStateChanged { get; set; }
    public Action<string>? OnOpenSideQuestion { get; set; }
    public Action? OnReadAloudStep { get; set; }
    public bool ReadingAloud { get; set; }
    public Action? OnStopReading { get; set; }
    public CourseWorkspace? Course { get; set; }
    public IReadOnlyList<TopicMasteryStatPayload> Stats { get; set; } = [];
    public Action? OnOverview { get; set; }
    private bool _showMap;
    public IReadOnlyList<ExerciseCardState> PracticeCards { get; set; } = [];
    public ExerciseCardState? Recommended { get; set; }
    public Action? OnReference { get; set; }
    public Action? OnNextVariant { get; set; }
    public Action<ExerciseCardState>? OnAssisted { get; set; }
    public Action<ExerciseCardState>? OnAnswerFocus { get; set; }
    public Action<ElementNode, ExerciseCardState>? BindAnswer { get; set; }
    public bool CanGradeWithModel { get; set; }
    public Action<ExerciseCardState>? OnSubmitPractice { get; set; }
    public Action<ExerciseCardState>? OnAskHint { get; set; }
    public Action<ExercisePayload, LearnFast.Core.Abstractions.GradingResult>? OnAnsweredQuestion { get; set; }
    public Action<string, string?>? OnSelectLesson { get; set; }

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
            new(AppStrings.Get("study.mode_guided"), State.Mode == StudyWalkMode.Guided, () => { OnStopReading?.Invoke(); State.Mode = StudyWalkMode.Guided; OnStateChanged?.Invoke(); }),
            new(AppStrings.Get("study.mode_free"), State.Mode == StudyWalkMode.Free, () => { OnStopReading?.Invoke(); State.Mode = StudyWalkMode.Free; OnStateChanged?.Invoke(); }),
            new(AppStrings.Get("study.mode_reading"), State.Mode == StudyWalkMode.Reading, () => { OnStopReading?.Invoke(); State.Mode = StudyWalkMode.Reading; OnStateChanged?.Invoke(); })
        ]));
        rightTools.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(ReadingAloud ? "source.stop_audio" : "study.read_aloud"),
            UiButtonVariant.Secondary, () => { if (ReadingAloud) OnStopReading?.Invoke(); else OnReadAloudStep?.Invoke(); },
            compact: true, icon: UiIconKind.Speaker));
        if (OnReference is not null)
            rightTools.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("study.reference"), UiButtonVariant.Secondary, OnReference, compact: true));
        rightTools.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("nav.tutor"), ShowTutorSidebar ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary, () =>
        {
            OnToggleTutor?.Invoke();
        }, compact: true, icon: UiIconKind.Owl));
        subBar.Children.Add(rightTools);
        root.Children.Add(subBar);
        if (Course is not null)
        {
            var navigation = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px;" };
            navigation.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(_showMap ? "course.hide_map" : "course.map"),
                UiButtonVariant.Secondary, () => { _showMap = !_showMap; Invalidate(); }, compact: true));
            if (OnOverview is not null)
                navigation.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("course.overview"), UiButtonVariant.Secondary,
                    OnOverview, compact: true));
            root.Children.Add(navigation);
        }

        // 2. 主体双栏（宽屏左右顶齐，手机与竖屏平板纵向堆叠）
        var bodyRow = new Div
        {
            Style = $"display: flex; flex-direction: {(layout.UseTwoColumnStudySidebar ? "row" : "column")}; align-items: flex-start; gap: 20px; width: 100%;"
        };

        var hasInspector = State.ActiveCitation is not null || (ShowTutorSidebar && EmbeddedTutorState is not null);
        if (_showMap && Course is { } course)
        {
            // 导师和出处占用右栏时将目录放在正文之前，避免挤窄题面。
            var beside = layout.UseTwoColumnStudySidebar && !hasInspector;
            var map = new Div
            {
                Key = "course-map",
                Style = beside ? $"width:{layout.StudySidebarWidthPx}px; flex-shrink:0;" : "width:100%;",
                Children =
                {
                    new CourseMapView { Course = course, Stats = Stats, Palette = p, Layout = layout, OnSelect = OnSelectLesson, Revision = Revision }
                }
            };
            (beside ? bodyRow : root).Children.Add(map);
        }

        var mainColumn = new Div { Style = "flex: 1; min-width: 0; width: 100%; display: flex; flex-direction: column; gap: 14px;" };

        var blocks = State.Mode == StudyWalkMode.Reading
            ? State.Lesson.Steps.SelectMany(s => s).ToList()
            : State.VisibleBlocks;

        // 建立本页引用编号表（展示简洁编号 [1]/[2] 而非原始技术键 [cit_ref]）
        var citationIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var b in blocks)
        {
            foreach (var r in b.Refs ?? [])
            {
                if (!string.IsNullOrWhiteSpace(r) && !citationIndex.ContainsKey(r))
                {
                    citationIndex[r] = citationIndex.Count + 1;
                }
            }
        }

        var sheetPad = layout.IsCompactPhone ? 20 : 30;
        var sheet = new Div
        {
            Style = $"padding: {sheetPad}px; border-radius: {UiDesignTokens.RadiusLg + 8}px; background-color: {p.ReadingPaper}; {p.BackdropBlur(14)} border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; display: flex; flex-direction: column; gap: 18px; width: 100%; box-sizing: border-box;"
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
                () => { OnStopReading?.Invoke(); State.TryPrevStep(); OnStateChanged?.Invoke(); },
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
                () => { OnStopReading?.Invoke(); State.TryNextStep(); OnStateChanged?.Invoke(); },
                enabled: !blocked && State.CurrentStepIndex < totalSteps - 1));

            mainColumn.Children.Add(footer);
        }

        if (Course is not null && (State.Mode == StudyWalkMode.Reading || currentStep == totalSteps && !State.CurrentStepHasBlockingAsk))
            mainColumn.Children.Add(BuildSummary(Course));

        bodyRow.Children.Add(mainColumn);

        // 3. 右侧栏可并排核对原始资料和导师对话。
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
                sidebar.Children.Add(new SourceCitationView
                {
                    Key = (State.Manifest.Id, State.ActiveCitationId),
                    Reader = SourceReader, CourseId = State.Manifest.Id, Citation = cit,
                    Layout = layout, Palette = p,
                    OnClose = () => { State.ActiveCitationId = null; OnStateChanged?.Invoke(); }
                });
            }

            if (ShowTutorSidebar && EmbeddedTutorState is not null)
            {
                sidebar.Children.Add(new Div
                {
                    Style = $"padding: 16px; border-radius: {UiDesignTokens.RadiusLg + 4}px; background-color: {p.CardGlass}; {p.BackdropBlur(10)} border: 1px solid {p.BorderSoft}; box-shadow: {p.ShadowCard}; box-sizing: border-box;",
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
            var guided = State.Mode == StudyWalkMode.Guided;
            var next = guided ? Recommended : null;
            var mastered = ConceptMasteryTracker.IsMastered(State.ConceptState);
            if (guided && State.ConceptState.NeedsReteach && next is not null)
            {
                // 不用下一题的提示讲解上一题，避免把带提示的解答当成独立首答，也不提前展示后续步骤。
                var explanation = State.VisibleBlocks
                    .FirstOrDefault(block => block.Type == LearnFastDomainConstants.BlockTypes.Text)?.Markdown;
                root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("study.retry_concept") + " " + explanation, UiTone.Info));
            }
            else if (guided && mastered)
                root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("study.mastered"), UiTone.Success));
            if (guided && !mastered && currentStep == totalSteps)
            {
                if (State.ConceptState.PassedUnchecked)
                    root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("study.unchecked"), UiTone.Info));
                else root.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(next is null ? "study.complete_unchecked" : "study.skip_check"),
                    UiButtonVariant.Secondary, () => { State.SkipCheck(); OnStateChanged?.Invoke(); }));
            }
            if (OnNextVariant is not null)
                root.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("study.variant"), UiButtonVariant.Secondary, OnNextVariant));
            foreach (var card in PracticeCards.OrderByDescending(c => c == next))
            {
                if (card == next) root.Children.Add(new Text(AppStrings.Get("study.recommended")) { Style = $"color:{p.MossText}; font-weight:600;" });
                // 解析预览仅影响本页，逐字编辑不应触发保存学习进度。换题时按题卡身份隔离编辑状态。
                var practice = ExerciseResponse.Practice(p, layout, card, c => OnSubmitPractice?.Invoke(c), Invalidate,
                    () => OnAnswerFocus?.Invoke(card), OnAskHint is null ? null : () => OnAskHint(card),
                    () => OnAssisted?.Invoke(card), CanGradeWithModel, keyboard: BindAnswer is not null);
                practice.Key = card;
                if (practice is ElementNode owner) BindAnswer?.Invoke(owner, card);
                root.Children.Add(practice);
                if (card.AttemptsUsed > 0 && card.Exercise.Refs.Count > 0)
                    root.Children.Add(new CitationLinks
                    {
                        Key = (card, "refs"), Manifest = State.Manifest, References = card.Exercise.Refs,
                        Reader = SourceReader, Palette = p, Layout = layout
                    });
            }
        }
        return root;
    }

    /// <summary>小结只摘用本课内容和已判对的题干，不展开答案、后续课文或尚未解锁的提示。</summary>
    private Node BuildSummary(CourseWorkspace course)
    {
        var p = Palette;
        var items = new List<Node>();
        var points = State.Lesson.Steps.SelectMany(step => step)
            .Where(block => block.Type is LearnFastDomainConstants.BlockTypes.Callout or
                LearnFastDomainConstants.BlockTypes.Text or LearnFastDomainConstants.BlockTypes.Heading)
            .OrderBy(block => block.Type switch
            {
                LearnFastDomainConstants.BlockTypes.Callout => 0,
                LearnFastDomainConstants.BlockTypes.Text => 1,
                _ => 2
            })
            .Select(block => UiPrimitives.CleanInlineMarkdown(block.Markdown ?? block.Text))
            .Where(text => !string.IsNullOrWhiteSpace(text)).Distinct(StringComparer.Ordinal).Take(3);
        foreach (var text in points)
            items.Add(new Text("• " + text) { Style = $"font-size:14px; line-height:1.5; color:{p.Ink};" });

        var correct = State.CorrectQuestions(PracticeCards).ToArray();
        items.Add(new Text(AppStrings.Format("course.correct", correct.Length)) { Style = $"color:{p.MossText}; font-weight:600;" });
        foreach (var question in correct)
            items.Add(new Text(question.Prompt) { Style = $"font-size:13px; color:{p.Ink};" });
        if (course.NextLesson() is { } next)
        {
            var uncheckedLesson = State.Mode == StudyWalkMode.Guided && !State.ConceptState.PassedUnchecked
                && !ConceptMasteryTracker.IsMastered(State.ConceptState);
            if (uncheckedLesson)
                items.Add(new Text(AppStrings.Get("course.skip_notice")) { Style = $"font-size:13px; color:{p.MutedInk};" });
            items.Add(UiPrimitives.Button(p, Layout, AppStrings.Format("course.next", next.Title), UiButtonVariant.Success, () =>
            {
                if (uncheckedLesson) State.SkipCheck();
                OnSelectLesson?.Invoke(next.TopicId, next.LessonId);
            }, wrapLabel: true));
        }
        else
        {
            items.Add(new Text(AppStrings.Get("course.up_to_date")) { Style = $"color:{p.MutedInk};" });
            if (OnOverview is not null)
                items.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("course.overview"), UiButtonVariant.Primary, OnOverview));
        }
        return UiPrimitives.SectionCard(p, Layout, AppStrings.Get("course.summary"), children: [.. items]);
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
                    Style = $"font-size: 15px; color: {p.Ink}; line-height: {UiDesignTokens.ReadingLineHeight(ReadingHeight)};"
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
                    new Text(UiPrimitives.CleanInlineMarkdown(b.Markdown)) { Style = $"font-size: 14px; color: {p.Ink}; line-height: {UiDesignTokens.ReadingLineHeight(ReadingHeight)};" }));
                break;
            }

            case LearnFastDomainConstants.BlockTypes.Formula:
            {
                var formulaNodes = new List<Node> { FormulaView.Build(b.Latex, p) };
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
                section.Children.Add(new LessonVisualView
                {
                    Key = (State.Manifest.Id, b), Block = b, Manifest = State.Manifest, SourceReader = SourceReader,
                    Layout = layout, Palette = p, OnAsk = OnOpenSideQuestion
                });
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

                var question = State.AskCard(b);
                if (question is not null && State.Mode != StudyWalkMode.Reading) BindAnswer?.Invoke(askBox, question);
                if (question is null)
                    askBox.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("study.ask_unavailable"), UiTone.Info));
                else if (question.Exercise.Type == LearnFastDomainConstants.ExerciseTypes.SingleChoice || State.Mode == StudyWalkMode.Reading)
                {
                    var options = (b.Options ?? []).Select((opt, i) =>
                        UiPrimitives.Button(p, layout, opt,
                            question.InputText == LearnFast.Core.Exercises.ExerciseChoices.Token(question.Exercise, i)
                                ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                            () => Submit(LearnFast.Core.Exercises.ExerciseChoices.Token(question.Exercise, i)), fullWidth: true,
                            enabled: State.Mode != StudyWalkMode.Reading)).ToList();
                    if (options.Count > 0)
                    {
                        var optCols = layout.IsCompactPhone ? 1 : (options.Count == 3 ? 3 : 2);
                        askBox.Children.Add(UiPrimitives.EqualGrid(optCols, 10, options));
                    }
                }
                else
                {
                    askBox.Children.Add(ExerciseResponse.Editor(p, layout, question.Exercise, question.InputText,
                        (text, _) => { question.InputText = text; Invalidate(); }));
                    askBox.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.submit"), UiButtonVariant.Primary,
                        () => Submit(question.InputText)));
                }

                if (question is not null && State.Mode != StudyWalkMode.Reading && BindAnswer is not null &&
                    ExerciseResponse.KeyboardHint(p, layout, question.Exercise) is { } keys) askBox.Children.Add(keys);
                if (State.AnswerFor(b) is { } result)
                    askBox.Children.Add(UiPrimitives.AlertBanner(p, DiagnosticLocalizer.FormatGrade(result),
                        result.Score == 1 ? UiTone.Success : UiTone.Warning));
                if (State.PreviewedAnswer(b) is { } answer)
                    askBox.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Format("study.ask_answer", answer), UiTone.Info));
                else if (State.Mode != StudyWalkMode.Guided && question is not null)
                    askBox.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.solution"), UiButtonVariant.Secondary,
                        () => { State.PreviewAnswer(b); Invalidate(); }));
                section.Children.Add(askBox);
                break;

                void Submit(string input)
                {
                    if (State.AnswerAsk(b, input) is { } attempt) OnAnsweredQuestion?.Invoke(attempt.Question, attempt.Result);
                    OnStateChanged?.Invoke();
                    Invalidate();
                }
            }

            case LearnFastDomainConstants.BlockTypes.Film:
            {
                var playback = State.Playback(b);
                section.Children.Add(new WatercolorFilmView
                {
                    Key = playback, Playback = playback, Layout = layout, Palette = p, Cover = Cover, OnInteraction = OnStopReading,
                    ReducedMotion = MotionLevel != ArcMotionLevel.Full || State.Mode == StudyWalkMode.Reading
                });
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
        if (b.Refs is { Count: > 0 } || (OnOpenSideQuestion is not null && !string.IsNullOrWhiteSpace(b.Markdown ?? b.Prompt)))
        {
            var refRow = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 7px;" };
            foreach (var r in b.Refs ?? [])
            {
                if (string.IsNullOrWhiteSpace(r)) continue;
                var isSelected = string.Equals(State.ActiveCitationId, r, StringComparison.Ordinal);
                var num = citationIndex.TryGetValue(r, out var n) ? n : 1;
                var label = State.Manifest.Citations.GetValueOrDefault(r)?.SourceKind == LearnFastDomainConstants.SourceKinds.TopicSeed
                    ? AppStrings.Format("tutor.topic_seed_badge", num) : $"[{num}]";
                refRow.Children.Add(new Div
                {
                    Class = "lf-pill-chip",
                    Style = $"height: 25px; padding: 0 10px; border-radius: 999px; background-color: {(isSelected ? p.Indigo : p.IndigoTint)}; border: 1px solid {(isSelected ? p.Indigo : UiPrimitives.SoftHexBorder(p.Indigo))}; cursor: pointer; display: flex; flex-direction: row; align-items: center; gap: 4px;",
                    OnClick = _ => { State.ActiveCitationId = r; OnStateChanged?.Invoke(); },
                    Children =
                    {
                        WatercolorIllustrations.Icon(UiIconKind.Book, isSelected ? p.TextOnAccent : p.Indigo, isSelected ? p.TextOnAccent : p.Indigo, 12),
                        new Text(label) { Style = $"font-size: 11px; font-weight: 700; color: {(isSelected ? p.TextOnAccent : p.Indigo)};" }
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


}
