using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.Events;
using LearnFast.Core.Validation;
using Xunit;
using Channels = LearnFast.Contracts.LearnFastDomainConstants.EventChannels;
using Topic = LearnFast.Contracts.LearnFastDomainConstants.TopicStatuses;
using End = LearnFast.Contracts.LearnFastDomainConstants.RunEndReasons;
using Stages = LearnFast.Contracts.LearnFastDomainConstants.CookStages;

namespace LearnFast.IntegrationTests;

public sealed partial class CookInterventionTests
{
    /// <summary>在第二个主题已经写盘、最后的主题尚未发布时打开课程。第二道栅栏将定稿和就绪通知分开。</summary>
    [Fact]
    public async Task StudyingWhileGenerationContinuesKeepsInputFocusReviewCardAndBookmark()
    {
        using var runtime = Open();
        var page = new MainPage { Runtime = runtime, InitialTab = MainPage.TabNewCourse, SystemPrefersReducedMotion = true };
        await page.PrepareMaterialsAsync("角的大小与单位圆", []);
        page.IngestState!.ConfirmAllEligiblePages();
        await page.RunCookAsync(false);
        Assert.NotNull(page.OutlineEditor);
        var total = page.OutlineEditor.Draft.Topics.Count;
        Assert.True(total >= 3);
        using var more = new ManualResetEventSlim();
        using var finish = new ManualResetEventSlim();
        var ready = 0;
        var timeout = 0;
        using var progress = runtime.EventBus.Subscribe<CookProgressEventPayload>(Channels.CookProgress, msg =>
        {
            if (msg.TopicStatus == Topic.Ready && Interlocked.Increment(ref ready) == 2 &&
                !more.Wait(TimeSpan.FromSeconds(25), Ct)) Interlocked.Increment(ref timeout);
        });
        using var stages = runtime.EventBus.Subscribe<CookStageEventPayload>(Channels.CookStage, msg =>
        {
            if (msg.Stage == Stages.FinalizeCourse && !finish.Wait(TimeSpan.FromSeconds(25), Ct)) Interlocked.Increment(ref timeout);
        });
        using var language = AppStrings.PushScopedCulture("zh-Hans");
        Task running;
        using (var ui = new InteractionWindow(1330, 1024))
        {
            ui.Mount(page);
            running = page.RunCookAsync(true);
            try
            {
                ui.WaitUntil(() => Volatile.Read(ref ready) >= 2, "第二个主题写盘");
                var learn = AppStrings.Get("cook.learn_now");
                ui.WaitFor(learn);
                ui.Click(learn);
                ui.WaitUntil(() => page.ActiveTabId == MainPage.TabStudy && page.StudyState is not null, "提前学习");
                ui.Frame();
                var study = page.StudyState!;
                Assert.Equal(2, study.Manifest.Topics.Count(t => t.Status == Topic.Ready));
                var exercise = study.Topic.Exercises[0];
                ui.Reveal(exercise.Prompt, "textbox");
                ui.Type(exercise.Prompt, "34.");
                var field = Assert.IsType<InputElement>(ui.Host.Root.FocusManager.FocusedElement);
                var review = page.ReviewState!;
                var previous = review.CurrentCard;
                review.Flip();
                var tutor = page.TutorState!;
                tutor.DraftInput = "还没发出去";
                more.Set();
                ui.WaitUntil(() => page.StudyState!.Manifest.Topics.All(t => t.Status == Topic.Ready), "定稿前已经显示全部已就绪主题");
                ui.Frame();
                Assert.True(page.CookState!.IsRunning);
                Assert.Same(study, page.StudyState);
                Assert.Same(previous, review.CurrentCard);
                Assert.True(review.ShowingBack);
                Assert.Equal(total * CourseScaleProfile.Compact.Cards.Min, review.CardCatalog.Count);
                Assert.Same(tutor, page.TutorState);
                Assert.Equal("还没发出去", tutor.DraftInput);
                Assert.Same(field, ui.Host.Root.FocusManager.FocusedElement);
                ui.TypeFocused("5");
                Assert.Equal("34.5", field.Value);
                finish.Set();
                ui.WaitUntil(() => page.CookState!.IsTerminal && running.IsCompleted, "完成定稿");
                ui.Frame();
                Assert.Equal(MainPage.TabStudy, page.ActiveTabId);
                Assert.Same(study, page.StudyState);
                Assert.Equal(0, study.CurrentStepIndex);
                Assert.Same(field, ui.Host.Root.FocusManager.FocusedElement);
                Assert.Equal(0, timeout);
            }
            finally
            {
                more.Set();
                finish.Set();
                ui.WaitUntil(() => running.IsCompleted, "写作线程退出");
            }
        }
        await running;
        Assert.Equal(End.Completed, page.CookState!.EndReason);
    }
}
