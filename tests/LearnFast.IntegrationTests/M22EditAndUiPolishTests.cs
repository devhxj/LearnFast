using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Grading;
using LearnFast.Core.Scheduling;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Editing;
using LearnFast.Infrastructure.Git;
using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class M22EditAndUiPolishTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task IncrementalEditPlan_AppliesWithGitCommit_UndoesViaThreeWayMergeAndRecoversIncompleteUndo()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-m22-edit-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
            await repo.SaveManifestAsync(manifest, cancellationToken: ct);
            foreach (var t in topics)
            {
                await repo.SaveTopicAsync(manifest.Id, t, cancellationToken: ct);
            }

            var git = new GitCourseHistoryService();
            var courseDir = repo.GetCourseDirectory(manifest.Id);
            git.CommitCourseSnapshot(courseDir, "cook: initial finalize");

            var editService = new CourseEditService(repo, new GradingEngine(), git);

            // 1. 新增练习计划（auto 模式允许免二次确认）
            var addPlan = await editService.CreatePlanAsync(
                manifest.Id,
                "补充一道单位圆巩固题",
                activeTopicId: "t01",
                approvalMode: "auto",
                requestedOperation: LearnFastDomainConstants.CourseEditOperations.AddExercise,
                utcNow: BaseNow,
                cancellationToken: ct);
            Assert.NotEmpty(addPlan.Items);
            Assert.False(addPlan.Items[0].RequiresConfirm);
            Assert.NotEmpty(addPlan.Items[0].DiffLines);

            var appliedAdd = await editService.ApplyPlanAsync(manifest.Id, addPlan.PlanId, new HashSet<string>(), utcNow: BaseNow.AddSeconds(5), cancellationToken: ct);
            Assert.Equal(LearnFastDomainConstants.CourseEditPlanStatuses.Completed, appliedAdd.Status);
            Assert.NotNull(appliedAdd.AppliedCommitSha);

            var commitsAfterAdd = git.ListCommits(courseDir);
            Assert.True(commitsAfterAdd.Count >= 2);
            var diff = git.GetCommitDiff(courseDir, appliedAdd.AppliedCommitSha!);
            Assert.NotNull(diff);
            Assert.NotEmpty(diff!.DiffLines);

            // 2. 覆盖更新计划：即使处于 auto 模式也必须二次确认
            var updatePlan = await editService.CreatePlanAsync(
                manifest.Id,
                "提升第一题难度",
                activeTopicId: "t01",
                approvalMode: "auto",
                requestedOperation: LearnFastDomainConstants.CourseEditOperations.UpdateExercise,
                utcNow: BaseNow.AddSeconds(10),
                cancellationToken: ct);
            Assert.True(updatePlan.Items[0].RequiresConfirm);

            var itemIds = updatePlan.Items.Select(i => i.ItemId).ToHashSet(StringComparer.Ordinal);
            var blocked = await editService.ApplyPlanAsync(manifest.Id, updatePlan.PlanId, itemIds, doubleConfirmedForOverwriteOrUntrusted: false, utcNow: BaseNow.AddSeconds(12), cancellationToken: ct);
            Assert.Equal(LearnFastDomainConstants.CourseEditPlanStatuses.Partial, blocked.Status);

            var appliedUpdate = await editService.ApplyPlanAsync(manifest.Id, updatePlan.PlanId, itemIds, doubleConfirmedForOverwriteOrUntrusted: true, utcNow: BaseNow.AddSeconds(15), cancellationToken: ct);
            Assert.Equal(LearnFastDomainConstants.CourseEditPlanStatuses.Completed, appliedUpdate.Status);

            // 3. 三方合并撤销：先正常撤销更新计划（不改写 Git 历史，生成新提交）
            var undoOk = await editService.UndoPlanAsync(manifest.Id, updatePlan.PlanId, BaseNow.AddSeconds(20), ct);
            Assert.True(undoOk.Succeeded);
            Assert.False(undoOk.Conflicts.Count > 0);
            Assert.NotNull(undoOk.UndoCommitSha);
            Assert.True(git.ListCommits(courseDir).Count >= 4);

            // 4. 模拟撤销中途崩溃留下的 in_progress 事务，启动恢复应自动回滚到底
            var crashedUndo = new CourseEditUndoRecordPayload
            {
                UndoId = "undo-crash01",
                PlanId = addPlan.PlanId,
                CourseId = manifest.Id,
                Status = LearnFastDomainConstants.UndoTransactionStatuses.InProgress,
                Files = [new CourseUndoFileEntryPayload("topics/t01.json", addPlan.Items[0].BeforeText!, Applied: false)],
                StartedAtUtc = BaseNow.AddSeconds(30)
            };
            var editsPath = Path.Combine(courseDir, "edits", "undo-crash01.json");
            await AtomicJsonStore.WriteAsync(editsPath, crashedUndo, ContractsJsonContext.Default.CourseEditUndoRecordPayload, 1, 1, cancellationToken: ct);

            var recoveredCount = await editService.RecoverIncompleteUndosAsync(manifest.Id, ct);
            Assert.Equal(1, recoveredCount);
            var topicAfterRecover = await repo.LoadTopicAsync(manifest.Id, "t01", ct);
            Assert.Equal(topics[0].Exercises.Count, topicAfterRecover!.Exercises.Count);

            // 5. 放弃未应用计划
            var pendingPlan = await editService.CreatePlanAsync(manifest.Id, "待放弃计划", "t01", "manual", utcNow: BaseNow.AddSeconds(40), cancellationToken: ct);
            var abandoned = await editService.AbandonPlanAsync(manifest.Id, pendingPlan.PlanId, BaseNow.AddSeconds(45), ct);
            Assert.Equal(LearnFastDomainConstants.CourseEditPlanStatuses.Abandoned, abandoned.Status);
        }
        finally
        {
            DeleteDirectoryForce(dir.FullName);
        }
    }

    [Fact]
    public void GlobalShortcutsAndStreamingBufferAndReviewKeysWorkCleanly()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var allCards = topics.SelectMany(t => t.Cards).ToDictionary(c => c.Id, StringComparer.Ordinal);
        var snap = new ReviewsSnapshotPayload
        {
            Cards = allCards.Keys.ToDictionary(id => id, id => new FsrsCardStatePayload { CardId = id, DueUtc = BaseNow }, StringComparer.Ordinal)
        };
        var review = new ReviewSessionState(allCards, snap, new Fsrs6Scheduler());
        review.LoadDailyQueue(BaseNow, "2026-12-25");

        var page = new MainPage
        {
            InitialTab = MainPage.TabToday,
            ReviewState = review
        };

        Assert.True(page.HandleShortcut("2", primaryModifier: true));
        Assert.Equal(MainPage.TabCourses, page.ActiveTabId);
        Assert.True(page.HandleShortcut("k", primaryModifier: true));
        Assert.Equal(MainPage.TabSearch, page.ActiveTabId);
        Assert.True(page.HandleShortcut(",", primaryModifier: true));
        Assert.Equal(MainPage.TabSettings, page.ActiveTabId);
        Assert.True(page.HandleShortcut("n", primaryModifier: true));
        Assert.Equal(MainPage.TabNewCourse, page.ActiveTabId);
        Assert.True(page.HandleShortcut("5", primaryModifier: true));
        Assert.Equal(MainPage.TabTutor, page.ActiveTabId);

        // 输入法组字期间绝不触发快捷键
        Assert.False(page.HandleShortcut("1", primaryModifier: true, isComposing: true));
        Assert.Equal(MainPage.TabTutor, page.ActiveTabId);

        // 复习页单键：Space 翻转、3 评分、Z 撤销（输入框聚焦时不抢键）
        Assert.True(page.HandleShortcut("3", primaryModifier: true));
        Assert.Equal(MainPage.TabReview, page.ActiveTabId);
        Assert.False(page.HandleShortcut(" ", primaryModifier: false, focusInTextInput: true));
        Assert.True(page.HandleShortcut(" ", primaryModifier: false));
        Assert.True(review.ShowingBack);
        Assert.True(page.HandleShortcut("3", primaryModifier: false));
        Assert.True(review.CanUndo);
        Assert.True(page.HandleShortcut("z", primaryModifier: false));
        Assert.False(review.CanUndo);

        // 流式导师缓冲增量追加并由 ApplyTurnResult 清空收尾
        var tutorState = new TutorPageState { CourseId = manifest.Id };
        tutorState.BeginStreaming();
        tutorState.AppendStreamingToken("单位圆");
        tutorState.AppendStreamingToken("半径为 1。");
        Assert.True(tutorState.IsStreaming);
        Assert.Equal("单位圆半径为 1。", tutorState.StreamingReplyText);
        tutorState.ApplyTurnResult(
            "单位圆是什么？",
            new TutorTurnResultPayload
            {
                ConversationId = "c1",
                Mode = LearnFastDomainConstants.TutorSessionModes.Main,
                ReplyText = tutorState.StreamingReplyText,
                MemoryPreview = new MemorySelectionPreviewPayload([], [], 0, 1800),
                EndReason = LearnFastDomainConstants.RunEndReasons.Completed
            },
            BaseNow);
        Assert.False(tutorState.IsStreaming);
        Assert.Empty(tutorState.StreamingReplyText);
    }

    [Theory]
    [InlineData(MainPage.TabCourseEdit, "warm_paper")]
    [InlineData(MainPage.TabCourseEdit, "pine_ink")]
    [InlineData(MainPage.TabStudy, "warm_paper")]
    public void HeadlessRendersCourseEditAndStudyWithEmbeddedTutor(string tab, string themeMode)
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast M2.2", Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var study = new StudyPageState(manifest, topics[0], topics[0].Lessons[0]);
        var tutorState = new TutorPageState
        {
            CourseId = manifest.Id,
            CourseTitle = manifest.Title,
            SideQuestionExcerpt = "参考角总是锐角。"
        };
        tutorState.BeginStreaming();
        tutorState.AppendStreamingToken("正在生成回答片段…");

        var plans = new[]
        {
            new CourseEditPlanPayload
            {
                PlanId = "edit-demo01",
                CourseId = manifest.Id,
                UserInstruction = "补充一道巩固练习",
                ApprovalMode = "manual",
                Items =
                [
                    new CourseEditItemPayload
                    {
                        ItemId = "i1",
                        TopicId = "t01",
                        RelativePath = "topics/t01.json",
                        Operation = LearnFastDomainConstants.CourseEditOperations.AddExercise,
                        Summary = "新增练习题",
                        DiffLines = ["- old", "+ new"]
                    }
                ]
            }
        };
        var commits = new[]
        {
            new CourseCommitSummaryPayload("abcdef1234567", "abcdef1", "cook: initial finalize", "LearnFast", BaseNow)
        };

        host.Mount(new MainPage
        {
            SoftwareMode = true,
            InitialTab = tab,
            InitialThemeMode = themeMode,
            StudyState = study,
            TutorState = tutorState,
            EditPlans = plans,
            CommitHistory = commits
        });
        host.RunFrame();

        var snapshot = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snapshot);
        Assert.Equal(1024, snapshot.Width);
        Assert.Equal(680, snapshot.Height);

        var px = snapshot.GetPixel(1000, 650);
        if (themeMode == "pine_ink")
        {
            Assert.True(px.R < 0.35f && px.G < 0.35f);
        }
        else
        {
            Assert.True(px.R > 0.75f && px.G > 0.70f);
        }
    }

    private static void DeleteDirectoryForce(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        foreach (var file in Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }
}
