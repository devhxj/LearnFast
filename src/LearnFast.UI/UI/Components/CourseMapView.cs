using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Exercises;
using LearnFast.Core.Layout;
using LearnFast.Core.Scheduling;

namespace LearnFast.App.UI.Components;

/// <summary>总览和阅读侧栏共用目录。主题按清单顺序显示，尚未公开的主题只有标题和状态。</summary>
internal sealed partial class CourseMapView : Component
{
    public required CourseWorkspace Course { get; init; }
    public required ThemePalette Palette { get; set; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public IReadOnlyList<TopicMasteryStatPayload> Stats { get; set; } = [];
    public Action<string, string?>? OnSelect { get; set; }
    public int Revision { get; set; }
    private readonly HashSet<string> _collapsed = new(StringComparer.Ordinal);

    protected override Node Build()
    {
        var p = Palette;
        var topics = Course.Topics.ToDictionary(t => t.TopicId, StringComparer.Ordinal);
        var stats = Stats.ToDictionary(t => t.TopicId, StringComparer.Ordinal);
        var currentTopic = Course.CurrentTopicId;
        var root = Column(12);
        foreach (var summary in Course.Manifest.Topics)
        {
            var id = summary.Id;
            var topic = topics.GetValueOrDefault(id);
            var active = currentTopic == id;
            var group = Column(6);
            group.Key = id;
            var collapsed = _collapsed.Contains(id);
            if (topic is null)
            {
                group.Children.Add(new Text(summary.Title) { Style = $"color:{p.MutedInk}; font-weight:600;" });
                group.Children.Add(UiPrimitives.Badge(p, AppStrings.Get("course.unavailable"), UiTone.Neutral));
                root.Children.Add(group);
                continue;
            }
            group.Children.Add(UiPrimitives.Button(p, Layout, (collapsed ? "▸ " : "▾ ") + summary.Title,
                active ? UiButtonVariant.TintInfo : UiButtonVariant.Ghost, () =>
                {
                    if (!_collapsed.Add(id)) _collapsed.Remove(id);
                    Invalidate();
                }, compact: true, fullWidth: true, wrapLabel: true));
            if (Course.Progress.TopicMastery.ContainsKey(id) && stats.TryGetValue(id, out var stat))
            {
                group.Children.Add(new Text($"{stat.MeanMastery * 100:F0}% · {UiPrimitives.LocalizeStatus(stat.Level)}")
                    { Style = $"font-size:12px; color:{p.MutedInk};" });
                group.Children.Add(UiPrimitives.ProgressBar(p, stat.MeanMastery, p.Moss, 4));
            }
            else group.Children.Add(Muted(AppStrings.Get("course.unassessed")));
            if (!collapsed)
            {
                foreach (var lesson in topic.Lessons)
                {
                    var current = active && Course.Study?.Lesson.Id == lesson.Id;
                    var state = Course.LessonProgress(id, lesson.Id);
                    var row = Column(4);
                    row.Key = lesson.Id;
                    row.Children.Add(UiPrimitives.Button(p, Layout, lesson.Title, current ? UiButtonVariant.Primary : UiButtonVariant.Secondary,
                        () => OnSelect?.Invoke(id, lesson.Id), compact: true, fullWidth: true, wrapLabel: true));
                    row.Children.Add(Muted(AppStrings.Get(LessonLabel(state))));
                    group.Children.Add(row);
                }
                if (topic.Lessons.Count == 0 && topic.Exercises.Any(ExerciseEligibility.CanPractice))
                    group.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("study.practice"), UiButtonVariant.Secondary,
                        () => OnSelect?.Invoke(id, null), compact: true));
            }
            root.Children.Add(group);
        }
        return root;

        Text Muted(string label) => new(label) { Style = $"font-size:12px; color:{p.MutedInk};" };
    }

    private static string LessonLabel(ConceptStatePayload? state) => state switch
    {
        { } current when ConceptMasteryTracker.IsMastered(current) => "status.mastered",
        { PassedUnchecked: true } => "course.read",
        { NeedsReteach: true } => "course.retry",
        { UsedExerciseIds.Count: > 0 } => "status.learning",
        _ => "course.unassessed"
    };

    private static Div Column(int gap) => new() { Style = $"display:flex; flex-direction:column; width:100%; min-width:0; gap:{gap}px;" };
}
