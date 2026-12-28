using System.Globalization;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Exercises;
using LearnFast.Core.Grading;
using LearnFast.Core.Layout;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.App.UI.Components;

/// <summary>练习与模考共用的答题控件。选项传递零基序号，文本答案保持原样送入判分器。</summary>
internal static partial class ExerciseResponse
{
    /// <summary>回调的第二个参数指示选项样式需要立即重绘，调用方合并预览与保存，一次操作只提交一次。</summary>
    public static Node Editor(ThemePalette p, AdaptiveLayoutProfile layout, ExercisePayload exercise,
        string draft, Action<string, bool> save, Action? focus = null, string? label = null)
    {
        var key = (exercise.TopicId, exercise.Id);
        if (exercise.Type == Types.Ordering)
            return Order(p, layout, exercise, draft, save);
        if (exercise.Type is Types.Matching or Types.DiagramLabeling)
            return new PairAnswerEditor { Key = key, Palette = p, Layout = layout, Exercise = exercise, Draft = draft, Save = save };
        if (exercise.Type == Types.CurvePrediction)
            return new CurveAnswerEditor { Key = key, Palette = p, Layout = layout, Exercise = exercise, Draft = draft, Save = save };
        if (exercise.Type is Types.Numeric or Types.Expression)
            return new MathAnswerEditor
            {
                Key = key, Palette = p, Layout = layout, Exercise = exercise, Draft = draft,
                Save = save, OnAnswerFocus = focus, Label = label ?? exercise.Prompt
            };
        var controls = new Div { Style = "display:flex; flex-direction:column; gap:8px; width:100%;" };
        var choice = exercise.Type is LearnFastDomainConstants.ExerciseTypes.SingleChoice or LearnFastDomainConstants.ExerciseTypes.MultiChoice;
        var binary = exercise.Type == LearnFastDomainConstants.ExerciseTypes.TrueFalse;
        IReadOnlyList<string> options = binary ? ["✓", "✗"] : exercise.Options ?? [];
        var selected = draft.Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < options.Count; i++)
        {
            var token = binary ? (i == 0 ? "true" : "false") : i.ToString(CultureInfo.InvariantCulture);
            if (!choice && !binary)
            {
                controls.Children.Add(new Text($"{token} · {options[i]}") { Style = $"color:{p.Ink};" });
                continue;
            }
            controls.Children.Add(UiPrimitives.Button(p, layout, options[i],
                selected.Contains(token) ? UiButtonVariant.Primary : UiButtonVariant.Secondary, () =>
                {
                    if (exercise.Type == LearnFastDomainConstants.ExerciseTypes.MultiChoice)
                    {
                        if (!selected.Add(token)) selected.Remove(token);
                        save(string.Join(",", selected.Order(StringComparer.Ordinal)), true);
                    }
                    else save(token, true);
                }));
        }
        if (exercise.Type == Types.OpenEnded)
        {
            controls.Children.Add(new TextArea
            {
                Value = draft, AriaLabel = label ?? exercise.Prompt, OnFocus = _ => focus?.Invoke(),
                Style = FieldStyle(p) + "width:100%; min-height:92px;",
                OnInput = ev => save(ev.Value ?? string.Empty, false)
            });
        }
        else if (options.Count == 0 || (!choice && !binary))
        {
            controls.Children.Add(new Input
            {
                Value = draft,
                AriaLabel = label ?? exercise.Prompt,
                OnFocus = _ => focus?.Invoke(),
                Style = FieldStyle(p) + "width:100%;",
                OnInput = ev => save(ev.Value ?? string.Empty, false)
            });
        }
        return controls;
    }

    /// <summary>按题面顺序展示所有项目，已选位置由学习者的操作决定。老题只有编号时也能逐个选择。</summary>
    private static Node Order(ThemePalette p, AdaptiveLayoutProfile layout, ExercisePayload ex, string draft, Action<string, bool> save)
    {
        var order = GradingEngine.ReadOrder(ex, draft).ToList();
        var count = GradingEngine.ItemCount(ex);
        string Title(int index) => ExerciseAnswer.OptionLabel(ex, index);
        var controls = new Div { Style = "display:flex; flex-direction:column; gap:8px; width:100%;" };
        controls.Children.Add(new Text(AppStrings.Format("exercise.order", order.Count, count)) { Style = $"color:{p.MutedInk};" });
        if (order.Count > 0)
            controls.Children.Add(new Text(string.Join(" → ", order.Select(Title))) { Style = $"color:{p.Ink}; font-weight:600;" });
        var items = AnswerRow();
        for (var i = 0; i < count; ++i)
        {
            var index = i;
            var position = order.IndexOf(index);
            items.Children.Add(UiPrimitives.Button(p, layout, position < 0 ? Title(index) : $"{position + 1} · {Title(index)}",
                position < 0 ? UiButtonVariant.Secondary : UiButtonVariant.TintSuccess, () =>
                {
                    if (!order.Remove(index)) order.Add(index);
                    Save();
                }));
        }
        controls.Children.Add(items);
        var actions = AnswerRow();
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.order_undo"), UiButtonVariant.Secondary,
            () => { if (order.Count > 0) order.RemoveAt(order.Count - 1); Save(); }, compact: true, enabled: order.Count > 0));
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.clear"), UiButtonVariant.Ghost,
            () => save("", true), compact: true, enabled: draft.Length > 0));
        controls.Children.Add(actions);
        return controls;

        void Save() => save(string.Join(",", order.Select(i => i.ToString(CultureInfo.InvariantCulture))), true);
    }

    internal static Div AnswerRow() => new() { Style = "display:flex; flex-direction:row; gap:8px; flex-wrap:wrap; align-items:center; width:100%;" };

    internal static string FieldStyle(ThemePalette p) =>
        $"padding:10px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border}; border-radius:8px; min-width:0;";

    public static Node Practice(ThemePalette p, AdaptiveLayoutProfile layout, ExerciseCardState card,
        Action<ExerciseCardState> submit, Action refresh, Action? focus = null, Action? askTutor = null, Action? onAssisted = null,
        bool canGradeWithModel = false)
    {
        var ex = card.Exercise;
        var children = new List<Node> { Editor(p, layout, ex, card.InputText, (text, redraw) =>
        {
            var previous = card.LastResult;
            var wasEmpty = string.IsNullOrWhiteSpace(card.InputText);
            var hadScores = card.RubricInputs.Count != 0;
            card.InputText = text;
            if (redraw || previous != card.LastResult || ex.Type == Types.OpenEnded &&
                (wasEmpty != string.IsNullOrWhiteSpace(text) || hadScores && card.RubricInputs.Count == 0))
                refresh();
        }, focus) };
        var actions = new Div { Style = "display:flex; flex-direction:row; gap:8px; flex-wrap:wrap;" };
        if (ex.Type == Types.OpenEnded)
            children.Add(Rubric(p, layout, card, submit, canGradeWithModel, refresh, onAssisted));
        else actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.submit"), UiButtonVariant.Primary, () => submit(card)));
        if (card.RevealedHintCount < ex.Hints.Count)
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.hint"), UiButtonVariant.Secondary,
                () => { card.RevealNextHint(); onAssisted?.Invoke(); refresh(); }));
        if (ex.Type != Types.OpenEnded && card.AttemptsUsed > 0 && !card.ShowSolution)
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.solution"), UiButtonVariant.Secondary,
                () => { card.RevealSolution(); onAssisted?.Invoke(); refresh(); }));
        if (askTutor is not null)
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("tutor.ask_hint"), UiButtonVariant.TintInfo, askTutor));
        children.Add(actions);
        foreach (var hint in ex.Hints.Take(card.RevealedHintCount))
            children.Add(new Text(hint) { Style = $"color:{p.MutedInk};" });
        if (card.LastResult is { } result)
        {
            var feedback = DiagnosticLocalizer.FormatGrade(result);
            children.Add(UiPrimitives.AlertBanner(p, feedback,
                result.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct ? UiTone.Success : UiTone.Warning));
        }
        if (card.Assessment is { } assessment) children.Add(AssessmentDetails(p, ex, assessment));
        if (card.ShowSolution && ex.Type != Types.OpenEnded)
        {
            children.Add(new Text(AppStrings.Format("study.ask_answer", ExerciseAnswerText.Format(ex))) { Style = $"color:{p.Ink};" });
            if (!string.IsNullOrWhiteSpace(ex.Solution)) children.Add(new Text(ex.Solution) { Style = $"color:{p.Ink};" });
        }
        return UiPrimitives.SectionCard(p, layout, title: ex.Prompt, children: children.ToArray());
    }
}
