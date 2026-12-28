using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Core.Layout;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.App.UI.Components;

/// <summary>公式和数值共享的符号键盘，按当前选区操作原生输入框。切换题目会创建新的光标和历史记录。</summary>
internal sealed partial class MathAnswerEditor : Component
{
    public required ThemePalette Palette { get; set; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public required ExercisePayload Exercise { get; init; }
    public required string Draft { get; set; }
    public required string Label { get; set; }
    public required Action<string, bool> Save { get; set; }
    public Action? OnAnswerFocus { get; set; }
    private readonly Ref<Element> _input = new();
    private readonly State<bool> _expanded = new(false);
    private long _revision;

    protected override Node Build()
    {
        var p = Palette;
        var controls = new Div { Style = "display:flex; flex-direction:column; gap:6px; width:100%;" };
        controls.Children.Add(new Input
        {
            Ref = _input, Value = Draft, AriaLabel = Label, OnFocus = _ => OnAnswerFocus?.Invoke(),
            Style = ExerciseResponse.FieldStyle(p) + "width:100%;", OnInput = e => Update(e.Value ?? "")
        });
        var status = ExerciseResponse.AnswerRow();
        status.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(_expanded.Value ? "exercise.hide_symbols" : "exercise.symbols"),
            _expanded.Value ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary, () => _expanded.Value = !_expanded.Value, compact: true));
        if (ExerciseCardState.DescribeInput(Exercise, Draft) is { Length: > 0 } parsed)
            status.Children.Add(new Text(parsed) { Style = $"color:{p.MutedInk}; font-size:13px; flex:1; min-width:96px;" });
        controls.Children.Add(status);
        if (!_expanded.Value) return controls;

        var keys = ExerciseResponse.AnswerRow();
        if (Exercise.Type == Types.Numeric)
        {
            foreach (var token in new[] { "−", ".", "/", "%", "e", "e−" }) Add(token);
            if (Exercise.Unit is { Length: > 0 } unit) Add(unit);
        }
        else
        {
            foreach (var token in new[] { "+", "−", "×", "÷", "^", "!", "π" }) Add(token);
            foreach (var name in Exercise.Variables ?? []) Add(name);
            foreach (var fn in new[] { "", "sqrt", "sin", "cos", "tan", "ln", "abs" }) Add(fn + "()", wrap: true);
        }
        controls.Children.Add(keys);
        return controls;

        void Add(string symbol, bool wrap = false) =>
            keys.Children.Add(UiPrimitives.Button(p, Layout, symbol, UiButtonVariant.Secondary, () => Insert(symbol, wrap), compact: true));
    }

    private void Update(string text)
    {
        ++_revision;
        Save(text, true);
    }

    private void Insert(string symbol, bool wrap)
    {
        if (_input.Current is not InputElement { IsComposing: false } input) return;
        var start = input.SelectionStart;
        var end = input.SelectionEnd;
        var text = wrap ? symbol[..^1] + input.SelectedText + ")" : symbol;
        var caret = start + text.Length - (wrap && start == end ? 1 : 0);
        var before = _revision;
        input.Focus();
        if (!input.ReplaceRange(start, end, text, preserveHistory: true)) return;
        input.SetSelectionRange(caret, caret);
        // 由编辑器维护撤销栈。后端若同步发送 Input 事件，不能再手工提交一次。
        if (_revision == before) Update(input.Value);
    }
}
