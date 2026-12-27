using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Illustrations;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 模拟考页（M1.7）：居中专注栏、清晰等宽倒计时状态栏、分主题掌握进度条报告与齐平操作栏。
/// </summary>
public sealed partial class ExamView : Component
{
    public ExamSessionState? Session { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action<ExerciseCardState>? OnGrade { get; init; }
    public Action? OnStartSampleExam { get; init; }
    public Action? OnSubmitExam { get; init; }
    public Action? OnPracticeWeakTopics { get; init; }
    public Action? OnPracticeWrong { get; init; }
    public Action<bool>? OnDraftChanged { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var layout = Layout;
        var root = new Div { Style = UiDesignTokens.WorkspaceContainerStyle(layout, UiDesignTokens.FocusMaxWidthPx) };
        root.Children.Add(UiPrimitives.PageHeader(p, layout, AppStrings.Get("exam.title"), leadingIcon: UiIconKind.Trophy, iconTone: UiTone.Success));

        if (Session is null)
        {
            root.Children.Add(UiPrimitives.EmptyPanel(
                p,
                layout,
                AppStrings.Get("exam.empty_title"),
                AppStrings.Get("exam.empty_desc"),
                AppStrings.Get("exam.start"),
                () => OnStartSampleExam?.Invoke()));
            return root;
        }

        if (Session.Report is { } rep)
        {
            var topicRows = rep.TopicScoreRatios.Select<KeyValuePair<string, double>, Node>(kv =>
            {
                var good = kv.Value >= 0.8;
                return new Div
                {
                    Style = "padding: 12px 16px; display: flex; flex-direction: column; gap: 6px; width: 100%; box-sizing: border-box;",
                    Children =
                    {
                        new Div
                        {
                            Style = "display: flex; flex-direction: row; justify-content: space-between; align-items: center; gap: 8px;",
                            Children =
                            {
                                new Text(kv.Key) { Style = $"font-size: 13px; font-weight: 500; color: {p.Ink};" },
                                UiPrimitives.Badge(p, $"{kv.Value * 100:F0}%", good ? UiTone.Success : UiTone.Danger)
                            }
                        },
                        UiPrimitives.ProgressBar(p, kv.Value, good ? p.Moss : p.Cinnabar, heightPx: 5)
                    }
                };
            }).ToList();

            var actions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; align-items: center; gap: 10px;" };
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.practice_weak"), UiButtonVariant.TintDanger, () => OnPracticeWeakTopics?.Invoke()));
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.wrong_only"), UiButtonVariant.Secondary, () => OnPracticeWrong?.Invoke()));
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exam.start"), UiButtonVariant.Primary, () => OnStartSampleExam?.Invoke()));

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
            return root;
        }

        if (Session.Instance.Status == "grading")
        {
            foreach (var id in Session.PendingRubrics)
            {
                if (!Session.AssessmentCards.TryGetValue(id, out var card))
                {
                    card = new ExerciseCardState(Session.Exercises[id], new LearnFast.Core.Grading.GradingEngine())
                        { InputText = Session.Instance.DraftAnswers[id] };
                    Session.AssessmentCards.Add(id, card);
                }
                root.Children.Add(UiPrimitives.SectionCard(p, layout, title: card.Exercise.Prompt, children:
                    [new Text(card.InputText) { Style = $"color:{p.Ink};" },
                     ExerciseResponse.Rubric(p, layout, card, c => OnGrade?.Invoke(c))]));
            }
            return root;
        }

        var mins = Session.Instance.RemainingSeconds / 60;
        var secs = Session.Instance.RemainingSeconds % 60;
        var statusLine = AppStrings.Format("exam.in_progress_status", $"{mins:D2}", $"{secs:D2}", Session.Instance.QuestionIds.Count, Session.Instance.FlaggedQuestionIds.Count);

        foreach (var id in Session.Instance.QuestionIds)
        {
            if (!Session.Exercises.TryGetValue(id, out var exercise)) continue;
            var flagged = Session.Instance.FlaggedQuestionIds.Contains(id);
            var editor = ExerciseResponse.Editor(p, layout, exercise, Session.Instance.DraftAnswers.GetValueOrDefault(id, ""),
                answer => { Session.SetDraftAnswer(id, answer); OnDraftChanged?.Invoke(false); }, () => OnDraftChanged?.Invoke(true));
            root.Children.Add(UiPrimitives.SectionCard(p, layout, title: exercise.Prompt,
                headerRight: UiPrimitives.Button(p, layout, flagged ? "★" : "☆", flagged ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                    () => { Session.ToggleMark(id); OnDraftChanged?.Invoke(true); }), children: [editor]));
        }

        root.Children.Add(UiPrimitives.SectionCard(
            p,
            layout,
            title: statusLine,
            headerRight: UiPrimitives.Badge(p, $"{mins:D2}:{secs:D2}", UiTone.Info),
            children:
            [
                UiPrimitives.Button(p, layout, AppStrings.Get("exam.submit"), UiButtonVariant.Success, () => OnSubmitExam?.Invoke())
            ]));
        return root;
    }
}
