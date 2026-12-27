using System.Globalization;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>练习与模考共用的答题控件。选项传递零基序号，文本答案保持原样送入判分器。</summary>
internal static class ExerciseResponse
{
    public static Node Editor(ThemePalette p, AdaptiveLayoutProfile layout, ExercisePayload exercise,
        string draft, Action<string> save, Action refresh, Action? focus = null)
    {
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
                        save(string.Join(",", selected.Order(StringComparer.Ordinal)));
                    }
                    else save(token);
                    refresh();
                }));
        }
        if (options.Count == 0 || (!choice && !binary))
        {
            controls.Children.Add(new Input
            {
                Value = draft,
                OnFocus = _ => focus?.Invoke(),
                Style = $"padding:10px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border}; border-radius:8px; width:100%;",
                OnInput = ev => save(ev.Value ?? string.Empty)
            });
        }
        return controls;
    }

    /// <summary>交卷后与练习共用同一评分面板。模型选项为显式发送动作。</summary>
    public static Node Rubric(ThemePalette p, AdaptiveLayoutProfile layout, ExerciseCardState card,
        Action<ExerciseCardState> submit)
    {
        var box = new Div { Style = "display:flex; flex-direction:column; gap:8px; width:100%;" };
        foreach (var criterion in card.Exercise.RubricCriteria ?? [])
        {
            box.Children.Add(new Text($"{criterion.Title} · 0–{criterion.MaxPoints:G}  {criterion.Description}") { Style = $"color:{p.Ink};" });
            box.Children.Add(new Input
            {
                Value = card.RubricInputs.GetValueOrDefault(criterion.Id, ""),
                OnInput = e => card.RubricInputs[criterion.Id] = e.Value ?? "",
                Style = $"padding:8px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border}; width:100px;"
            });
        }
        var actions = new Div { Style = "display:flex; flex-direction:row; gap:8px; flex-wrap:wrap;" };
        Add(RubricMethod.Self, "exercise.self");
        Add(RubricMethod.Single, "exercise.single");
        Add(RubricMethod.Multiple, "exercise.multi");
        box.Children.Add(actions);
        return box;

        void Add(RubricMethod method, string label) =>
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(label),
                method == RubricMethod.Self ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                () => { card.GradingMethod = method; submit(card); }, enabled: !card.AwaitingGrade));
    }

    public static Node Practice(ThemePalette p, AdaptiveLayoutProfile layout, ExerciseCardState card,
        Action<ExerciseCardState> submit, Action refresh, Action? focus = null)
    {
        var ex = card.Exercise;
        var children = new List<Node> { Editor(p, layout, ex, card.InputText, text => card.InputText = text, refresh, focus) };
        var actions = new Div { Style = "display:flex; flex-direction:row; gap:8px; flex-wrap:wrap;" };
        if (ex.Type == LearnFastDomainConstants.ExerciseTypes.OpenEnded) children.Add(Rubric(p, layout, card, submit));
        else actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.submit"), UiButtonVariant.Primary, () => submit(card)));
        if (card.RevealedHintCount < ex.Hints.Count)
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.hint"), UiButtonVariant.Secondary,
                () => { card.RevealNextHint(); refresh(); }));
        if (card.AttemptsUsed > 0 && !card.ShowSolution)
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.solution"), UiButtonVariant.Secondary,
                () => { card.RevealSolution(); refresh(); }));
        children.Add(actions);
        foreach (var hint in ex.Hints.Take(card.RevealedHintCount))
            children.Add(new Text(hint) { Style = $"color:{p.MutedInk};" });
        if (card.LastResult is { } result)
        {
            var feedback = DiagnosticLocalizer.Format(result.DiagnosticCode, result.Feedback ?? $"{result.Score:P0}");
            children.Add(UiPrimitives.AlertBanner(p, feedback,
                result.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct ? UiTone.Success : UiTone.Warning));
        }
        if (card.ShowSolution) children.Add(new Text(ex.Solution) { Style = $"color:{p.Ink};" });
        return UiPrimitives.SectionCard(p, layout, title: ex.Prompt, children: children.ToArray());
    }
}
