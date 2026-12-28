using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Grading;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

internal static partial class ExerciseResponse
{
    /// <summary>模考在交卷锁定答案后直接开放自评。练习和导师题要先写下作答，再明确选择查看参考答案。</summary>
    public static Node Rubric(ThemePalette p, AdaptiveLayoutProfile layout, ExerciseCardState card,
        Action<ExerciseCardState> submit, bool canGradeWithModel, Action refresh, Action? onAssisted = null,
        Action? saveDraft = null)
    {
        var box = Column();
        var exercise = card.Exercise;
        var actions = AnswerRow();
        var assessing = saveDraft is not null || card.ShowSolution;
        if (!RubricScoring.HasValidCriteria(exercise))
            return UiPrimitives.AlertBanner(p, DiagnosticLocalizer.Format("invalid_rubric"), UiTone.Warning);
        if (!assessing)
        {
            var key = exercise.Answer is not null || !string.IsNullOrWhiteSpace(exercise.Solution)
                ? "exercise.compare" : "exercise.rubric_only";
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(key), UiButtonVariant.Secondary, () =>
            {
                if (string.IsNullOrWhiteSpace(card.InputText)) return;
                card.RevealSolution();
                onAssisted?.Invoke();
                refresh();
            }, enabled: !card.AwaitingGrade && !string.IsNullOrWhiteSpace(card.InputText)));
        }
        else
        {
            if (exercise.Answer is not null)
                box.Children.Add(Paragraph(p, AppStrings.Format("study.ask_answer", ExerciseAnswerText.Format(exercise))));
            if (!string.IsNullOrWhiteSpace(exercise.Solution))
                box.Children.Add(Paragraph(p, exercise.Solution));
            foreach (var criterion in exercise.RubricCriteria!)
            {
                var label = AppStrings.Format("exercise.criterion", criterion.Title, criterion.MaxPoints);
                var row = AnswerRow();
                row.Key = criterion.Id;
                row.Children.Add(Paragraph(p, label));
                row.Children.Add(new Input
                {
                    AriaLabel = label,
                    Value = card.RubricInputs.GetValueOrDefault(criterion.Id, ""),
                    OnInput = e =>
                    {
                        var previous = card.LastResult;
                        card.UpdateRubricInput(criterion.Id, e.Value ?? "");
                        saveDraft?.Invoke();
                        if (previous != card.LastResult) refresh();
                    },
                    Style = FieldStyle(p) + "width:100px;"
                });
                box.Children.Add(row);
                if (!string.IsNullOrWhiteSpace(criterion.Description)) box.Children.Add(Paragraph(p, criterion.Description));
            }
            Add(RubricMethod.Self, "exercise.self");
        }
        if (canGradeWithModel)
        {
            Add(RubricMethod.Single, "exercise.single");
            Add(RubricMethod.Multiple, "exercise.multi");
        }
        else box.Children.Add(Paragraph(p, AppStrings.Get("exercise.no_model")));
        if (card.AwaitingGrade) box.Children.Add(Paragraph(p, AppStrings.Get("exercise.grading")));
        box.Children.Add(actions);
        return box;

        void Add(RubricMethod method, string key) =>
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(key),
                method == RubricMethod.Self || !assessing && method == RubricMethod.Single ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                () => { card.GradingMethod = method; submit(card); }, enabled: !card.AwaitingGrade));
    }

    /// <summary>练习反馈和历史报告共用同一份解释。按细则编号读取题面上的标题、满分，不使用当前课本中可能已修改的细则。</summary>
    public static Node AssessmentDetails(ThemePalette p, ExercisePayload exercise, OpenEndedGradePayload grade)
    {
        var body = Column();
        var method = grade switch
        {
            { SelfGraded: true } => AppStrings.Get("exercise.graded_self"),
            { UsedJudgeTieBreak: true } => AppStrings.Format("exercise.graded_judge", grade.GraderScores.Count),
            { UsedMultiGrader: true } => AppStrings.Format("exercise.graded_median", grade.GraderScores.Count),
            _ => AppStrings.Get("exercise.graded_model")
        };
        body.Children.Add(UiPrimitives.Badge(p, method, UiTone.Info));
        if (grade.Criteria is { } scores)
        {
            var byId = scores.ToDictionary(c => c.Id, StringComparer.Ordinal);
            foreach (var item in exercise.RubricCriteria ?? [])
            {
                if (!byId.TryGetValue(item.Id, out var entry)) continue;
                body.Children.Add(Paragraph(p, $"{item.Title} · {entry.Points:G} / {item.MaxPoints:G}"));
                if (!string.IsNullOrWhiteSpace(entry.Reason)) body.Children.Add(Paragraph(p, entry.Reason));
            }
        }
        return body;
    }

    private static Div Column() => new() { Style = "display:flex; flex-direction:column; gap:8px; width:100%; min-width:0;" };
    private static Text Paragraph(ThemePalette p, string text) => new(text) { Style = $"color:{p.Ink}; white-space:pre-wrap; line-height:1.45;" };
}
