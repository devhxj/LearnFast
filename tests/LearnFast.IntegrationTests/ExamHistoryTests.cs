using System.Globalization;
using System.Text.Json;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Learning;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExamStatuses;
using Types = LearnFast.Contracts.LearnFastDomainConstants.ExerciseTypes;

namespace LearnFast.IntegrationTests;

/// <summary>试卷快照、历史成绩和当前题库的生命周期各自独立。实际界面点击覆盖预览、再次开考与跨卷浏览。</summary>
public sealed partial class ExamHistoryTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("learnfast-exams-");
    private readonly DesktopAppRuntime _runtime;
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 10, 0, 0, TimeSpan.Zero);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private FileSystemCourseRepository Repo => _runtime.CourseRepository;
    private const string Course = "astronomy";
    private const string Question = "orbit";
    private const string Quote = "地球绕太阳公转。";
    private static ExercisePayload Exercise => new()
    {
        Type = Types.SingleChoice, Id = Question, TopicId = "earth", Prompt = "地球围绕哪颗恒星公转？",
        Options = ["北极星", "太阳"], Answer = JsonElement.Parse("1"), Refs = ["ref"], Solution = "太阳是太阳系的中心天体。"
    };
    private string Paper(string id) => Path.Combine(Repo.GetCourseDirectory(Course), "exams", id + ".json");

    public ExamHistoryTests() => _runtime = new(Path.Join(_directory.FullName, "config"), _directory.FullName,
        new InMemoryMasterKeyProvider(), fileDialogs: new PrintDialogs(_directory.FullName), useFakeAi: true);

    public void Dispose()
    {
        _runtime.Dispose();
        CookPipelineG7Tests.DeleteDirectoryForce(_directory);
    }

    private async Task<CourseWorkspace> CreateAsync(params ExercisePayload[] questions)
    {
        await Repo.SaveManifestAsync(new()
        {
            Id = Course, Title = "太阳系",
            Citations = new() { ["ref"] = new() { SourceId = "atlas", Locator = new() { Kind = "page", Page = 4 }, Quote = Quote } },
            Topics = [new() { Id = "earth", Title = "地球", Status = "ready", File = "topics/earth.json", Weight = 2 }]
        }, cancellationToken: Ct);
        await Repo.SaveTopicAsync(Course, new() { TopicId = "earth", Exercises = questions }, cancellationToken: Ct);
        return await ReopenAsync();
    }

    private Task<CourseWorkspace> ReopenAsync() => CourseWorkspace.OpenAsync(_runtime, Course, Now);

    private async Task<ExamInstancePayload> CompleteAsync(CourseWorkspace course, string answer, DateTimeOffset time)
    {
        course.StartExam(time.AddMinutes(-1));
        var exam = Assert.IsType<ExamSessionState>(course.Exam);
        exam.SetDraftAnswer(Question, answer);
        exam.Submit(_runtime.Grading, time);
        await course.SaveExamAsync();
        return exam.Instance;
    }

    [Fact]
    public async Task NewAttemptsPreserveLegacyDraftAndOriginalQuestionButRetryUsesCurrentContent()
    {
        await CreateAsync(Exercise);
        await Repo.SaveExamAsync(Course, new()
        {
            CourseId = Course, ExamId = "current", QuestionIds = [Question], RemainingSeconds = 55,
            DraftAnswers = new() { [Question] = "0" }, FlaggedQuestionIds = [Question]
        }, Ct);
        var workspace = await ReopenAsync();
        Assert.True(workspace.HasActiveExam);
        var first = workspace.Exam!;
        workspace.PreviewNextExam();
        workspace.StartExam(Now);
        Assert.Same(first, workspace.Exam);
        Assert.Equal(55, first.Instance.RemainingSeconds);
        Assert.Contains(Question, first.Instance.FlaggedQuestionIds);
        Assert.Equal(0, first.Submit(_runtime.Grading, Now).TotalScore);
        await workspace.SaveExamAsync();
        var before = await File.ReadAllBytesAsync(Paper("current"), Ct);
        var second = await CompleteAsync(workspace, "1", Now.AddHours(1));
        Assert.NotEqual(first.Instance.ExamId, second.ExamId);
        Assert.Equal(Now.AddMinutes(59), second.StartedAtUtc);
        Assert.Equal(Now.AddHours(1), second.SubmittedAtUtc);
        Assert.Equal(2, workspace.ExamHistory.Count);
        Assert.Equal(before, await File.ReadAllBytesAsync(Paper("current"), Ct));
        var reopened = await ReopenAsync();
        Assert.Equal(second.ExamId, reopened.Exam!.Instance.ExamId);
        Assert.Equal([second.ExamId, "current"], reopened.ExamHistory.Select(x => x.ExamId));

        reopened.StartExam(Now.AddMinutes(-5));
        var latest = reopened.Exam!;
        latest.SetDraftAnswer(Question, "1");
        latest.TickSeconds(14);
        await reopened.SaveExamAsync();
        var active = await ReopenAsync();
        Assert.True(active.HasActiveExam);
        Assert.Equal(latest.Instance.ExamId, active.Exam!.Instance.ExamId);
        Assert.Equal(latest.Instance.RemainingSeconds, active.Exam.Instance.RemainingSeconds);
        Assert.Equal(2, active.ExamHistory.Count);
        var edited = Exercise with { Prompt = "改后的题目" };
        active.RefreshContent(active.Manifest, [new() { TopicId = "earth", Exercises = [edited] }], Now);
        active.Exam.SetDraftAnswer(Question, "0");
        active.Exam.Submit(_runtime.Grading, Now);
        Assert.Equal(Exercise.Prompt, active.Exam.Exercises[Question].Prompt);
        Assert.Equal(edited.Prompt, Assert.Single(active.Exam.GetWrongExercises()).Prompt);
        active.RefreshContent(active.Manifest, [new() { TopicId = "earth", Exercises = [] }], Now);
        Assert.Empty(active.Exam.GetWrongExercises());
        Assert.Empty(active.Exam.GetWeakestTopicExercises());
        Assert.Equal(Exercise.Prompt, active.Exam.Exercises[Question].Prompt);
    }

    [Fact]
    public async Task SelectEarlierReportReadExplanationAndEvidenceThenStartNewPaper()
    {
        var course = await CreateAsync(Exercise);
        var first = await CompleteAsync(course, "0", Now);
        var second = await CompleteAsync(course, "1", Now.AddHours(1));
        var previous = await File.ReadAllBytesAsync(Paper(first.ExamId), Ct);
        using (var culture = AppStrings.PushScopedCulture("zh-Hans"))
        using (var ui = new InteractionWindow(1300, 1350))
        {
            var page = new MainPage { Runtime = _runtime, InitialTab = MainPage.TabExam };
            ui.Mount(page);
            var history = AppStrings.Format("exam.history", 2);
            ui.WaitFor(history);
            Assert.Equal(second.ExamId, page.ExamState!.Instance.ExamId);
            Assert.False(ui.Has(Exercise.Solution));
            ui.Click(history);
            var date = Now.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            ui.Click(AppStrings.Format("exam.history_row", 1, date, 1, "0", "2"));
            ui.WaitFor(AppStrings.Get("exam.wrong_only"));
            Assert.Equal(first.ExamId, page.ExamState.Instance.ExamId);
            ui.Click(AppStrings.Format("exam.open_detail", 1));
            Assert.True(ui.Has("北极星"));
            Assert.True(ui.Has("太阳"));
            Assert.True(ui.Has(Exercise.Solution));
            Assert.False(ui.Has(Quote));
            ui.Click($"{AppStrings.Get("study.citations_title")} [1]");
            ui.WaitFor(Quote);
            ui.Click(AppStrings.Format("exam.close_detail", 1));
            Assert.False(ui.Has(Exercise.Solution));
            ui.Click(AppStrings.Get("exam.new"));
            Assert.Null(page.ExamState);
            Assert.True(ui.Has(history));
            ui.Click(AppStrings.Get("exam.start"));
            Assert.True(page.ExamState!.InProgress);
            Assert.False(ui.Has(history));
            Assert.False(ui.Has(Exercise.Solution));
            ui.Click("北极星");
            Assert.Equal("0", page.ExamState.Instance.DraftAnswers[Question]);
        }
        var resumed = await ReopenAsync();
        Assert.True(resumed.HasActiveExam);
        Assert.Equal("0", resumed.Exam!.Instance.DraftAnswers[Question]);
        Assert.Equal(2, resumed.ExamHistory.Count);
        Assert.Equal(0, resumed.Progress.TotalAttempts);
        Assert.Equal(previous, await File.ReadAllBytesAsync(Paper(first.ExamId), Ct));
    }

    [Fact]
    public async Task LateDraftCannotUndoASubmissionOrRecoverTimeFromAnOldWindow()
    {
        var course = await CreateAsync(Exercise);
        course.StartExam(Now);
        var stale = course.Exam!.Instance;
        await course.SaveExamAsync();
        course.Exam.TickSeconds(3);
        await course.SaveExamAsync();
        await Assert.ThrowsAsync<ExamChangedException>(() => Repo.SaveExamAsync(Course, stale, Ct));
        var newer = course.Exam.Instance;
        course.Exam.Submit(_runtime.Grading);
        await course.SaveExamAsync();
        await Assert.ThrowsAsync<ExamChangedException>(() => Repo.SaveExamAsync(Course, newer, Ct));
        var workspace = await ReopenAsync();
        Assert.False(workspace.HasActiveExam);
        Assert.Equal(stale.ExamId, Assert.Single(workspace.ExamHistory).ExamId);
        Assert.Equal(Status.Submitted, workspace.Exam!.Instance.Status);
    }

    [Fact]
    public async Task ABackupOnlyExamStillResumesAndCreatesANewMainFile()
    {
        var course = await CreateAsync(Exercise);
        course.StartExam(Now);
        var first = course.Exam!;
        first.SetDraftAnswer(Question, "1");
        await course.SaveExamAsync();
        var path = Paper(first.Instance.ExamId);
        File.Move(path, path + ".bak");
        var reopened = await ReopenAsync();
        Assert.Equal("1", reopened.Exam!.Instance.DraftAnswers[Question]);
        reopened.Exam.ToggleMark(Question);
        await reopened.SaveExamAsync();
        Assert.Single(Repo.ListExamIds(Course));
        Assert.True(File.Exists(path));
        Assert.Contains(Question, (await ReopenAsync()).Exam!.Instance.FlaggedQuestionIds);
    }

    [Fact]
    public async Task BrokenFilesAreIsolatedAndOldResultsDoNotBorrowChangedAnswers()
    {
        await CreateAsync(Exercise);
        var legacy = new ExamInstancePayload
        {
            CourseId = Course, ExamId = "current", QuestionIds = [Question], Status = Status.Submitted,
            Results = new() { [Question] = new("earth", "correct", 1) }, DraftAnswers = new() { [Question] = "旧答案" }
        };
        await Repo.SaveExamAsync(Course, legacy, Ct);
        await File.WriteAllTextAsync(Paper("broken"), "{", Ct);
        File.Copy(Paper("current"), Paper("other"));
        var course = await ReopenAsync();
        Assert.Equal(2, course.UnreadableExams);
        Assert.Single(course.ExamHistory);
        Assert.Null(course.Exam!.Instance.SubmittedAtUtc);
        Assert.Equal(1, course.Exam.Report!.TotalScore);
        using var ui = new InteractionWindow(1100, 1200);
        ui.Mount(new ExamView { Session = course.Exam, Palette = ThemePalette.WarmPaper, UnreadableExams = course.UnreadableExams });
        Assert.True(ui.Has(AppStrings.Format("exam.history_missing", 2)));
        ui.Click(AppStrings.Format("exam.open_detail", 1));
        Assert.True(ui.Has("旧答案"));
        Assert.True(ui.Has(AppStrings.Get("exam.snapshot_missing")));
        Assert.False(ui.Has(Exercise.Solution));
        Assert.False(ui.Has("太阳"));
    }
}
