using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.Agent.Runners;
using LearnFast.App.State;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Grading;
using LearnFast.Core.Tutor;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Git;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using LearnFast.Infrastructure.Tutor;
using Microsoft.Extensions.AI;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed partial class M21TutorEndToEndAndUiTests
{
    private static readonly DateTimeOffset BaseNow = new(2026, 12, 25, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task G7BaselineTutorTurn_UsesLexicalRetrievalCitesVerifiedSourcesAndFiltersHallucinations()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-m21-g7-");
        try
        {
            var (repo, retrieval, memRepo, convRepo, manifest, _) = await SeedCourseAndIndexAsync(dir.FullName, ct);

            // 1. 工具模式 + ScriptedTutorFakeChatClient（嵌入与重排均关闭，走纯 FTS5 词法检索）
            var grading = new GradingEngine();
            var toolRunner = new TutorRoleRunner(() => new ScriptedTutorFakeChatClient(supportsTools: true), grading);
            var tutor = new TutorService(
                repo,
                retrieval,
                memRepo,
                convRepo,
                toolRunner,
                grading,
                () => new CapabilityProfile { SupportsTools = true, ContextWindowTokens = 8192 });

            var result = await tutor.SendTurnAsync(new TutorTurnRequestPayload
            {
                ConversationId = "conv-main",
                CourseId = manifest.Id,
                UserPrompt = "请解释参考角的核心定义",
                ActiveTopicId = "t01"
            }, BaseNow, ct);

            Assert.Equal(LearnFastDomainConstants.RunEndReasons.Completed, result.EndReason);
            Assert.False(result.UsedHybridRetrieval);
            Assert.False(result.TurnHasUntrustedExternalInput);
            Assert.NotEmpty(result.Citations);
            Assert.Equal(0, result.RejectedCitationCount);

            // 2. 无工具回退模式 + 伪造引用编号 [c999] 必须被宿主过滤并计数（不变量 2）
            var hallucinatingClient = new FakeChatClient([
                FakeChatTurn.Text("这里有一个伪造引用 [c999]，请核对。")
            ]);
            var noToolRunner = new TutorRoleRunner(() => hallucinatingClient, grading);
            var noToolTutor = new TutorService(
                repo,
                retrieval,
                memRepo,
                convRepo,
                noToolRunner,
                grading,
                () => new CapabilityProfile { SupportsTools = false, ContextWindowTokens = 8192 });

            var filtered = await noToolTutor.SendTurnAsync(new TutorTurnRequestPayload
            {
                ConversationId = "conv-notool",
                CourseId = manifest.Id,
                UserPrompt = "给我总结参考角"
            }, BaseNow, ct);

            Assert.Equal(1, filtered.RejectedCitationCount);
            Assert.DoesNotContain("[c999]", filtered.ReplyText, StringComparison.Ordinal);
            Assert.Contains("[无效引用已过滤]", filtered.ReplyText, StringComparison.Ordinal);

            // 3. 练习提示语境：提供启发式提示但不泄露最终答案
            var hintResult = await tutor.SendTurnAsync(new TutorTurnRequestPayload
            {
                ConversationId = "conv-hint",
                CourseId = manifest.Id,
                UserPrompt = "这题我不会，请给点提示",
                ActiveTopicId = "t01",
                ActiveExerciseId = "e01",
                ActiveExercisePrompt = "150° 的参考角是多少？",
                StudentAttempt = "60°"
            }, BaseNow, ct);
            Assert.Contains("提示", hintResult.ReplyText, StringComparison.Ordinal);
            Assert.DoesNotContain("30°", hintResult.ReplyText, StringComparison.Ordinal);
        }
        finally
        {
            DeleteDirectoryForce(dir.FullName);
        }
    }

    [Fact]
    public async Task SideQuestionIsEphemeralMemoryFreeAndToolFree_AndPromotePersistsExplicitly()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-m21-side-");
        try
        {
            var (repo, retrieval, memRepo, convRepo, manifest, _) = await SeedCourseAndIndexAsync(dir.FullName, ct);
            await memRepo.SaveAsync(new MemoryStorePayload
            {
                Entries =
                [
                    new MemoryEntryPayload
                    {
                        Id = "m1",
                        Layer = LearnFastDomainConstants.MemoryLayers.Preference,
                        Content = "秘密记忆哨兵_XYZ987",
                        CreatedAtUtc = BaseNow
                    }
                ]
            }, cancellationToken: ct);

            var recorder = new ScriptedTutorFakeChatClient(supportsTools: true);
            var grading = new GradingEngine();
            var runner = new TutorRoleRunner(() => recorder, grading);
            var tutor = new TutorService(
                repo,
                retrieval,
                memRepo,
                convRepo,
                runner,
                grading,
                () => new CapabilityProfile { SupportsTools = true, ContextWindowTokens = 8192 });

            var sideResult = await tutor.AskSideQuestionAsync(new TutorTurnRequestPayload
            {
                ConversationId = "ephemeral-side",
                CourseId = manifest.Id,
                UserPrompt = "这句话怎么理解？",
                SideQuestionExcerpt = "终边相同的角三角函数值相等。",
                IsSideQuestion = true
            }, BaseNow, ct);

            Assert.Equal(LearnFastDomainConstants.TutorSessionModes.SideQuestion, sideResult.Mode);
            Assert.Empty(sideResult.PendingApprovals);
            Assert.Empty(sideResult.MemoryPreview.IncludedEntries);
            // 旁问未泄露任何记忆内容且未写入主历史仓储
            var sentTexts = string.Join("\n", recorder.RecordedRequests.SelectMany(r => r).Select(m => m.Text ?? string.Empty));
            Assert.DoesNotContain("秘密记忆哨兵_XYZ987", sentTexts, StringComparison.Ordinal);
            Assert.Null(await convRepo.LoadAsync(manifest.Id, "ephemeral-side", ct));

            // 显式「另存为对话」才落盘
            var promoted = await tutor.PromoteSideQuestionAsync(
                manifest.Id,
                "参考角摘录旁问",
                "终边相同的角三角函数值相等。",
                [
                    new TutorMessagePayload { MessageId = "u1", Role = "user", Text = "怎么理解？", CreatedAtUtc = BaseNow },
                    new TutorMessagePayload { MessageId = "a1", Role = "assistant", Text = sideResult.ReplyText, CreatedAtUtc = BaseNow }
                ],
                BaseNow,
                ct);
            Assert.NotNull(await convRepo.LoadAsync(manifest.Id, promoted.ConversationId, ct));
        }
        finally
        {
            DeleteDirectoryForce(dir.FullName);
        }
    }

    [Fact]
    public async Task MemoryPreviewMatchesPromptSelection_AndExternalTurnElevatesAllApprovalsToDoubleConfirm()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-m21-trust-");
        try
        {
            var (repo, retrieval, memRepo, convRepo, manifest, _) = await SeedCourseAndIndexAsync(dir.FullName, ct, externalOrigin: true);
            await memRepo.SaveAsync(new MemoryStorePayload
            {
                Entries =
                [
                    new MemoryEntryPayload
                    {
                        Id = "m_pref",
                        Layer = LearnFastDomainConstants.MemoryLayers.Preference,
                        Content = "用步骤列表讲解。",
                        CreatedAtUtc = BaseNow
                    },
                    new MemoryEntryPayload
                    {
                        Id = "m_secret",
                        Layer = LearnFastDomainConstants.MemoryLayers.Preference,
                        Content = "密码 123456 不要泄漏。",
                        CreatedAtUtc = BaseNow
                    }
                ]
            }, cancellationToken: ct);

            var recorder = new FakeChatClient([
                FakeChatTurn.ToolCall("propose", "propose_memory", new Dictionary<string, object?>
                    { ["payload_json"] = """{"layer":"preference","content":"请先列出结论再解释步骤。"}""" }),
                FakeChatTurn.Text("请确认这条学习偏好。")
            ]);
            var grading = new GradingEngine();
            var runner = new TutorRoleRunner(() => recorder, grading);
            var tutor = new TutorService(repo, retrieval, memRepo, convRepo, runner, grading,
                () => new CapabilityProfile { SupportsTools = true, ContextWindowTokens = 8192 });

            var preview = await tutor.PreviewMemorySelectionAsync(manifest.Id, "t01", BaseNow, cancellationToken: ct);
            var turn = await tutor.SendTurnAsync(new TutorTurnRequestPayload
            {
                ConversationId = "conv-ext",
                CourseId = manifest.Id,
                UserPrompt = "请记住我的学习偏好",
                ActiveTopicId = "t01"
            }, BaseNow, ct);

            // 预览与实际回合使用同一挑选结果，且敏感项默认被拦截
            Assert.Equal(preview.IncludedEntries.Select(e => e.Id), turn.MemoryPreview.IncludedEntries.Select(e => e.Id));
            Assert.Contains(turn.MemoryPreview.Items, i => i.EntryId == "m_secret" && !i.Included && i.ReasonCodes.Contains(LearnFastDomainConstants.MemoryReasonCodes.SensitivityBlocked));

            // 外部课程包回合污点 -> 所有审批强制二次确认
            Assert.True(turn.TurnHasUntrustedExternalInput);
            Assert.Single(turn.PendingApprovals);
            var approval = turn.PendingApprovals[0];
            Assert.True(approval.RequiresDoubleConfirm);
            Assert.Contains(LearnFastDomainConstants.MemoryReasonCodes.UntrustedTurnDeferred, approval.ReasonCodes);

            // 单次确认必须拒绝执行且不消耗令牌
            var singleTry = await tutor.ResolveApprovalAsync(approval.ApprovalId, approved: true, doubleConfirmed: false, BaseNow, ct);
            Assert.False(singleTry.Succeeded);
            Assert.Equal("double_confirm_required", singleTry.Status);

            // 二次确认成功执行并写入 memory.json，且重复消费被拒绝
            var doubleTry = await tutor.ResolveApprovalAsync(approval.ApprovalId, approved: true, doubleConfirmed: true, BaseNow, ct);
            Assert.True(doubleTry.Succeeded);
            var replay = await tutor.ResolveApprovalAsync(approval.ApprovalId, approved: true, doubleConfirmed: true, BaseNow, ct);
            Assert.False(replay.Succeeded);

            // 批量清除同样强制二次确认
            var bulk = await tutor.RequestBulkClearMemoryAsync(null, BaseNow, ct);
            Assert.True(bulk.RequiresDoubleConfirm);
            Assert.False((await tutor.ResolveApprovalAsync(bulk.ApprovalId, true, false, BaseNow, ct)).Succeeded);
            Assert.True((await tutor.ResolveApprovalAsync(bulk.ApprovalId, true, true, BaseNow, ct)).Succeeded);
            var (afterClear, _) = await memRepo.LoadAsync(ct);
            Assert.Empty(afterClear.Entries);
        }
        finally
        {
            DeleteDirectoryForce(dir.FullName);
        }
    }

    [Fact]
    public async Task ApprovalGuardsBaselineConflictExpiryGitCommitAndHighSchemaRefusal()
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-m21-apr-");
        try
        {
            var (repo, retrieval, memRepo, convRepo, manifest, _) = await SeedCourseAndIndexAsync(dir.FullName, ct);
            var git = new GitCourseHistoryService();
            var courseDir = repo.GetCourseDirectory(manifest.Id);
            git.CommitCourseSnapshot(courseDir, "initial");

            var grading = new GradingEngine();
            var runner = new TutorRoleRunner(() => new ScriptedTutorFakeChatClient(supportsTools: true), grading);
            var tutor = new TutorService(
                repo,
                retrieval,
                memRepo,
                convRepo,
                runner,
                grading,
                () => new CapabilityProfile { SupportsTools = true, ContextWindowTokens = 8192 },
                git,
                approvalTimeout: TimeSpan.FromMinutes(2));

            // 1. 审批通过保存新题并写入 Git 快照
            var turn1 = await tutor.SendTurnAsync(new TutorTurnRequestPayload
            {
                ConversationId = "conv-ex1",
                CourseId = manifest.Id,
                UserPrompt = "请给我出一道题巩固一下", RequestExercise = true,
                ActiveTopicId = "t01"
            }, BaseNow, ct);
            var apr1 = Assert.Single(turn1.PendingApprovals);
            var ok = await tutor.ResolveApprovalAsync(apr1.ApprovalId, approved: true, doubleConfirmed: false, BaseNow.AddSeconds(10), ct);
            Assert.True(ok.Succeeded);
            Assert.NotNull(ok.CommittedSha);

            var topicAfter = await repo.LoadTopicAsync(manifest.Id, "t01", ct);
            Assert.NotNull(turn1.ProposedExercise);
            Assert.Contains(topicAfter!.Exercises, e => e.Id == turn1.ProposedExercise.Id && e.Prompt == turn1.ProposedExercise.Prompt);

            // 2. 过期审批默认拒绝
            var apr2 = await tutor.RequestChangeAsync(manifest.Id,
                new TutorChangeRequest.Memory(LearnFastDomainConstants.MemoryLayers.Preference, "先给定义，再给例子。"),
                false, BaseNow, ct);
            Assert.NotNull(apr2);
            var expired = await tutor.ResolveApprovalAsync(apr2.ApprovalId, approved: true, doubleConfirmed: false, BaseNow.AddMinutes(3), ct);
            Assert.False(expired.Succeeded);
            Assert.Equal(LearnFastDomainConstants.ApprovalStatuses.Expired, expired.Status);

            // 3. 基线哈希冲突拒绝覆盖
            var turn3 = await tutor.SendTurnAsync(new TutorTurnRequestPayload
            {
                ConversationId = "conv-ex3",
                CourseId = manifest.Id,
                UserPrompt = "再出一道题", RequestExercise = true,
                ActiveTopicId = "t01"
            }, BaseNow, ct);
            var apr3 = Assert.Single(turn3.PendingApprovals);
            Assert.NotEqual(turn1.ProposedExercise.Id, apr3.Exercise?.Id);
            var currentTopic = await repo.LoadTopicAsync(manifest.Id, "t01", ct);
            var modifiedLessons = currentTopic!.Lessons.Select((l, i) => i == 0 ? l with { Title = l.Title + " (并发修改)" } : l).ToList();
            await repo.SaveTopicAsync(manifest.Id, currentTopic with { Lessons = modifiedLessons }, cancellationToken: ct);
            var conflict = await tutor.ResolveApprovalAsync(apr3.ApprovalId, approved: true, doubleConfirmed: false, BaseNow.AddSeconds(5), ct);
            Assert.False(conflict.Succeeded);
            Assert.Equal("baseline_conflict", conflict.Status);

            // 4. 高版本 memory.json 拒存
            await File.WriteAllTextAsync(memRepo.FilePath, """{"schema_version":999,"entries":[]}""", ct);
            await Assert.ThrowsAsync<SchemaVersionMismatchException>(() => memRepo.SaveAsync(new MemoryStorePayload(), cancellationToken: ct));
        }
        finally
        {
            DeleteDirectoryForce(dir.FullName);
        }
    }

    [Theory]
    [InlineData(TutorPanelMode.MainChat, "warm_paper")]
    [InlineData(TutorPanelMode.SideQuestion, "pine_ink")]
    [InlineData(TutorPanelMode.MemoryPreview, "warm_paper")]
    public void HeadlessRendersTutorViewAcrossModesAndThemes(TutorPanelMode mode, string themeMode)
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast M2.1 Tutor", Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var tutorState = new TutorPageState
        {
            CourseId = "sample",
            CourseTitle = "三角函数与单位圆",
            PanelMode = mode,
            ExerciseContextPrompt = "150° 的参考角是多少？",
            SideQuestionExcerpt = "参考角总是锐角。",
            MemoryPreview = new MemorySelectionPreviewPayload(
                [],
                [
                    new MemorySelectionItemPayload("m1", "preference", "先讲几何直觉。", true, false, [LearnFastDomainConstants.MemoryReasonCodes.GlobalPreference]),
                    new MemorySelectionItemPayload("m2", "short_term_focus", "已过期条目。", false, false, [LearnFastDomainConstants.MemoryReasonCodes.Expired])
                ],
                7,
                1800)
        };
        tutorState.ApplyTurnResult(
            "参考角怎么求？",
            new TutorTurnResultPayload
            {
                ConversationId = "c1",
                Mode = LearnFastDomainConstants.TutorSessionModes.Main,
                ReplyText = "第二象限角用 180° 减去原角 [cit_ref]。",
                Citations = [new TutorCitationPayload("cit_ref", "s01", new SourceLocatorPayload { Kind = "page", Page = 1 }, "参考角总是锐角")],
                PendingApprovals =
                [
                    new TutorApprovalRequestPayload
                    {
                        ApprovalId = "apr-1",
                        Kind = LearnFastDomainConstants.TutorApprovalKinds.WriteMemory,
                        Title = "保存学习记忆",
                        Summary = "优先用几何直觉讲解。",
                        RequiresDoubleConfirm = true,
                        ReasonCodes = [LearnFastDomainConstants.MemoryReasonCodes.UntrustedTurnDeferred],
                        CreatedAtUtc = BaseNow,
                        ExpiresAtUtc = BaseNow.AddMinutes(2)
                    }
                ],
                MemoryPreview = tutorState.MemoryPreview,
                TurnHasUntrustedExternalInput = true,
                EndReason = LearnFastDomainConstants.RunEndReasons.Completed
            },
            BaseNow);

        host.Mount(new MainPage
        {
            SoftwareMode = true,
            InitialTab = MainPage.TabTutor,
            InitialThemeMode = themeMode,
            TutorState = tutorState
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

    private static async Task<(
        FileSystemCourseRepository Repo,
        HybridRetrievalService Retrieval,
        FileSystemMemoryStoreRepository MemRepo,
        FileSystemTutorConversationRepository ConvRepo,
        CourseManifestPayload Manifest,
        SourceManifestPayload Source)> SeedCourseAndIndexAsync(string dataDir, CancellationToken ct, bool externalOrigin = false)
    {
        var repo = new FileSystemCourseRepository(dataDir);
        var (manifest, topics, seedSource, _) = BuiltinSampleCourseFactory.Create();
        if (externalOrigin)
        {
            manifest = manifest with { Origin = LearnFastDomainConstants.CourseOrigins.External };
        }

        await repo.SaveManifestAsync(manifest, cancellationToken: ct);
        foreach (var t in topics)
        {
            await repo.SaveTopicAsync(manifest.Id, t, cancellationToken: ct);
        }

        var confirmedSource = seedSource with
        {
            TrustLevel = externalOrigin ? LearnFastDomainConstants.TrustLevels.ExternalUntrusted : LearnFastDomainConstants.TrustLevels.TrustedLocal,
            Pages = seedSource.Pages.Select(p => p with { Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed }).ToList()
        };
        await repo.SaveSourceAsync(manifest.Id, confirmedSource, ct);

        var retrieval = new HybridRetrievalService(
            repo,
            new DisabledEmbeddingClient(),
            new EmbeddingRequestOptions { ProviderType = "disabled" },
            new RerankService(new RerankConfigPayload { Mode = "disabled" }));
        await retrieval.RebuildCourseIndexAsync(manifest.Id, [confirmedSource], cancellationToken: ct);

        var memRepo = new FileSystemMemoryStoreRepository(dataDir);
        var convRepo = new FileSystemTutorConversationRepository(repo);
        return (repo, retrieval, memRepo, convRepo, manifest, confirmedSource);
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

    private sealed class DisabledEmbeddingClient : IEmbeddingClient
    {
        public bool IsAvailable(EmbeddingRequestOptions options) => false;
        public Task<EmbeddingBatchResult?> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingRequestOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmbeddingBatchResult?>(null);
    }
}
