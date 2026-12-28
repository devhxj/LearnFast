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
    /// <summary>回调的第二个参数指示选项样式需要立即重绘，调用方合并预览与保存，一次操作只提交一次。</summary>
    public static Node Editor(ThemePalette p, AdaptiveLayoutProfile layout, ExercisePayload exercise,
        string draft, Action<string, bool> save, Action? focus = null, string? label = null)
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
                        save(string.Join(",", selected.Order(StringComparer.Ordinal)), true);
                    }
                    else save(token, true);
                }));
        }
        if (options.Count == 0 || (!choice && !binary))
        {
            controls.Children.Add(new Input
            {
                Value = draft,
                AriaLabel = label ?? exercise.Prompt,
                OnFocus = _ => focus?.Invoke(),
                Style = $"padding:10px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border}; border-radius:8px; width:100%;",
                OnInput = ev => save(ev.Value ?? string.Empty, false)
            });
        }
        return controls;
    }

    /// <summary>交卷后与练习共用同一评分面板。模型选项为显式发送动作。</summary>
    public static Node Rubric(ThemePalette p, AdaptiveLayoutProfile layout, ExerciseCardState card,
        Action<ExerciseCardState> submit, Action? refresh = null)
    {
        var box = new Div { Style = "display:flex; flex-direction:column; gap:8px; width:100%;" };
        foreach (var criterion in card.Exercise.RubricCriteria ?? [])
        {
            box.Children.Add(new Text($"{criterion.Title} · 0–{criterion.MaxPoints:G}  {criterion.Description}") { Style = $"color:{p.Ink};" });
            box.Children.Add(new Input
            {
                Value = card.RubricInputs.GetValueOrDefault(criterion.Id, ""),
                OnInput = e =>
                {
                    var previous = card.LastResult;
                    card.UpdateRubricInput(criterion.Id, e.Value ?? "");
                    if (previous != card.LastResult) refresh?.Invoke();
                },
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
        Action<ExerciseCardState> submit, Action refresh, Action? focus = null, Action? askTutor = null, Action? onAssisted = null)
    {
        var ex = card.Exercise;
        var preview = ex.Type is LearnFastDomainConstants.ExerciseTypes.Numeric or LearnFastDomainConstants.ExerciseTypes.Expression;
        var children = new List<Node> { Editor(p, layout, ex, card.InputText, (text, choiceChanged) =>
        {
            var previous = card.LastResult;
            card.InputText = text;
            if (choiceChanged || preview || previous != card.LastResult) refresh();
        }, focus) };
        if (preview && card.LastResult is null && card.GetLiveParsePreview() is { Length: > 0 } parsed)
            children.Add(new Text(parsed) { Style = $"font-size:12px; color:{p.MutedInk};" });
        var actions = new Div { Style = "display:flex; flex-direction:row; gap:8px; flex-wrap:wrap;" };
        if (ex.Type == LearnFastDomainConstants.ExerciseTypes.OpenEnded) children.Add(Rubric(p, layout, card, submit, refresh));
        else actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.submit"), UiButtonVariant.Primary, () => submit(card)));
        if (card.RevealedHintCount < ex.Hints.Count)
            actions.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get("exercise.hint"), UiButtonVariant.Secondary,
                () => { card.RevealNextHint(); onAssisted?.Invoke(); refresh(); }));
        if (card.AttemptsUsed > 0 && !card.ShowSolution)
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
        if (card.ShowSolution) children.Add(new Text(ex.Solution) { Style = $"color:{p.Ink};" });
        return UiPrimitives.SectionCard(p, layout, title: ex.Prompt, children: children.ToArray());
    }
}
