using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>
/// 模拟考页（M1.7）：考前蓝图、倒计时与草稿续考、交卷报告、分主题得分与「练薄弱点」。
/// </summary>
public sealed class ExamView : Component
{
    public ExamSessionState? Session { get; init; }
    public required ThemePalette Palette { get; init; }
    public AdaptiveLayoutProfile Layout { get; init; } = AdaptiveLayoutProfile.DesktopDefault;
    public Action? OnStartSampleExam { get; init; }
    public Action? OnSubmitExam { get; init; }
    public Action? OnPracticeWeakTopics { get; init; }

    protected override Node Build()
    {
        var p = Palette;
        var root = new Div { Style = "display: flex; flex-direction: column; gap: 14px;" };
        root.Children.Add(new Text(AppStrings.Get("exam.title")) { Style = $"font-size: 22px; font-weight: 700; color: {p.Ink};" });

        if (Session is null)
        {
            root.Children.Add(new Div
            {
                Style = $"padding: 28px; border-radius: 12px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 12px;",
                Children =
                {
                    new Text(AppStrings.Get("exam.empty_title")) { Style = $"font-size: 18px; font-weight: 600; color: {p.Ink};" },
                    new Text(AppStrings.Get("exam.empty_desc")) { Style = $"font-size: 14px; color: {p.MutedInk};" },
                    Btn(p, AppStrings.Get("exam.start"), p.Indigo, () => OnStartSampleExam?.Invoke())
                }
            });
            return root;
        }

        if (Session.Report is { } rep)
        {
            var reportCard = new Div
            {
                Style = $"padding: 20px; border-radius: 12px; background-color: {p.Card}; border: 1px solid {p.Moss}; display: flex; flex-direction: column; gap: 10px;",
                Children =
                {
                    new Text(AppStrings.Format("exam.report_title", $"{rep.TotalScore:F1}", $"{rep.MaxScore:F1}")) { Style = $"font-size: 20px; font-weight: 700; color: {p.Ink};" }
                }
            };

            foreach (var (topicId, ratio) in rep.TopicScoreRatios)
            {
                reportCard.Children.Add(new Text(AppStrings.Format("exam.topic_ratio", topicId, $"{ratio * 100:F0}")) { Style = $"font-size: 13px; color: {(ratio >= 0.8 ? p.Moss : p.Cinnabar)};" });
            }

            var actions = new Div { Style = "display: flex; flex-direction: row; flex-wrap: wrap; gap: 8px;" };
            actions.Children.Add(Btn(p, AppStrings.Get("exam.practice_weak"), p.Cinnabar, () => OnPracticeWeakTopics?.Invoke()));
            actions.Children.Add(Btn(p, AppStrings.Get("exam.wrong_only"), p.Indigo, () => { }));
            reportCard.Children.Add(actions);
            root.Children.Add(reportCard);
            return root;
        }

        var mins = Session.Instance.RemainingSeconds / 60;
        var secs = Session.Instance.RemainingSeconds % 60;
        var active = new Div
        {
            Style = $"padding: 20px; border-radius: 12px; background-color: {p.Card}; border: 1px solid {p.Border}; display: flex; flex-direction: column; gap: 10px;",
            Children =
            {
                new Text(AppStrings.Format("exam.in_progress_status", $"{mins:D2}", $"{secs:D2}", Session.Instance.QuestionIds.Count, Session.Instance.FlaggedQuestionIds.Count))
                {
                    Style = $"font-size: 15px; font-weight: 600; color: {p.Indigo};"
                },
                Btn(p, AppStrings.Get("exam.submit"), p.Moss, () => OnSubmitExam?.Invoke())
            }
        };
        root.Children.Add(active);
        return root;
    }

    private static Node Btn(ThemePalette p, string text, string bg, Action onClick) => new Div
    {
        Style = $"padding: 8px 14px; border-radius: 8px; background-color: {bg}; cursor: pointer; align-self: flex-start;",
        OnClick = _ => onClick(),
        Children = { new Text(text) { Style = $"font-size: 13px; color: {p.Card};" } }
    };
}
