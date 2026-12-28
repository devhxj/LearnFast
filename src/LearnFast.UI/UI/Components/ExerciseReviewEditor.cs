using System.Text.Json;
using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Core.Cook;
using LearnFast.Core.Layout;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.App.UI.Components;

/// <summary>按原题指纹隔离输入。此组件只能请求差异预览，写入和撤销沿用课程编辑审批流程。</summary>
internal sealed partial class ExerciseReviewEditor : Component
{
    public required ThemePalette Palette { get; init; }
    public required AdaptiveLayoutProfile Layout { get; init; }
    public required ExercisePayload Exercise { get; init; }
    public required CourseManifestPayload Manifest { get; init; }
    public int Index { get; init; }
    public int Count { get; init; }
    public bool Busy { get; init; }
    public bool CanRecheck { get; init; }
    public Action<int>? OnSelect { get; init; }
    public Action<ExerciseResolution, string>? OnResolve { get; init; }
    private readonly State<bool> _correct = new(false);
    private string _answer = "";
    private string _solution = "";

    protected override Node Build()
    {
        var p = Palette;
        var ex = Exercise;
        var topic = Manifest.Topics.FirstOrDefault(t => t.Id == ex.TopicId)?.Title;
        var body = new List<Node>();
        if (Count > 1)
        {
            var nav = Bar();
            nav.Children.Add(Button("edit.review_previous", () => OnSelect?.Invoke(Index - 1), enabled: Index > 0));
            nav.Children.Add(Button("edit.review_next", () => OnSelect?.Invoke(Index + 1), enabled: Index < Count - 1));
            body.Add(nav);
        }
        body.Add(new Text(ex.Prompt) { Style = $"font-size:16px; font-weight:600; color:{p.Ink};" });
        if (ExerciseReview.RequiresAnswer(ex))
            body.Add(Label(AppStrings.Format("edit.original_key", Original(ex))));
        if (!string.IsNullOrWhiteSpace(ex.Solution)) body.Add(Label(AppStrings.Format("edit.original_solution", ex.Solution)));
        foreach (var id in ex.Refs.Distinct(StringComparer.Ordinal))
            if (Manifest.Citations.GetValueOrDefault(id) is { Quote.Length: > 0 } citation)
                body.Add(Label($"〔{id}〕{citation.Quote}"));
        body.Add(Label(AppStrings.Get("edit.dispute_hint")));
        var actions = Bar();
        if (!_correct.Value)
        {
            actions.Children.Add(Button("edit.review_confirm", () => Submit(ReviewAction.Confirm, "edit.review_confirm"), UiButtonVariant.Success));
            if (ExerciseReview.RequiresAnswer(ex))
            {
                actions.Children.Add(Button("edit.review_correct", () => _correct.Value = true, UiButtonVariant.Primary));
                if (CanRecheck)
                {
                    body.Add(Label(AppStrings.Get("edit.review_price")));
                    actions.Children.Add(Button("edit.review_recheck", () => Submit(ReviewAction.Recheck, "edit.review_recheck")));
                }
            }
            actions.Children.Add(Button("edit.review_delete", () => Submit(ReviewAction.Delete, "edit.review_delete"), UiButtonVariant.TintDanger));
        }
        else
        {
            var label = AppStrings.Get("edit.review_answer");
            body.Add(Label(label));
            body.Add(ExerciseResponse.Editor(p, Layout, ex, _answer, (answer, redraw) =>
            {
                _answer = answer;
                if (redraw) Invalidate();
            }, label: label));
            body.Add(new TextArea
            {
                Value = _solution, AriaLabel = AppStrings.Get("edit.review_solution"), Placeholder = AppStrings.Get("edit.review_solution"),
                Style = $"padding:10px;color:{p.Ink};background-color:{p.Paper};border:1px solid {p.Border};width:100%;min-height:60px;",
                OnInput = e => _solution = e.Value ?? ""
            });
            actions.Children.Add(Button("edit.review_preview", () => Submit(ReviewAction.Correct, "edit.review_correct"), UiButtonVariant.Primary));
            actions.Children.Add(Button("cook.cancel", () => _correct.Value = false));
        }
        body.Add(actions);
        return UiPrimitives.SectionCard(p, Layout, title: AppStrings.Format("edit.dispute_title", Index + 1, Count),
            subtitle: topic, children: body.ToArray());

        Node Label(string value) => new Text(value) { Style = $"font-size:13px; color:{p.MutedInk};" };
        Node Button(string key, Action click, UiButtonVariant style = UiButtonVariant.Secondary, bool enabled = true) =>
            UiPrimitives.Button(p, Layout, AppStrings.Get(key), style, click, compact: true, enabled: enabled && !Busy);
        void Submit(ReviewAction action, string key) =>
            OnResolve?.Invoke(ExerciseResolution.For(ex, action, _answer, _solution), AppStrings.Get(key));
    }

    private static Div Bar() => new() { Style = "display:flex;flex-direction:row;flex-wrap:wrap;align-items:center;gap:8px;" };

    private static string Original(ExercisePayload ex)
    {
        string Option(JsonElement index) => index.ValueKind == JsonValueKind.Number && index.TryGetInt32(out var i)
            && ex.Options is { } options && i >= 0 && i < options.Count ? options[i] : index.ToString();
        if (ex.Type == Types.ShortAnswer && ex.AcceptedAnswers is { Count: > 0 } answers)
            return string.Join(" / ", answers.Append(ex.Answer?.ToString()).Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        if (ex.Answer is not { } key) return AppStrings.Get("common.unknown");
        return key.ValueKind switch
        {
            JsonValueKind.True => "✓", JsonValueKind.False => "✗",
            JsonValueKind.Array => string.Join(ex.Type == Types.Ordering ? " → " : " · ",
                key.EnumerateArray().Select(i => ex.Type is Types.Ordering or Types.MultiChoice ? Option(i) : i.ToString())),
            JsonValueKind.Object => string.Join(" · ", key.EnumerateObject().Select(p => $"{p.Name} → {p.Value}")),
            _ => ex.Type == Types.SingleChoice ? Option(key) : $"{key} {ex.Unit}".Trim()
        };
    }
}
