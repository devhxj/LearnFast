using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Components;

/// <summary>模拟考的计时与作答进度。题目数量固定，答题与标记变化由父视图传入，读秒不扫描整张试卷。</summary>
public sealed partial class ExamStatusView : Component
{
    public required ExamSessionState Session { get; init; }
    public required ThemePalette Palette { get; set; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public required int Unanswered { get; set; }
    public required int Flagged { get; set; }

    protected override void OnMount()
    {
        base.OnMount();
        Session.CountdownChanged += Invalidate;
    }

    protected override void OnUnmount()
    {
        Session.CountdownChanged -= Invalidate;
        base.OnUnmount();
    }

    protected override Node Build()
    {
        var exam = Session.Instance;
        var minutes = exam.RemainingSeconds / 60;
        var seconds = exam.RemainingSeconds % 60;
        var count = exam.QuestionIds.Count;
        var label = AppStrings.Format("exam.in_progress_status", $"{minutes:D2}", $"{seconds:D2}", count, Flagged);
        return UiPrimitives.SectionCard(Palette, Layout, label,
            headerRight: UiPrimitives.Badge(Palette, $"{minutes:D2}:{seconds:D2}", UiTone.Info),
            children: [UiPrimitives.ProgressBar(Palette, (count - Unanswered) / (double)Math.Max(1, count), Palette.Moss, heightPx: 5)]);
    }
}
