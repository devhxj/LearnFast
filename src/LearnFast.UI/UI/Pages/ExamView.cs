using AwA.Arc;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 模拟考页（M1.7）：居中专注栏、清晰等宽倒计时状态栏、分主题掌握进度条报告与齐平操作栏。
/// </summary>
public sealed partial class ExamView : Component
{
    public ExamSessionState? Session { get; init; }
    public ExamPlan? Preview { get; init; }
    public IReadOnlyList<TopicSummaryPayload> Topics { get; init; } = [];
    public IReadOnlyList<ExamHistoryItem> History { get; set; } = [];
    public int UnreadableExams { get; set; }
    public CourseManifestPayload? Manifest { get; init; }
    public ISourcePageReader? SourceReader { get; init; }
    public Action<ExamHistoryItem>? OnOpenReport { get; set; }
    public Action? OnPreview { get; set; }
    public required ThemePalette Palette { get; init; }
    /// <summary>只控制无试卷时的插画，不影响答题和倒计时。</summary>
    public ArcMotionLevel DecorationMotion { get; init; } = ArcMotionLevel.Full;
    /// <summary>同一场考试的答题状态版本。倒计时由状态栏独立订阅。</summary>
    public int Revision { get; set; }
    public AdaptiveLayoutProfile Layout { get; set; } = AdaptiveLayoutProfile.DesktopDefault;
    public bool CanGradeWithModel { get; set; }
    public Action<ExerciseCardState>? OnGrade { get; init; }
    public Action? OnStartSampleExam { get; init; }
    public Action? OnSubmitExam { get; init; }
    public Action? OnAbandon { get; set; }
    public Action? OnReload { get; set; }
    public Action? OnPracticeWeakTopics { get; init; }
    public Action? OnPracticeWrong { get; init; }
    public Action<string>? OnOpenMistakes { get; init; }
    public Action<bool>? OnDraftChanged { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = UiDesignTokens.WorkspaceContainerStyle(layout, UiDesignTokens.FocusMaxWidthPx) };
        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("exam.title"), leadingIcon: UiIconKind.Trophy, iconTone: UiTone.Success));
        if (Session is null || Session.Report is not null) AddHistory(root);

        if (Session is null)
        {
            if (Preview is { } plan)
            {
                if (plan.Instance.QuestionIds.Count == 0)
                {
                    root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("action.no_exam"), UiTone.Info));
                    return root;
                }
                if (plan.MissingQuestions > 0)
                    root.Children.Add(UiPrimitives.AlertBanner(p, plan.UsedCourseFallback ? AppStrings.Get("exam.fallback")
                        : AppStrings.Format("exam.missing", plan.MissingQuestions), UiTone.Warning));
                var sections = plan.Sections.Select(section => UiPrimitives.AlignedRow(p, layout, section.Title,
                    section.ExerciseType is { } kind ? AppStrings.Get("exercise.kind." + kind) : null,
                    UiPrimitives.Badge(p, AppStrings.Format("exam.section", section.QuestionCount, section.PointsPerQuestion), UiTone.Info))).ToList();
                root.Children.Add(UiPrimitives.SectionCard(p, layout, plan.Title,
                    AppStrings.Format("exam.preview", plan.Instance.QuestionIds.Count, plan.TotalPoints, plan.Instance.RemainingSeconds / 60),
                    children: [UiPrimitives.HairlineList(p, sections),
                        UiPrimitives.Button(p, layout, AppStrings.Get("exam.start"), UiButtonVariant.Primary, () => OnStartSampleExam?.Invoke())]));
                return root;
            }
            root.Children.Add(UiPrimitives.EmptyPanel(
                p,
                layout,
                DecorationMotion,
                AppStrings.Get("exam.empty_title"),
                AppStrings.Get("exam.empty_desc"),
                AppStrings.Get("exam.start"),
                () => OnStartSampleExam?.Invoke()));
            return root;
        }

        if (Session.HasConflict)
        {
            root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("exam.history_changed"), UiTone.Warning));
            if (OnReload is not null)
                root.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.reload"), UiButtonVariant.Primary, OnReload));
            return root;
        }
        if (Session.Finishing)
        {
            root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("exam.saving"), UiTone.Info));
            return root;
        }
        if (Session.ConfirmingAbandonment && Session.CanFinish && OnAbandon is not null)
        {
            // 二次确认属于当前卷和当前视图。取消、换页或重开不能直接落到确认按钮。
            root.Children.Add(UiPrimitives.SectionCard(p, layout, AppStrings.Get("exam.abandon"),
                AppStrings.Get("exam.abandon_note"), children: [
                    UiPrimitives.Button(p, layout, AppStrings.Get("cook.cancel"), UiButtonVariant.Secondary,
                        () => { Session.ConfirmingAbandonment = false; Invalidate(); }),
                    UiPrimitives.Button(p, layout, AppStrings.Get("exam.abandon_confirm"), UiButtonVariant.TintDanger,
                        () => { Session.ConfirmingAbandonment = false; OnAbandon?.Invoke(); })
                ]));
            return root;
        }

        if (Session.Report is { } rep)
        {
            var wrongTopics = rep.Items.Where(i => i.Score < i.MaxScore).Select(i => i.TopicId).ToHashSet(StringComparer.Ordinal);
            var topicRows = rep.TopicScoreRatios.Select<KeyValuePair<string, double>, Node>(kv =>
            {
                var good = kv.Value >= 0.8;
                var title = Topics.FirstOrDefault(t => t.Id == kv.Key)?.Title ?? kv.Key;
                var row = new Div
                {
                    Style = "padding: 12px 16px; display: flex; flex-direction: column; gap: 6px; width: 100%; box-sizing: border-box;",
                    Children =
                    {
                        new Div
                        {
                            Style = "display: flex; flex-direction: row; justify-content: space-between; align-items: center; gap: 8px;",
                            Children =
                            {
                                new Text(title)
                                    { Style = $"font-size: 13px; font-weight: 500; color: {p.Ink};" },
                                UiPrimitives.Badge(p, $"{kv.Value * 100:F0}%", good ? UiTone.Success : UiTone.Danger)
                            }
                        },
                        UiPrimitives.ProgressBar(p, kv.Value, good ? p.Moss : p.Cinnabar, heightPx: 5)
                    }
                };
                if (wrongTopics.Contains(kv.Key) && OnOpenMistakes is not null)
                    row.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Format("exam.topic_mistakes", title),
                        UiButtonVariant.Secondary, () => OnOpenMistakes(kv.Key), compact: true));
                return row;
            }).ToList();

            var actions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
            if (Session.GetWeakestTopicExercises().Count > 0)
                actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.practice_weak"), UiButtonVariant.TintDanger, () => OnPracticeWeakTopics?.Invoke()));
            if (Session.GetWrongExercises().Count > 0)
                actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.wrong_only"), UiButtonVariant.Secondary, () => OnPracticeWrong?.Invoke()));
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.new"), UiButtonVariant.Primary,
                () => (OnPreview ?? OnStartSampleExam)?.Invoke()));

            var children = new List<Node>();
            if (topicRows.Count > 0)
            {
                children.Add(UiPrimitives.HairlineList(p, topicRows));
            }

            children.Add(actions);

            root.Children.Add(UiPrimitives.SectionCard(
                p,
                layout,
                title: AppStrings.Format("exam.report_title", $"{rep.TotalScore:F1}", $"{rep.MaxScore:F1}"),
                borderColor: p.Moss,
                children: children.ToArray()));
            var details = rep.Items.Select((item, index) =>
            {
                var question = Session.Instance.QuestionSnapshot?.GetValueOrDefault(item.ExerciseId);
                var prompt = question?.Prompt ?? item.ExerciseId;
                // 交卷前提醒未填完的格子。交卷后部分作答也有真实评分，不能将部分得分显示成未答。
                var result = string.IsNullOrWhiteSpace(Session.Instance.DraftAnswers.GetValueOrDefault(item.ExerciseId)) ? "exam.unanswered" : item.Outcome switch
                {
                    LearnFastDomainConstants.GradingOutcomes.Correct => "exam.correct",
                    LearnFastDomainConstants.GradingOutcomes.Partial => "exam.partial",
                    LearnFastDomainConstants.GradingOutcomes.WrongForm => "exam.wrong_form",
                    LearnFastDomainConstants.GradingOutcomes.FormatError => "exam.format_error",
                    _ => "exam.incorrect"
                };
                var tone = item.Score >= item.MaxScore ? UiTone.Success : item.Score > 0 ? UiTone.Warning : UiTone.Danger;
                return QuestionReview(Session, item, index, question, $"{index + 1}. {prompt}", AppStrings.Get(result), tone);
            }).ToList();
            root.Children.Add(UiPrimitives.SectionCard(p, layout, AppStrings.Get("exam.details"),
                children: [UiPrimitives.HairlineList(p, details)]));
            return root;
        }

        if (Session.Instance.Status == LearnFastDomainConstants.ExamStatuses.Grading)
        {
            var pending = Session.PendingRubrics;
            var complete = Session.Instance.Results.Count(pair => Session.Exercises.TryGetValue(pair.Key, out var ex)
                && ex.Type == LearnFastDomainConstants.ExerciseTypes.OpenEnded);
            root.Children.Add(UiPrimitives.AlertBanner(p,
                AppStrings.Format("exam.grading", complete, complete + pending.Count), UiTone.Info));
            foreach (var id in pending)
            {
                var card = Session.AssessmentCard(id);
                var question = UiPrimitives.SectionCard(p, layout, title: card.Exercise.Prompt, children:
                    [new Text(AppStrings.Get("exam.your_response")) { Style = $"color:{p.MutedInk};" },
                     new Text(card.InputText) { Style = $"color:{p.Ink}; white-space:pre-wrap;" },
                     ExerciseResponse.Rubric(p, layout, card, c => OnGrade?.Invoke(c), CanGradeWithModel, Invalidate,
                         saveDraft: () => { if (Session.SaveRubricDraft(card)) SaveDraft(false); })]);
                question.Key = card;
                root.Children.Add(question);
            }
            if (pending.Count == 0)
                root.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.finish_grading"),
                    UiButtonVariant.Primary, () => OnSubmitExam?.Invoke()));
            AddAbandon(root);
            return root;
        }

        var exam = Session.Instance;
        var count = exam.QuestionIds.Count;
        if (count == 0)
        {
            root.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("action.no_exam"), UiTone.Info));
            return root;
        }

        var unanswered = Session.UnansweredCount;
        root.Children.Add(new ExamStatusView
        {
            Key = Session, Session = Session, Palette = p, Layout = layout,
            Unanswered = unanswered, Flagged = exam.FlaggedQuestionIds.Count
        });

        var current = Session.CurrentIndex;
        var split = !layout.IsCompactPhone;
        var work = new Div { Style = $"display:flex; flex-direction:{(split ? "row" : "column")}; gap:14px; align-items:flex-start; width:100%;" };
        var numbers = new Div
        {
            AriaLabel = AppStrings.Get("exam.navigation"),
            Style = $"width:{(split ? "158px" : "100%")}; flex-shrink:0; max-height:{(split ? 360 : 112)}px; overflow-y:auto; display:flex; flex-direction:row; flex-wrap:wrap; gap:6px;"
        };
        var marks = exam.FlaggedQuestionIds.ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < count; i++)
        {
            var index = i;
            var questionId = exam.QuestionIds[i];
            var marker = marks.Contains(questionId) ? " ★" : "";
            var number = UiPrimitives.Button(p, layout, $"{i + 1}{marker}",
                i == current ? UiButtonVariant.Primary : Session.HasAnswer(questionId) ? UiButtonVariant.TintSuccess : UiButtonVariant.Secondary,
                () => Select(index), compact: true);
            number.Key = questionId;
            numbers.Children.Add(number);
        }
        work.Children.Add(numbers);
        work.Children.Add(BuildCurrentQuestion(Session, current, Select));
        root.Children.Add(work);

        var footer = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px; width:100%; justify-content:flex-end;" };
        AddAbandon(footer);
        if (Session.ConfirmingSubmission)
        {
            root.Children.Add(UiPrimitives.AlertBanner(p,
                AppStrings.Format("exam.confirm", unanswered, marks.Count), UiTone.Warning));
            footer.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.continue"), UiButtonVariant.Secondary,
                () => { Session.ContinueAnswering(); Invalidate(); }));
        }
        footer.Children.Add(UiPrimitives.Button(p, layout,
            AppStrings.Get(Session.ConfirmingSubmission ? "exam.submit_now" : "exam.submit"), UiButtonVariant.Success,
            () => { if (Session.RequestSubmission()) OnSubmitExam?.Invoke(); else Invalidate(); }));
        root.Children.Add(footer);
        return root;

        void AddAbandon(Div container)
        {
            if (OnAbandon is null || !Session.CanFinish) return;
            container.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.abandon"), UiButtonVariant.Secondary, () =>
            {
                Session.ContinueAnswering();
                Session.ConfirmingAbandonment = true;
                Invalidate();
            }));
        }

        void Select(int index)
        {
            if (Session.SelectQuestion(index)) SaveDraft(true);
        }
    }

    private Node BuildCurrentQuestion(ExamSessionState session, int index, Action<int> select)
    {
        var exam = session.Instance;
        var id = exam.QuestionIds[index];
        if (!session.Exercises.TryGetValue(id, out var exercise))
            return UiPrimitives.AlertBanner(Palette, AppStrings.Get("action.no_exam"), UiTone.Warning);
        var marked = exam.FlaggedQuestionIds.Contains(id);
        var editor = ExerciseResponse.Editor(Palette, Layout, exercise, exam.DraftAnswers.GetValueOrDefault(id, ""),
            (answer, redraw) =>
            {
                var wasAnswered = session.HasAnswer(id);
                var confirming = session.ConfirmingSubmission;
                session.SetDraftAnswer(id, answer);
                SaveDraft(redraw || confirming || wasAnswered != session.HasAnswer(id));
            });
        var controls = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; gap:8px; justify-content:space-between; width:100%;" };
        controls.Children.Add(UiPrimitives.Button(Palette, Layout, "← " + AppStrings.Get("exam.previous"), UiButtonVariant.Secondary,
            () => select(index - 1), enabled: index > 0));
        controls.Children.Add(UiPrimitives.Button(Palette, Layout, AppStrings.Get("exam.next") + " →", UiButtonVariant.Secondary,
            () => select(index + 1), enabled: index + 1 < exam.QuestionIds.Count));
        if (ExerciseResponse.KeyboardHint(Palette, Layout, exercise, exam: true, hasNext: index + 1 < exam.QuestionIds.Count) is { } hint)
            controls.Children.Add(hint);
        var question = UiPrimitives.SectionCard(Palette, Layout, exercise.Prompt,
            AppStrings.Format("exam.question", index + 1, ExamScoring.Points(exam, id)),
            headerRight: UiPrimitives.Button(Palette, Layout, marked ? "★" : "☆", marked ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                () => { session.ToggleMark(id); SaveDraft(true); }),
            children: [editor, controls]);
        // 同一题倒计时重绘保留光标，不同题即便题型与答案完全相同也要重新建立输入会话。
        question.Key = id;
        var column = new Div { Style = $"{(Layout.IsCompactPhone ? "" : "flex:1;")} min-width:0; width:100%; display:flex; flex-direction:column;" };
        column.Children.Add(question);
        return column;
    }

    private void SaveDraft(bool render)
    {
        OnDraftChanged?.Invoke(render);
        if (render && OnDraftChanged is null) Invalidate();
    }
}
