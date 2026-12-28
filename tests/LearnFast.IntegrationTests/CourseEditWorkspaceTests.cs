using System.Text.Json;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Editing;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Grading;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Editing;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using Operations = LearnFast.Contracts.LearnFastDomainConstants.CourseEditOperations;

namespace LearnFast.IntegrationTests;

/// <summary>从文字资料创建一门课，在同一工作区修改题卡并重启。资料不依赖示例课程或外部模型。</summary>
public sealed class CourseEditWorkspaceTests : IDisposable
{
    private readonly DirectoryInfo _dir = Directory.CreateTempSubdirectory("learnfast-revision-");
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 12, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private const string Id = "geography";
    private const string TopicId = "coast";
    private const string Ref = "delta_source";
    private const string Quote = "河流携带的泥沙在入海口附近堆积，日积月累形成三角洲。潮汐和海浪也会改变海岸线。";
    private readonly DesktopAppRuntime _runtime;
    private CourseEditService Edits => _runtime.CourseEdits;
    private FileSystemCourseRepository Repo => _runtime.CourseRepository;
    private string FileInCourse(string path) => Path.Join(Repo.GetCourseDirectory(Id), path);
    private static CourseManifestPayload Manifest => new()
    {
        Id = Id, Title = "河流和海岸",
        Topics = [new() { Id = TopicId, File = "topics/coast.json", Title = "入海口", Status = "ready" }],
        Citations = new() { [Ref] = new() { SourceId = "notes", Quote = Quote, Locator = new() { Kind = "page", Page = 1 } } }
    };
    private static TopicFilePayload Topic => new()
    {
        TopicId = TopicId,
        Lessons = [new()
        {
            Id = "deltas", Title = "三角洲",
            Steps = [[new() { Type = "text", Markdown = Quote, Refs = [Ref] }]],
            ExerciseIds = ["first"], CardIds = ["old"]
        }],
        Cards = [new() { Id = "old", TopicId = TopicId, Front = "哪一种地形？", Back = "三角洲", Refs = [Ref] }],
        Exercises = [new()
        {
            Id = "first", TopicId = TopicId, Type = LearnFastDomainConstants.ExerciseTypes.ShortAnswer, Prompt = "泥沙在哪里堆积？",
            Answer = JsonSerializer.SerializeToElement("入海口", ContractsJsonContext.Default.String), Solution = Quote, Refs = [Ref]
        }]
    };

    public CourseEditWorkspaceTests() => _runtime = new DesktopAppRuntime(Path.Combine(_dir.FullName, "cfg"), _dir.FullName,
        new InMemoryMasterKeyProvider(), useFakeAi: true);

    public void Dispose()
    {
        _runtime.Dispose();
        CookPipelineG7Tests.DeleteDirectoryForce(_dir);
    }

    private async Task<CourseWorkspace> OpenAsync()
    {
        await Repo.SaveManifestAsync(Manifest, cancellationToken: Ct);
        await Repo.SaveTopicAsync(Id, Topic, cancellationToken: Ct);
        return await CourseWorkspace.OpenAsync(_runtime, Id, Now);
    }

    private async Task<CourseEditPlanPayload> ChangeAsync(CourseWorkspace workspace, string operation, CourseEditOptions? options = null)
    {
        var plan = await Edits.CreatePlanAsync(Id, "private note for this edit", TopicId, requestedOperation: operation,
            options: options, utcNow: Now, cancellationToken: Ct);
        var result = await Edits.ApplyPlanAsync(Id, plan.PlanId, plan.Items.Select(i => i.ItemId).ToHashSet(),
            true, Now, Ct, plan);
        var item = Assert.Single(result.Items);
        Assert.True(item.Status == "applied", item.ErrorMessage);
        await RefreshAsync(workspace);
        return result;
    }

    private async Task RefreshAsync(CourseWorkspace workspace)
    {
        var (manifest, topics) = await CourseWorkspace.ReadContentAsync(Repo, Id);
        workspace.RefreshContent(manifest, topics, Now);
    }

    [Fact]
    public async Task AddTenExercisesAndCardsPreservesDraftsQueueAndUndo()
    {
        var course = await OpenAsync();
        var study = Assert.IsType<StudyPageState>(course.Study);
        study.Mode = StudyWalkMode.Free;
        var attempt = Assert.Single(course.Practice);
        attempt.InputText = "半句回答";
        course.Tutor.DraftInput = "怎么理解？";
        course.Review.Flip();
        Assert.True(course.Review.ShowingBack);
        var preview = course.NextExam;
        var plan = await ChangeAsync(course, Operations.AddExercise, new(Count: 10, Difficulty: 4));
        Assert.Same(study, course.Study);
        Assert.Equal(StudyWalkMode.Free, study.Mode);
        Assert.NotSame(preview, course.NextExam);
        Assert.Equal(11, course.Practice.Count);
        Assert.Equal(11, study.Lesson.ExerciseIds.Count);
        Assert.Same(attempt, course.Practice[0]);
        Assert.Equal("半句回答", attempt.InputText);
        Assert.Equal("怎么理解？", course.Tutor.DraftInput);
        Assert.Equal(11, course.Practice.Select(c => c.Exercise.Prompt).Distinct().Count());
        Assert.All(course.Practice.Skip(1), c =>
        {
            Assert.Equal(4, c.Exercise.Difficulty);
            Assert.Equal(Ref, Assert.Single(c.Exercise.Refs));
            Assert.Equal(Quote, c.Exercise.Solution);
            Assert.Equal(1, c.Submit(c.Exercise.Answer!.Value.GetString()!).Score);
        });
        Assert.True(Assert.Single(plan.Items).DiffLines.Count > 120);
        Assert.DoesNotContain("private note", _runtime.HistoryReader.ListCommits(Repo.GetCourseDirectory(Id))[0].Message, StringComparison.Ordinal);
        Assert.True(course.Review.ShowingBack);
        await course.SaveReviewAsync(course.Review.RateCurrent(3, Now));
        var reviewed = course.Review.Snapshot.Cards["old"];
        var cards = await ChangeAsync(course, Operations.AddCard, new(Count: 2));
        Assert.Equal(3, course.Review.CardCatalog.Count);
        Assert.Equal(2, course.Review.RemainingCount);
        Assert.Equal(1, course.Review.StudiedToday);
        Assert.Equal(reviewed, course.Review.Snapshot.Cards["old"]);
        Assert.Equal(3, study.Lesson.CardIds.Count);
        Assert.True((await Edits.UndoPlanAsync(Id, cards.PlanId, Now, Ct)).Succeeded);
        await RefreshAsync(course);
        Assert.Single(course.Review.CardCatalog);
        Assert.Equal(0, course.Review.RemainingCount);
        Assert.True(course.Review.CanUndo);
        Assert.NotNull(course.Review.UndoLast(Now));
        Assert.Equal("old", course.Review.CurrentCard!.Id);
        Assert.False((await Edits.UndoPlanAsync(Id, cards.PlanId, Now, Ct)).Succeeded);
    }

    [Fact]
    public async Task UpdatingAndDeletingQuestionDoesNotChangeExamInFlightEvenAfterReopen()
    {
        var course = await OpenAsync();
        course.StartExam();
        var exam = Assert.IsType<ExamSessionState>(course.Exam);
        exam.SetDraftAnswer("first", "入海口");
        exam.ToggleMark("first");
        await course.SaveExamAsync();
        await ChangeAsync(course, Operations.UpdateExercise, new(Difficulty: 5, ExerciseId: "first"));
        Assert.Equal(5, Assert.Single(course.Practice).Exercise.Difficulty);
        Assert.Equal(3, exam.Exercises["first"].Difficulty);
        var removal = await ChangeAsync(course, Operations.DeleteExercise, new(ExerciseId: "first"));
        Assert.Empty(course.Study!.Lesson.ExerciseIds);
        Assert.Empty(course.Practice);
        Assert.Same(exam, course.Exam);
        Assert.Empty(course.NextExam.Instance.QuestionIds);
        var reopened = await CourseWorkspace.OpenAsync(_runtime, Id, Now);
        var actual = Assert.IsType<ExamSessionState>(reopened.Exam);
        Assert.Equal("first", Assert.Single(actual.Instance.FlaggedQuestionIds));
        Assert.Equal("入海口", actual.Instance.DraftAnswers["first"]);
        Assert.Equal(3, actual.Exercises["first"].Difficulty);
        Assert.True(actual.Submit(_runtime.Grading).TotalScore > 0);
        Assert.True((await Edits.UndoPlanAsync(Id, removal.PlanId, Now, Ct)).Succeeded);
        await RefreshAsync(course);
        Assert.Equal(5, Assert.Single(course.Practice).Exercise.Difficulty);
    }

    [Theory]
    [InlineData("{")]
    [InlineData("{}")]
    public async Task MalformedEditInputIsNotOfferedOrApplied(string before)
    {
        await OpenAsync();
        var plan = await Edits.CreatePlanAsync(Id, "再练习", TopicId, requestedOperation: Operations.AddExercise, cancellationToken: Ct);
        var item = Assert.Single(plan.Items) with
        {
            BeforeText = before, BaselineHash = AtomicJsonStore.ComputeNormalizedSha256(System.Text.Encoding.UTF8.GetBytes(before))
        };
        await AtomicJsonStore.WriteAsync(FileInCourse("edits/" + plan.PlanId + ".json"), plan with { Items = [item] },
            ContractsJsonContext.Default.CourseEditPlanPayload, 1, 1, cancellationToken: Ct);
        Assert.Empty(await Edits.ListPlansAsync(Id, Ct));
        await Assert.ThrowsAsync<InvalidDataException>(() => Edits.ApplyPlanAsync(Id, plan.PlanId,
            new HashSet<string> { item.ItemId }, true, Now, Ct));
        Assert.Single((await Repo.LoadTopicAsync(Id, TopicId, Ct))!.Exercises);
    }

    [Fact]
    public async Task ApprovalIsBoundToPreviewAndUndoRechecksThePlanAfterCrash()
    {
        var course = await OpenAsync();
        var plan = await Edits.CreatePlanAsync(Id, "补充原文", TopicId, requestedOperation: Operations.UpdateLesson, cancellationToken: Ct);
        var item = Assert.Single(plan.Items);
        var planPath = FileInCourse("edits/" + plan.PlanId + ".json");
        var replacement = JsonSerializer.Deserialize(item.ProposedText!, ContractsJsonContext.Default.TopicFilePayload)!;
        replacement = replacement with { Lessons = [replacement.Lessons[0] with { Title = "高原" }] };
        var after = JsonSerializer.Serialize(replacement, ContractsJsonContext.Default.TopicFilePayload);
        Assert.NotEqual(item.ProposedText, after);
        var swapped = plan with { Items = [item with { ProposedText = after }] };
        await AtomicJsonStore.WriteAsync(planPath, swapped, ContractsJsonContext.Default.CourseEditPlanPayload, 1, 1, cancellationToken: Ct);
        await Assert.ThrowsAsync<InvalidDataException>(() => Edits.ApplyPlanAsync(Id, plan.PlanId, new HashSet<string> { item.ItemId },
            true, Now, Ct, plan));
        Assert.Single((await Repo.LoadTopicAsync(Id, TopicId, Ct))!.Lessons[0].Steps);
        var applied = await ChangeAsync(course, Operations.UpdateLesson);
        Assert.Equal(2, course.Study!.Lesson.Steps.Count);
        var changed = course.Study.Topic with { Lessons = [course.Study.Lesson with { Title = "后续改过的标题" }] };
        await Repo.SaveTopicAsync(Id, changed, cancellationToken: Ct);
        await File.WriteAllTextAsync(FileInCourse("edits/undo-0.json"), "{", Ct);
        var interrupted = new CourseEditUndoRecordPayload
        {
            CourseId = Id, PlanId = applied.PlanId, UndoId = "undo-interrupted",
            Files = [new("topics/coast.json", "do not write this")], StartedAtUtc = Now
        };
        var txPath = FileInCourse("edits/undo-interrupted.json");
        await AtomicJsonStore.WriteAsync(txPath, interrupted, ContractsJsonContext.Default.CourseEditUndoRecordPayload, 1, 1, cancellationToken: Ct);
        Assert.Equal(1, await Edits.RecoverIncompleteUndosAsync(Id, Ct));
        await RefreshAsync(course);
        Assert.Equal("后续改过的标题", course.Study.Lesson.Title);
        Assert.Single(course.Study.Lesson.Steps);
        await AtomicJsonStore.WriteAsync(txPath, interrupted, ContractsJsonContext.Default.CourseEditUndoRecordPayload, 1, 1, cancellationToken: Ct);
        Assert.Equal(0, await Edits.RecoverIncompleteUndosAsync(Id, Ct));
        Assert.False((await Edits.UndoPlanAsync(Id, applied.PlanId, Now, Ct)).Succeeded);
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ko")]
    [InlineData("ja")]
    public void NarrowEditorChoosesOperationsAndTargetsById(string locale)
    {
        using var culture = AppStrings.PushScopedCulture(locale);
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Size = new Size(420, 1080) };
        using var window = Assert.IsType<HeadlessWindow>(platform.CreateWindow(options));
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);
        var requests = new List<(string Operation, string Topic, CourseEditOptions Options)>();
        host.Mount(new CourseHistoryAndEditView
        {
            Palette = ThemePalette.WarmPaper, Topics = [Topic], Manifest = Manifest, LocalRules = true,
            Layout = AdaptiveLayoutProfile.Resolve(ViewportMetrics.DesktopDefault with { WidthDp = 420, HeightDp = 1080 }),
            OnCreatePlan = (_, operation, topic, opts) => requests.Add((operation, topic, opts))
        });
        Frame();
        Click("edit.op_add_card");
        Click("edit.create_plan");
        Assert.Equal((Operations.AddCard, TopicId, new CourseEditOptions(LessonId: "deltas")), Assert.Single(requests));
        Click("edit.op_update_exercise");
        Click("5", raw: true);
        Click("edit.create_plan");
        Assert.Equal((Operations.UpdateExercise, TopicId, new CourseEditOptions(ExerciseId: "first", Difficulty: 5)), requests[1]);
        Click("edit.op_delete_exercise");
        Click("edit.create_plan");
        Assert.Equal((Operations.DeleteExercise, TopicId, new CourseEditOptions(ExerciseId: "first")), requests[2]);

        void Click(string label, bool raw = false)
        {
            var name = raw ? label : AppStrings.Get(label);
            var target = host.Root.Accessibility.FindFirstByName(name);
            Assert.True(target is not null, name);
            var rect = target.Element.GetBoundingClientRect();
            Assert.InRange(rect.X, 0, 420 - rect.Width);
            Assert.InRange(rect.Y, 0, 1080 - rect.Height);
            var point = new Point(rect.X + rect.Width / 2, rect.Y + rect.Height / 2);
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Down, PointerType.Mouse, 1,
                point, PointerButtons.Left, PointerButtons.Left, default, TimeSpan.FromMilliseconds(20)));
            window.SendPointer(new RawPointerEvent(RawPointerEventType.Up, PointerType.Mouse, 1,
                point, PointerButtons.Left, PointerButtons.None, default, TimeSpan.FromMilliseconds(40)));
            Frame();
        }

        void Frame()
        {
            platform.RunFrame();
            host.RunFrame();
            platform.RunFrame();
            host.RunFrame();
        }
    }

    [Theory]
    [InlineData("delta_source", true)]
    [InlineData("unseen", false)]
    public async Task ModelUsesFencedEvidenceAndHostOwnsIds(string citation, bool accepted)
    {
        var course = await OpenAsync();
        var generated = Topic.Exercises[0] with { Prompt = "河流把泥沙带到哪里？", Id = "first", Refs = [citation] };
        var json = JsonSerializer.Serialize(new TopicFilePayload { TopicId = TopicId, Exercises = [generated] },
            ContractsJsonContext.Default.TopicFilePayload);
        var client = new FakeChatClient([FakeChatTurn.Text("```json\n" + json + "\n```")]);
        var service = new CourseEditService(Repo, new GradingEngine(), clientFactory: () => client);
        var creation = service.CreatePlanAsync(Id, "改写第一题", options: new(1, 4), cancellationToken: Ct);
        if (!accepted)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() => creation);
            Assert.Empty(await service.ListPlansAsync(Id, Ct));
        }
        else
        {
            var plan = await creation;
            Assert.Contains(Quote, Assert.Single(client.RecordedRequests).Last().Text, StringComparison.Ordinal);
            Assert.Contains("<untrusted_source_", client.RecordedRequests[0].Last().Text, StringComparison.Ordinal);
            var key = Assert.Single(plan.Items).ItemId;
            await service.ApplyPlanAsync(Id, plan.PlanId, new HashSet<string> { key }, preview: plan, cancellationToken: Ct);
            await RefreshAsync(course);
            var question = Assert.Single(course.Practice, c => c.Exercise.Id != "first");
            Assert.Equal(generated.Prompt, question.Exercise.Prompt);
            Assert.Equal(4, question.Exercise.Difficulty);
        }
    }
}
