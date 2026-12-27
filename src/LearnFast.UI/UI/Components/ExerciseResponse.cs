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

    public static Node Practice(ThemePalette p, AdaptiveLayoutProfile layout, ExerciseCardState card,
        Action<ExerciseCardState> submit, Action refresh, Action? focus = null)
    {
        var ex = card.Exercise;
        var children = new List<Node> { Editor(p, layout, ex, card.InputText, text => card.InputText = text, refresh, focus) };
        var actions = new Div { Style = "display:flex; flex-direction:row; gap:8px; flex-wrap:wrap;" };
        actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.submit"), UiButtonVariant.Primary, () => submit(card)));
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
