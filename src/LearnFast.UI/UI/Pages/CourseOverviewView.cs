using System.Globalization;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Learning;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Layout;

namespace LearnFast.App.UI.Pages;

/// <summary>从当前课程会话进入学习、复习和历史。总览不重新打开课程，未提交的作答仍归原会话所有。</summary>
internal sealed partial class CourseOverviewView : Component
{
    public required CourseWorkspace Course { get; init; }
    public required ThemePalette Palette { get; set; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public ISourcePageReader? Reader { get; set; }
    public IReadOnlyList<TopicMasteryStatPayload> Stats { get; set; } = [];
    public ExamCountdownPayload? Countdown { get; set; }
    public int Revision { get; set; }
    public required Action<string> OnNavigate { get; set; }
    public required Action<string, string?> OnSelect { get; set; }

    protected override Node Build()
    {
        var p = Palette;
        var topics = Course.Topics;
        var root = new Div { Style = $"display:flex; flex-direction:column; gap:{Layout.SectionGapPx}px; width:100%; min-width:0;" };
        root.Children.Add(UiPrimitives.PageHeader(p, Layout, Course.Manifest.Title,
            AppStrings.Format("course.scope", topics.Count, Course.Manifest.Topics.Count, topics.Sum(t => t.Lessons.Count))));
        if (Countdown is { } exam) root.Children.Add(UiPrimitives.ExamCountdown(p, exam));
        var actions = Row();
        AddAction(AppStrings.Get("today.continue_cta"), MainPage.TabStudy, UiButtonVariant.Primary);
        AddAction(AppStrings.Format("course.review", Course.Review.RemainingCount), MainPage.TabReview);
        AddAction(AppStrings.Get("nav.exam"), MainPage.TabExam);
        AddAction(AppStrings.Get("course.history"), MainPage.TabCourseEdit);
        root.Children.Add(actions);
        root.Children.Add(UiPrimitives.SectionCard(p, Layout, AppStrings.Get("course.map"), children:
        [
            new CourseMapView
            {
                Course = Course, Layout = Layout, Palette = p, Stats = Stats, Revision = Revision, OnSelect = OnSelect
            }
        ]));
        // 新主题发布时清单和所附引文可能一起变更。只替换资料列表，保留目录的折叠状态。
        root.Children.Add(new CourseMaterialsView
        {
            Key = Course.Manifest, Course = Course, Reader = Reader, Palette = p, Layout = Layout
        });
        return root;

        void AddAction(string label, string tab, UiButtonVariant variant = UiButtonVariant.Secondary) =>
            actions.Children.Add(UiPrimitives.Button(p, Layout, label, variant, () => OnNavigate(tab)));
    }

    private static Div Row() => new() { Style = "display:flex; flex-direction:row; flex-wrap:wrap; align-items:center; gap:8px;" };
}

/// <summary>只在课程总览挂载时加载资料索引。序号是已确认内容的阅读顺序，原页号与时间戳仍由出处组件解释。</summary>
internal sealed partial class CourseMaterialsView : Component
{
    public required CourseWorkspace Course { get; init; }
    public required ThemePalette Palette { get; set; }
    public required AdaptiveLayoutProfile Layout { get; set; }
    public ISourcePageReader? Reader { get; set; }
    private CancellationTokenSource? _loading;
    private IReadOnlyList<CourseMaterial>? _materials;
    private CourseMaterial? _selected;
    private int _position;
    private string _jump = "";
    private bool _invalid;
    private bool _failed;

    protected override void OnMount()
    {
        base.OnMount();
        _loading = new();
        _ = LoadAsync(_loading.Token);
    }

    protected override void OnUnmount()
    {
        _loading?.Cancel();
        _loading?.Dispose();
        _loading = null;
        base.OnUnmount();
    }

    private async Task LoadAsync(CancellationToken token)
    {
        if (Root?.Host?.Dispatcher is not { } dispatcher) return;
        IReadOnlyList<CourseMaterial>? materials;
        try { materials = await Course.ReadMaterialsAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            materials = null;
        }
        if (token.IsCancellationRequested) return;
        dispatcher.Post(() =>
        {
            if (token.IsCancellationRequested || !IsMounted) return;
            _failed = materials is null;
            _materials = materials;
            Invalidate();
        });
    }

    protected override Node Build()
    {
        var p = Palette;
        var items = new List<Node>();
        if (_materials is not { Count: > 0 })
        {
            var message = _failed ? "course.source_error" : _materials is null ? "course.load_sources" : "course.no_sources";
            items.Add(new Text(AppStrings.Get(message)) { Style = $"color:{p.MutedInk};" });
        }
        foreach (var source in _materials ?? [])
        {
            var open = _selected == source;
            var row = new Div { Key = source.SourceId, Style = "display:flex; flex-direction:column; gap:8px; width:100%; min-width:0;" };
            row.Children.Add(new Text(source.Title) { Style = $"color:{p.Ink}; font-weight:600; overflow-wrap:anywhere;" });
            row.Children.Add(new Text(AppStrings.Format(source.ExcerptsOnly ? "course.excerpts" : "course.confirmed", source.Locations.Count))
                { Style = $"color:{p.MutedInk}; font-size:13px;" });
            if (source.Locations.Count > 0)
                row.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get(open ? "common.collapse" : "course.browse"),
                    UiButtonVariant.Secondary, () => Select(open ? null : source, 0), compact: true));
            if (open)
            {
                if (source.Locations.Count > 1) AddNavigation(row, source);
                row.Children.Add(new SourceCitationView
                {
                    Key = (source.SourceId, _position), Reader = Reader, CourseId = Course.Manifest.Id,
                    Citation = source.Locations[_position], Palette = p, Layout = Layout
                });
            }
            items.Add(row);
        }
        return UiPrimitives.SectionCard(p, Layout, AppStrings.Get("course.sources"), children: [.. items]);
    }

    private void Select(CourseMaterial? source, int position)
    {
        if (source is not null && (position < 0 || position >= source.Locations.Count)) return;
        _selected = source;
        _position = position;
        _jump = "";
        _invalid = false;
        Invalidate();
    }

    private void AddNavigation(Div parent, CourseMaterial source)
    {
        var p = Palette;
        var count = source.Locations.Count;
        var row = new Div { Style = "display:flex; flex-direction:row; flex-wrap:wrap; align-items:center; gap:8px;" };
        row.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("course.previous_location"), UiButtonVariant.Secondary,
            () => Select(source, _position - 1), compact: true, enabled: _position > 0));
        row.Children.Add(new Text(AppStrings.Format("course.position", _position + 1, count)) { Style = $"color:{p.Ink};" });
        row.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("course.next_location"), UiButtonVariant.Secondary,
            () => Select(source, _position + 1), compact: true, enabled: _position + 1 < count));
        row.Children.Add(new Input
        {
            Value = _jump, AriaLabel = AppStrings.Get("course.jump_position"),
            Style = $"width:72px; padding:8px; border-radius:8px; color:{p.Ink}; background-color:{p.Paper}; border:1px solid {p.Border};",
            OnInput = ev => _jump = ev.Value ?? ""
        });
        row.Children.Add(UiPrimitives.Button(p, Layout, AppStrings.Get("course.jump"), UiButtonVariant.Secondary, () =>
        {
            if (int.TryParse(_jump, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n >= 1 && n <= count)
                Select(source, n - 1);
            else { _invalid = true; Invalidate(); }
        }, compact: true));
        parent.Children.Add(row);
        if (_invalid) parent.Children.Add(UiPrimitives.AlertBanner(p, AppStrings.Format("course.invalid_position", count), UiTone.Warning));
    }
}
