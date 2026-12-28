using System.Globalization;
using AwAUI.UI;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Core.Editing;
using LearnFast.Core.Validation;
using Operations = LearnFast.Contracts.LearnFastDomainConstants.CourseEditOperations;

namespace LearnFast.App.UI.Pages;

/// <summary>改课目标始终由稳定编号定位。离线计划显示具体规则，用户的自由文本只作本地备注。</summary>
public sealed partial class CourseHistoryAndEditView
{
    public IReadOnlyList<TopicFilePayload> Topics { get; init; } = [];
    public CourseManifestPayload? Manifest { get; init; }
    public string? DefaultTopicId { get; init; }
    public string? DefaultLessonId { get; init; }
    public bool LocalRules { get; init; }
    public bool Busy { get; init; }
    public string? ConfirmingPlanId { get; init; }
    public Action<string, string, string, CourseEditOptions>? OnCreatePlan { get; init; }
    private readonly State<string> _topicId = new("");
    private readonly State<string> _lessonId = new("");
    private readonly State<string> _exerciseId = new("");
    private readonly State<string> _count = new("");
    private readonly State<int> _difficulty = new(0);
    private readonly State<string> _picker = new("");

    private static string OperationLabel(string operation) => AppStrings.Get("edit.op_" + operation);

    private Node BuildForm()
    {
        var p = Palette;
        var layout = Layout;
        var operation = _operation.Value;
        var buttons = Row();
        foreach (var op in new[] { Operations.AddExercise, Operations.AddCard, Operations.UpdateExercise,
            Operations.UpdateLesson, Operations.DeleteExercise })
            buttons.Children.Add(UiPrimitives.Button(p, layout, OperationLabel(op),
                op == operation ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                () => { _picker.Value = ""; SelectOperation(op); }, compact: true));

        var fields = new List<Node> { buttons };
        var topic = Topics.FirstOrDefault(t => t.TopicId == _topicId.Value)
            ?? Topics.FirstOrDefault(t => t.TopicId == DefaultTopicId) ?? Topics.FirstOrDefault();
        if (topic is null)
        {
            fields.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("action.no_course"), UiTone.Neutral));
            return UiPrimitives.SectionCard(p, layout, children: fields.ToArray());
        }
        var lesson = topic.Lessons.FirstOrDefault(l => l.Id == _lessonId.Value)
            ?? topic.Lessons.FirstOrDefault(l => l.Id == DefaultLessonId) ?? topic.Lessons.FirstOrDefault();
        var exercise = topic.Exercises.FirstOrDefault(e => e.Id == _exerciseId.Value) ?? topic.Exercises.FirstOrDefault();
        var needsExercise = operation is Operations.UpdateExercise or Operations.DeleteExercise;
        var usesLesson = !needsExercise && lesson is not null;
        var valid = (!needsExercise || exercise is not null) && (operation != Operations.UpdateLesson || lesson is not null);
        void Pick(string key, string id, IReadOnlyList<(string Id, string Label)> choices, Action<string> select)
        {
            var open = _picker.Value == key;
            var name = choices.First(c => c.Id == id).Label;
            fields.Add(new Text(AppStrings.Get(key) + " · " + name) { Style = $"font-size:14px; color:{p.Ink};" });
            if (choices.Count == 1) return;
            var row = Row();
            row.Children.Add(UiPrimitives.Button(p, layout, AppStrings.Get(open ? "edit.collapse" : "edit.change"),
                UiButtonVariant.TintInfo, () => _picker.Value = open ? "" : key, compact: true));
            fields.Add(row);
            if (!open) return;
            foreach (var option in choices)
                fields.Add(UiPrimitives.Button(p, layout, option.Label,
                    option.Id == id ? UiButtonVariant.TintInfo : UiButtonVariant.Secondary, () =>
                    {
                        select(option.Id);
                        _picker.Value = "";
                        OnOperationChanged?.Invoke();
                    }, compact: true, fullWidth: true));
        }

        Pick("edit.topic", topic.TopicId, Topics.Select(t => (t.TopicId,
            Manifest?.Topics.FirstOrDefault(s => s.Id == t.TopicId)?.Title ?? t.TopicId)).ToList(),
            id => { _topicId.Value = id; _lessonId.Value = _exerciseId.Value = ""; });
        if (usesLesson)
            Pick("edit.lesson", lesson!.Id, topic.Lessons.Select(l => (l.Id, l.Title)).ToList(), id => _lessonId.Value = id);
        if (needsExercise && exercise is not null)
            Pick("edit.exercise", exercise.Id, topic.Exercises.Select((e, i) => (e.Id, $"{i + 1}. {e.Prompt}")).ToList(), id => _exerciseId.Value = id);
        if (!valid) fields.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("edit.no_target"), UiTone.Warning));

        var style = $"padding: 10px 12px; border-radius: 8px; background-color: {p.Paper}; color: {p.Ink}; border: 1px solid {p.Border}; font-size: 13px; width: 100%; box-sizing: border-box;";
        int? count = null;
        if (TopicRevision.IsAddition(operation))
        {
            var available = operation == Operations.AddCard ? CourseScaleLimits.Default.MaxCards - topic.Cards.Count
                : CourseScaleLimits.Default.MaxExercises - topic.Exercises.Count;
            var number = _count.Value.Trim();
            fields.Add(new Text(AppStrings.Format("edit.count", Math.Max(0, available))) { Style = $"font-size:13px; color:{p.Ink};" });
            fields.Add(new Input
            {
                Value = _count.Value, Placeholder = LocalRules ? "1" : AppStrings.Get("edit.auto"),
                OnInput = e => _count.Value = e.Value ?? "", Style = style
            });
            if (int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var value)) count = value;
            if (available < 1 || number.Length > 0 && (count is null or <= 0 || count > available))
            {
                fields.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("edit.invalid_count"), UiTone.Warning));
                valid = false;
            }
        }
        int? difficulty = null;
        if (operation is Operations.AddExercise or Operations.UpdateExercise)
        {
            var row = Row();
            row.Children.Add(new Text(AppStrings.Get("edit.difficulty")) { Style = $"font-size:13px; color:{p.Ink};" });
            foreach (var choice in Enumerable.Range(0, 6))
                row.Children.Add(UiPrimitives.Button(p, layout, choice == 0 ? AppStrings.Get("edit.auto") : choice.ToString(CultureInfo.InvariantCulture),
                    _difficulty.Value == choice ? UiButtonVariant.Primary : UiButtonVariant.Secondary, () => _difficulty.Value = choice, compact: true));
            fields.Add(row);
            if (_difficulty.Value > 0) difficulty = _difficulty.Value;
        }
        var local = LocalRules || operation == Operations.DeleteExercise;
        if (local) fields.Add(UiPrimitives.AlertBanner(p, AppStrings.Get("edit.local_" + operation), UiTone.Neutral));
        fields.Add(new TextArea
        {
            Value = Instruction, Placeholder = AppStrings.Get(local ? "edit.note" : "edit.prompt_placeholder"),
            Style = "min-height:60px;" + style, OnInput = ev => OnInstructionChanged?.Invoke(ev.Value ?? "")
        });
        var options = new CourseEditOptions(count, difficulty, needsExercise ? exercise?.Id : null, usesLesson ? lesson?.Id : null);
        fields.Add(UiPrimitives.Button(p, layout, AppStrings.Get(Busy ? "edit.planning" : "edit.create_plan"), UiButtonVariant.Primary,
            () => OnCreatePlan?.Invoke(string.IsNullOrWhiteSpace(Instruction) ? OperationLabel(operation) : Instruction,
                operation, topic.TopicId, options), enabled: valid && !Busy));
        return UiPrimitives.SectionCard(p, layout, children: fields.ToArray());
    }

    private static Div Row() => new() { Style = "display:flex;flex-direction:row;flex-wrap:wrap;align-items:center;gap:8px;width:100%;" };
}
