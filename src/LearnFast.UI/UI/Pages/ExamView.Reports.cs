using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Grading;

namespace LearnFast.App.UI.Pages;

/// <summary>交卷后浏览原始作答、判分和出处。答题与自评期间不提供查看其他试卷的入口。</summary>
public sealed partial class ExamView
{
    private readonly State<bool> _historyOpen = new(false);
    private readonly State<string?> _questionOpen = new(null);

    private void AddHistory(Div root)
    {
        if (UnreadableExams > 0)
            root.Children.Add(UiPrimitives.AlertBanner(Palette,
                AppStrings.Format("exam.history_missing", UnreadableExams), UiTone.Warning));
        if (History.Count == 0 || OnOpenReport is null) return;
        var toggle = UiPrimitives.Button(Palette, Layout, AppStrings.Format("exam.history", History.Count),
            _historyOpen.Value ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary,
            () => _historyOpen.Value = !_historyOpen.Value, compact: true);
        root.Children.Add(toggle);
        if (!_historyOpen.Value) return;
        var rows = new Div { Style = "display:flex; flex-direction:column; gap:6px; width:100%; min-width:0;" };
        for (var i = 0; i < History.Count; i++)
        {
            var entry = History[i];
            var date = entry.SubmittedAtUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)
                ?? AppStrings.Get("exam.history_old");
            var title = AppStrings.Format("exam.history_row", History.Count - i, date,
                entry.QuestionCount, $"{entry.Score:0.##}", $"{entry.MaxScore:0.##}");
            var current = Session?.Instance.ExamId == entry.ExamId;
            rows.Children.Add(UiPrimitives.Button(Palette, Layout, title, current ? UiButtonVariant.TintSuccess : UiButtonVariant.Secondary,
                () =>
                {
                    _historyOpen.Value = false;
                    if (!current) OnOpenReport?.Invoke(entry);
                }, compact: true, fullWidth: true));
        }
        root.Children.Add(rows);
    }

    private Node QuestionReview(ExamSessionState session, ExamQuestionReport result, int index, ExercisePayload? question,
        string title, string outcome, UiTone tone)
    {
        var id = result.ExerciseId;
        var showing = _questionOpen.Value == id;
        var body = new Div
        {
            Key = id, Style = "display:flex; flex-direction:column; gap:6px; width:100%; min-width:0;"
        };
        var actions = ExerciseResponse.AnswerRow();
        actions.Children.Add(UiPrimitives.Badge(Palette, $"{result.Score:0.##} / {result.MaxScore:0.##}", tone));
        actions.Children.Add(UiPrimitives.Button(Palette, Layout,
            AppStrings.Format(showing ? "exam.close_detail" : "exam.open_detail", index + 1),
            UiButtonVariant.Secondary, () => _questionOpen.Value = showing ? null : id, compact: true));
        body.Children.Add(UiPrimitives.AlignedRow(Palette, Layout, title, outcome, actions));
        if (!showing) return body;

        var details = new Div
        {
            Style = $"display:flex; flex-direction:column; gap:8px; padding:12px 16px; background-color:{Palette.SurfaceSubtleGlass}; border-radius:12px; width:100%; min-width:0; box-sizing:border-box;"
        };
        body.Children.Add(details);
        AddText("exam.your_response", ExerciseAnswerText.FormatResponse(question, session.Instance.DraftAnswers.GetValueOrDefault(id)));
        if (question is null)
        {
            details.Children.Add(UiPrimitives.AlertBanner(Palette, AppStrings.Get("exam.snapshot_missing"), UiTone.Info));
            return body;
        }
        if (session.Instance.Results[id].Assessment is { } grade)
        {
            details.Children.Add(ExerciseResponse.AssessmentDetails(Palette, question, grade));
            details.Children.Add(new Text(DiagnosticLocalizer.FormatGrade(GradingEngine.FromRubric(grade)))
                { Style = $"color:{Palette.Ink}; white-space:pre-wrap; line-height:1.45;" });
        }
        if (question.Type != LearnFastDomainConstants.ExerciseTypes.OpenEnded || question.Answer is not null)
            AddText("exam.key", ExerciseAnswerText.Format(question));
        if (!string.IsNullOrWhiteSpace(question.Solution))
            AddText("exam.explanation", question.Solution);
        if (Manifest is not null && question.Refs.Count > 0)
            details.Children.Add(new CitationLinks
            {
                Key = (session, id), Manifest = Manifest, References = question.Refs, Reader = SourceReader, Palette = Palette, Layout = Layout
            });
        return body;

        void AddText(string key, string text)
        {
            details.Children.Add(new Text(AppStrings.Get(key)) { Style = $"color:{Palette.MutedInk}; font-weight:600; font-size:12px;" });
            details.Children.Add(new Text(text) { Style = $"color:{Palette.Ink}; white-space:pre-wrap; line-height:1.45;" });
        }
    }
}
