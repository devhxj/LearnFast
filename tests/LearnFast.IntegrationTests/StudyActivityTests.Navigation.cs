using AwAUI.Platform;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Core.Scheduling;
using LearnFast.Infrastructure.Cook;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed partial class StudyActivityTests
{
    private MainPage CoursePage(string tab) => new()
    {
        Runtime = _runtime, InitialTab = tab, InitialLanguage = "zh-Hans", SystemPrefersReducedMotion = true
    };

    [Theory]
    [InlineData(420)]
    [InlineData(1280)]
    public async Task CourseOverviewAndMapKeepTheSameLessonDraftAndHideUnpublishedTopics(int width)
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        var course = await OpenAsync();
        var manifest = course.Manifest;
        var first = manifest.Topics[0];
        var hidden = manifest.Topics[1] with { Status = "needs_review" };
        var today = CourseWorkspace.LocalDate(DateTimeOffset.UtcNow);
        await _runtime.CourseRepository.SaveManifestAsync(manifest with { Topics = [first, hidden], ExamDate = today }, cancellationToken: Ct);
        using var ui = new InteractionWindow(width, 1280);
        var page = CoursePage(MainPage.TabCourses);
        ui.Mount(page);
        ui.WaitFor("课程总览");
        ui.Click("课程总览");
        ui.WaitFor("仅保留了 3 条引用摘录");
        Assert.True(ui.Has("1 / 2 个主题可学 · 共 1 课"));
        Assert.True(ui.Has($"{manifest.Title} · 今天考试 · {today}"));
        Assert.True(ui.Has("尚未评估"));
        Assert.True(ui.Has("暂不可学"));
        Assert.False(ui.Has(course.Topics[1].Lessons[0].Title));
        ui.Click("▾ " + first.Title);
        Assert.False(ui.Has("认识参考角"));
        ui.Click("▸ " + first.Title);
        ui.Click("查看资料");
        Assert.True(ui.Has(manifest.Citations.Values.First().Quote!));
        ui.Click("下一条");
        Assert.True(ui.Has(manifest.Citations.Values.ElementAt(1).Quote!));
        ui.Click("认识参考角");
        ui.WaitFor("课程目录");
        var study = Assert.IsType<StudyPageState>(page.StudyState);
        ui.TypeKey(PhysicalKey.ArrowRight);
        Assert.True(study.CurrentStepHasBlockingAsk);
        ui.TypeKey(PhysicalKey.KeyA);
        ui.Click("课程目录");
        ui.WaitFor("收起目录");
        Assert.True(ui.Has("暂不可学"));
        ui.Click("收起目录");
        ui.Click("课程总览");
        ui.WaitFor("继续学习");
        ui.Click("认识参考角");
        Assert.Same(study, page.StudyState);
        ui.TypeKey(PhysicalKey.Enter);
        Assert.Equal("correct", study.AnswerFor(study.CurrentBlocks[0])?.Outcome);
        ui.TypeKey(PhysicalKey.Enter);
        ui.WaitFor("本课小结");
        Assert.True(ui.Has("已读到当前课程的最后一课。"));
        Assert.False(ui.Has("下一课 · 单位圆与恒等式"));
    }

    [Fact]
    public async Task CourseWithoutLessonsOpensTheSelectedPracticeAndReturnsToOverview()
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        var course = await OpenAsync(topic => topic.TopicId == "t02" ? topic with { Lessons = [] } : topic);
        using var ui = new InteractionWindow(420, 1100);
        var page = CoursePage(MainPage.TabCourseOverview);
        ui.Mount(page);
        ui.WaitFor("专项练习");
        ui.Click("专项练习");
        ui.WaitFor(course.Topics[1].Exercises[0].Prompt);
        Assert.Null(page.StudyState);
        ui.Click("课程总览");
        ui.WaitFor("课程目录");
        ui.Click("认识参考角");
        ui.WaitFor("什么是参考角");
        Assert.Equal("t01", page.StudyState?.Topic.TopicId);
    }

    [Fact]
    public async Task LastStepQuestionGatesSummaryAndNextLessonSavesUnverifiedRead()
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        var course = await OpenAsync(topic => topic.Lessons[0].Steps.Count > 1
            ? topic with { Lessons = [topic.Lessons[0] with { Steps = topic.Lessons[0].Steps.Take(2).ToList() }] }
            : topic);
        var lesson = course.Topics[0].Lessons[0];
        using (var ui = new InteractionWindow(1270, 1260))
        {
            var page = CoursePage(MainPage.TabStudy);
            ui.Mount(page);
            ui.WaitFor("课程目录");
            Assert.False(ui.Has("本课小结"));
            ui.TypeKey(PhysicalKey.ArrowRight);
            Assert.True(page.StudyState?.CurrentStepHasBlockingAsk);
            Assert.False(ui.Has("本课小结"));
            Assert.False(ui.Has("下一课 · 单位圆与恒等式"));
            ui.TypeKey(PhysicalKey.KeyA);
            ui.TypeKey(PhysicalKey.Enter);
            ui.WaitFor("本课小结");
            Assert.True(ui.Has("本次答对 1 题"));
            Assert.True(ui.Has("• " + lesson.Steps[0][2].Markdown));
            ui.Click("下一课 · 单位圆与恒等式");
            ui.WaitFor("单位圆坐标");
            Assert.Equal("t02", page.StudyState?.Topic.TopicId);
            Assert.True(ui.Has("已读到当前课程的最后一课。"));
            ui.Click("课程目录");
            Assert.True(ui.Has("已读，未检查"));
            Assert.False(ui.Has("已掌握"));
        }
        var saved = await _runtime.CourseRepository.LoadProgressAsync(course.Manifest.Id, Ct);
        Assert.Equal("t02", saved.LastTopicId);
        Assert.Equal("l02", saved.LastLessonId);
        var previous = saved.ConceptStates[lesson.Id];
        Assert.True(previous.PassedUnchecked);
        Assert.False(ConceptMasteryTracker.IsMastered(previous));
        Assert.Single(previous.UsedExerciseIds);
    }

    [Fact]
    public async Task MaterialsShowConfirmedUncitedPagesByReadingOrderAndLinkToHistory()
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        var course = await OpenAsync();
        var source = BuiltinSampleCourseFactory.Create().SeedSource;
        var original = source.Pages[0];
        await _runtime.CourseRepository.SaveSourceAsync(course.Manifest.Id, source with
        {
            Pages =
            [
                original, original with { PageNumber = 2, Status = "pending_check", Text = "未确认的内容" },
                original with { PageNumber = 9, Text = "未被课文引用的第九页" }
            ]
        }, Ct);
        using var ui = new InteractionWindow(1280, 1420);
        var page = CoursePage(MainPage.TabCourseOverview);
        ui.Mount(page);
        ui.WaitFor("已确认 2 页或片段");
        ui.Capture("course-overview");
        ui.Click("查看资料");
        ui.WaitFor("第 1 / 2 条");
        ui.Type("资料序号", "9");
        ui.Click("跳转");
        Assert.True(ui.Has("请输入 1 到 2 之间的序号。"));
        ui.Click("下一条");
        Assert.False(ui.Has("未确认的内容"));
        Assert.True(ui.Has("未被课文引用的第九页"));
        ui.Type("资料序号", "1");
        ui.Click("跳转");
        Assert.True(ui.Has("第 1 / 2 条"));
        Assert.False(ui.Has("未被课文引用的第九页"));
        ui.Click("版本历史");
        ui.WaitFor("增量改课与版本历史");
        Assert.Equal(MainPage.TabCourseEdit, page.ActiveTabId);
    }

    [Theory]
    [InlineData("纯阅读", StudyWalkMode.Reading)]
    [InlineData("自由浏览", StudyWalkMode.Free)]
    public async Task BrowsingAcrossTopicsKeepsTheGuidedBookmark(string mode, StudyWalkMode expected)
    {
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        var course = await OpenAsync();
        await course.SaveStudyAsync();
        using (var ui = new InteractionWindow(1250, 1000))
        {
            var page = CoursePage(MainPage.TabStudy);
            ui.Mount(page);
            ui.WaitFor("课程目录");
            ui.Click(mode);
            if (expected == StudyWalkMode.Free)
            {
                ui.Click("课程目录");
                ui.Capture("study-course-map");
                ui.Click("单位圆与恒等式");
            }
            else
            {
                ui.Reveal("下一课 · 单位圆与恒等式", "button");
                ui.Click("下一课 · 单位圆与恒等式");
            }
            ui.WaitFor("单位圆坐标");
            Assert.Equal(expected, page.StudyState?.Mode);
        }
        var saved = await _runtime.CourseRepository.LoadProgressAsync(course.Manifest.Id, Ct);
        Assert.Equal("l01", saved.LastLessonId);
        Assert.False(saved.ConceptStates["l01"].PassedUnchecked);
        Assert.Empty(saved.ConceptStates["l01"].UsedExerciseIds);
    }
}
