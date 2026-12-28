using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Course;
using LearnFast.Core.Watercolor;
using LearnFast.Infrastructure.Cook;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class FilmPlaybackTests
{
    private static (StudyPageState Study, ContentBlockPayload Film) Create()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var lesson = topics[0].Lessons[0];
        var film = lesson.Steps[2].Single(b => b.Type == "film");
        return (new(manifest, topics[0], lesson), film);
    }

    [Fact]
    public void ReadAloudDoesNotExposeHiddenTextOrUnknownBlocksAndPreservesSceneBoundaries()
    {
        var (study, film) = Create();
        var ask = study.Lesson.Steps[1].Single();
        var lesson = study.Lesson with
        {
            Steps = [[ask, new() { Type = "text", Markdown = "揭示后可见。" },
                new() { Type = "future", Text = "未支持的内容" }, film]]
        };
        var page = new StudyPageState(study.Manifest, study.Topic, lesson);
        Assert.Empty(StudyNarration.Plan(page));
        Assert.NotNull(page.AnswerAsk(ask, 1));
        var plan = StudyNarration.Plan(page);
        Assert.Equal("揭示后可见。", plan[0].Text);
        Assert.Equal(film.Scenes!.Select(s => s.Caption), plan.Skip(1).Select(p => p.Text));
        Assert.All(plan.Skip(1), p => Assert.Same(page.Playback(film), p.Film));
        Assert.Equal([0, 1, 2], plan.Skip(1).Select(p => p.Scene));
    }

    [Fact]
    public void IndependentPlaybackNeverRunsPastPendingNarrationOrALockedQuestion()
    {
        var (study, film) = Create();
        var second = film with { Title = "第二段" };
        var ask = study.Lesson.Steps[1].Single();
        var page = new StudyPageState(study.Manifest, study.Topic, study.Lesson with { Steps = [[film, ask, second]] });
        var one = page.Playback(film);
        var two = page.Playback(second);
        page.AdvanceFilms(4);
        Assert.Equal(4, one.Frame);
        Assert.Equal(0, two.Frame);
        one.Narrate(0, 4, reducedMotion: false);
        page.AnswerAsk(ask, 0);
        page.AdvanceFilms(40);
        Assert.Equal(4 * WatercolorFilmClock.Fps - 1, one.Frame);
        Assert.False(one.Playing);
        Assert.Equal(40, two.Frame);
        two.Seek(12);
        var scrubbed = two.Evaluate(false);
        two.Seek(2);
        two.TogglePlayback();
        two.Advance(10);
        Assert.Equal(scrubbed, two.Evaluate(false));
        one.Narrate(1, 8, reducedMotion: true);
        Assert.True(one.Pages);
        Assert.Equal(150, one.Evaluate(true).RotationDeg);
        Assert.Equal(8 * WatercolorFilmClock.Fps, one.Evaluate(true).SceneTotalFrames);
        one.EndNarration(true);
        Assert.Equal((4 + 8) * WatercolorFilmClock.Fps - 1, one.Frame);
        one.SetNarrationDuration(0, 6);
        Assert.Equal(1, one.Index);
        Assert.Equal(63, one.Evaluate(false).SceneLocalFrame);
        Assert.Equal(12, two.Frame);
    }

    [Theory]
    [InlineData("zh-Hans", false)]
    [InlineData("en", false)]
    [InlineData("ko", true)]
    [InlineData("ja", true)]
    public void PlayerSupportsManualNavigationOnPhone(string locale, bool reduced)
    {
        using var culture = AppStrings.PushScopedCulture(locale);
        var (study, film) = Create();
        var player = study.Playback(film);
        using var window = new InteractionWindow(375, 660);
        window.Mount(new WatercolorFilmView { Playback = player, Layout = window.Layout, Palette = ThemePalette.WarmPaper, ReducedMotion = reduced });
        Assert.Equal(!reduced, window.Has(AppStrings.Get("study.film_pause")));
        if (!reduced)
        {
            window.Click(AppStrings.Get("study.film_pause"));
            Assert.False(player.Playing);
            var slider = window.Bounds(AppStrings.Get("study.film_seek"));
            window.Click(new AwAUI.Point(slider.X + slider.Width / 2, slider.Y + slider.Height / 2));
            Assert.InRange(player.Frame, player.TotalFrames / 2 - 1, player.TotalFrames / 2 + 1);
            window.Click(AppStrings.Get("study.film_reset"));
            Assert.Equal(0, player.Frame);
            window.Click(AppStrings.Get("study.film_pages"));
            Assert.True(player.Pages);
        }
        window.Click(AppStrings.Get("study.film_next_scene"));
        Assert.Equal(1, player.Index);
        Assert.True(window.Has(film.Scenes![1].Caption));
        window.Capture($"film-page-{locale}");
        window.Click(AppStrings.Get("study.film_next_scene"));
        Assert.Equal(2, player.Index);
        window.Click(AppStrings.Get("study.film_prev_scene"));
        Assert.Equal(1, player.Index);
        window.Click(AppStrings.Get("study.film_reset"));
        Assert.Equal(0, player.Frame);
        if (!reduced)
        {
            window.Click(AppStrings.Get("study.film_play"));
            Assert.True(player.Playing);
            Assert.False(player.Pages);
        }
    }
}
