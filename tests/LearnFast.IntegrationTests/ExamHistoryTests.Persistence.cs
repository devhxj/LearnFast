using System.Text.Json;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.Learning;
using LearnFast.Contracts.Serialization;
using LearnFast.Infrastructure.Persistence;
using Xunit;
using Status = LearnFast.Contracts.LearnFastDomainConstants.ExamStatuses;

namespace LearnFast.IntegrationTests;

public sealed partial class ExamHistoryTests
{
    [Fact]
    public async Task ExpiringDuringAbandonConfirmationLocksTheAnswerAndReturnsToGrading()
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        var course = await CreateAsync(Written);
        course.StartExam(Now);
        var exam = course.Exam!;
        exam.SetDraftAnswer(Question, "已完成的作答");
        await course.SaveExamAsync();
        using (var ui = new InteractionWindow(1200, 1300))
        {
            var page = new MainPage { Runtime = _runtime, InitialTab = MainPage.TabExam };
            ui.Mount(page);
            var abandon = AppStrings.Get("exam.abandon");
            var confirm = AppStrings.Get("exam.abandon_confirm");
            ui.WaitFor(abandon);
            ui.Click(abandon);
            Assert.True(ui.Has(confirm));
            var pending = page.ExamState!;
            pending.TickSeconds(pending.Instance.RemainingSeconds);
            ui.WaitFor(AppStrings.Format("exam.grading", 0, 1));
            Assert.False(ui.Has(confirm));
            Assert.Equal(Status.Grading, pending.Instance.Status);
            pending.SetDraftAnswer(Question, "修改");
            Assert.Equal("已完成的作答", pending.AssessmentCard(Question).InputText);
        }
        var saved = await ReopenAsync();
        Assert.Equal(Status.Grading, saved.Exam!.Instance.Status);
        Assert.Empty(saved.ExamHistory);
        Assert.Equal(0, saved.Progress.TotalAttempts);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AbandonRequiresConfirmationAndRetainsTheOldPaperWithoutCountingGrades(bool grading)
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        var question = grading ? Written : Exercise;
        var course = await CreateAsync(question);
        course.StartExam(Now);
        var initial = course.Exam!;
        var id = initial.Instance.ExamId;
        var answer = grading ? "绕恒星公转" : "0";
        initial.SetDraftAnswer(Question, answer);
        if (grading)
        {
            Assert.True(initial.BeginAssessment());
            var card = initial.AssessmentCard(Question);
            card.UpdateRubricInput("meaning", "2.");
            Assert.True(initial.SaveRubricDraft(card));
        }
        await course.SaveExamAsync();
        using (var ui = new InteractionWindow(1250, 1500))
        {
            var page = new MainPage { Runtime = _runtime, InitialTab = MainPage.TabExam };
            ui.Mount(page);
            var abandon = AppStrings.Get("exam.abandon");
            var confirm = AppStrings.Get("exam.abandon_confirm");
            ui.WaitFor(abandon);
            var previous = page.ExamState!;
            ExerciseCardState? pending = grading ? previous.AssessmentCard(Question) : null;
            Assert.False(ui.Has(confirm));
            ui.Click(abandon);
            Assert.True(ui.Has(AppStrings.Get("exam.abandon_note")));
            Assert.False(ui.Has(AppStrings.Get("exam.start")));
            ui.Click(AppStrings.Get("cook.cancel"));
            Assert.Same(previous, page.ExamState);
            Assert.Equal(initial.Instance.Status, previous.Instance.Status);
            Assert.Equal(answer, previous.Instance.DraftAnswers[Question]);
            if (pending is not null) Assert.Equal("2.", previous.AssessmentCard(Question).RubricInputs["meaning"]);
            ui.Click(abandon);
            ui.Click(confirm);
            ui.WaitFor(AppStrings.Get("exam.start"));
            Assert.Null(page.ExamState);
            Assert.Equal(Status.Abandoned, previous.Instance.Status);
            Assert.Throws<InvalidOperationException>(() => previous.Submit(_runtime.Grading));
            if (pending is not null) Assert.False(previous.IsPending(pending));
            previous.SetDraftAnswer(Question, "too late");
            Assert.Equal(answer, previous.Instance.DraftAnswers[Question]);
            ui.Click(AppStrings.Get("exam.start"));
            Assert.NotEqual(id, page.ExamState!.Instance.ExamId);
            Assert.Empty(page.ExamState.Instance.DraftAnswers);
        }

        var old = await Repo.LoadExamAsync(Course, id, Ct);
        Assert.Equal(Status.Abandoned, old!.Status);
        Assert.Equal(answer, old.DraftAnswers[Question]);
        Assert.Null(old.RubricDrafts);
        Assert.Null(old.SubmittedAtUtc);
        Assert.Null(old.TotalScore);
        var resumed = await ReopenAsync();
        Assert.True(resumed.HasActiveExam);
        Assert.Equal(2, Repo.ListExamIds(Course).Count());
        Assert.Empty(resumed.ExamHistory);
        Assert.Equal(0, resumed.Progress.TotalAttempts);
        Assert.Empty(resumed.Progress.MistakeBook);
        Assert.Empty(resumed.Progress.TopicMastery);
        await Assert.ThrowsAsync<ExamChangedException>(() => Repo.SaveExamAsync(Course, old with { Status = Status.InProgress }, Ct));
    }

    [Fact]
    public async Task SimultaneousAnswersAtTheSameSecondHaveOneWriterAndNeverMergeDrafts()
    {
        var course = await CreateAsync(Exercise);
        course.StartExam(Now);
        await course.SaveExamAsync();
        var first = await ReopenAsync();
        var second = await ReopenAsync();
        var paper = first.Exam!.Instance;
        Assert.Equal(paper.RemainingSeconds, second.Exam!.Instance.RemainingSeconds);
        Assert.NotNull(paper.BaselineHash);
        first.Exam.SetDraftAnswer(Question, "0");
        second.Exam.SetDraftAnswer(Question, "1");
        var saves = await Task.WhenAll(TrySave(first), TrySave(second));
        var winner = Assert.Single(saves, x => !x.Exam!.HasConflict);
        var loser = Assert.Single(saves, x => x.Exam!.HasConflict);
        Assert.False(loser.Exam!.CanFinish);
        Assert.Throws<InvalidOperationException>(() => loser.Exam.Abandon());
        Assert.Throws<InvalidOperationException>(() => loser.Exam.Submit(_runtime.Grading));
        var stored = (await Repo.LoadExamAsync(Course, paper.ExamId, Ct))!;
        Assert.Equal(winner.Exam!.Instance.DraftAnswers[Question], stored.DraftAnswers[Question]);
        Assert.NotEqual(paper.BaselineHash, stored.BaselineHash);
        Assert.DoesNotContain("baseline_hash", await File.ReadAllTextAsync(Paper(paper.ExamId), Ct), StringComparison.Ordinal);
        await Assert.ThrowsAsync<ExamChangedException>(() => loser.SaveExamAsync());
        winner.Exam.ToggleMark(Question);
        await winner.SaveExamAsync();
        Assert.Contains(Question, (await ReopenAsync()).Exam!.Instance.FlaggedQuestionIds);

        static async Task<CourseWorkspace> TrySave(CourseWorkspace value)
        {
            try { await value.SaveExamAsync(); }
            catch (ExamChangedException) { Assert.True(value.Exam!.HasConflict); }
            return value;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StaleWindowCannotShowTheAnswerKeyGiveCreditOrAbandonAnotherDraft(bool abandon)
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        var course = await CreateAsync(Exercise);
        course.StartExam(Now);
        course.Exam!.SetDraftAnswer(Question, "0");
        await course.SaveExamAsync();
        using (var ui = new InteractionWindow(1230, 1170))
        {
            var page = new MainPage { InitialTab = MainPage.TabExam, Runtime = _runtime };
            ui.Mount(page);
            ui.WaitFor(Exercise.Prompt);
            var previous = page.ExamState!;
            var changed = previous.Instance with { DraftAnswers = new() { [Question] = "1" } };
            File.WriteAllBytes(Paper(changed.ExamId), JsonSerializer.SerializeToUtf8Bytes(changed, ContractsJsonContext.Default.ExamInstancePayload));
            if (abandon)
            {
                ui.Click(AppStrings.Get("exam.abandon"));
                ui.Click(AppStrings.Get("exam.abandon_confirm"));
            }
            else ui.Click(AppStrings.Get("exam.submit"));
            ui.WaitFor(AppStrings.Get("exam.reload"));
            Assert.True(previous.HasConflict);
            Assert.Null(previous.Report);
            Assert.False(ui.Has(AppStrings.Get("exam.details")));
            Assert.False(ui.Has(Exercise.Solution));
            ui.Click(AppStrings.Get("exam.reload"));
            ui.WaitFor(Exercise.Prompt);
            Assert.NotSame(previous, page.ExamState);
            Assert.Equal("1", page.ExamState!.Instance.DraftAnswers[Question]);
        }
        var session = await ReopenAsync();
        Assert.Empty(session.ExamHistory);
        Assert.Empty(session.Progress.MistakeBook);
        Assert.Equal(0, session.Progress.TotalAttempts);
        Assert.Equal("1", session.Exam!.Instance.DraftAnswers[Question]);
    }

    [Fact]
    public async Task ForegroundDraftAndBackgroundSaveAdvanceOneBaselineInInputOrder()
    {
        var course = await CreateAsync(Written);
        course.StartExam(Now);
        var session = course.Exam!;
        session.SetDraftAnswer(Question, "answer");
        _runtime.Lifecycle.ActiveExam = session;
        var saves = new List<Task> { course.SaveExamAsync() };
        Assert.True(session.BeginAssessment());
        var card = session.AssessmentCard(Question);
        foreach (var text in new[] { "1", "1.", "1.2", "1.25" })
        {
            card.UpdateRubricInput("meaning", text);
            session.SaveRubricDraft(card);
            saves.Add(course.SaveExamAsync());
            saves.Add(_runtime.Lifecycle.OnBackgroundingAsync(Now, Ct));
        }
        await Task.WhenAll(saves);
        Assert.False(session.HasConflict);
        Assert.Equal("1.25", (await ReopenAsync()).Exam!.AssessmentCard(Question).RubricInputs["meaning"]);
    }

    [Fact]
    public async Task InterruptedCommitReplaysOnlyTheMissingAttemptAndProtectsProgressFromOldWindows()
    {
        var before = await CreateAsync(Exercise);
        var writer = await ReopenAsync();
        writer.StartExam(Now);
        var exam = writer.Exam!;
        exam.SetDraftAnswer(Question, "0");
        exam.Submit(_runtime.Grading, Now.AddMinutes(2));
        // 模拟原子替换试卷完成后进程退出，尚未写 progress.json。历史旧卷没有此标记。
        await Repo.SaveExamAsync(Course, exam.Instance with { IncludeInProgress = true }, Ct);
        Assert.Equal(0, (await Repo.LoadProgressAsync(Course, Ct)).TotalAttempts);
        var recovered = await ReopenAsync();
        Assert.Equal(1, recovered.Progress.TotalAttempts);
        Assert.Equal(0, recovered.Progress.CorrectAttempts);
        Assert.Equal(Question, Assert.Single(recovered.Progress.MistakeBook).Key);
        Assert.Equal(exam.Instance.ExamId, Assert.Single(recovered.Progress.RecordedExamIds!));
        var state = recovered.Progress.TopicMastery["earth"];
        await Assert.ThrowsAsync<ProgressChangedException>(() => before.SaveStudyAsync(10));
        var reopened = await ReopenAsync();
        Assert.Equal(1, reopened.Progress.TotalAttempts);
        Assert.Equal(state, reopened.Progress.TopicMastery["earth"]);
        Assert.Empty(reopened.Progress.DailyStudySeconds);
        Assert.Single(reopened.ExamHistory);
    }

    [Fact]
    public async Task CorruptNewerPrimaryAndAnUnrelatedOlderWindowCannotReplaceAValidBackup()
    {
        var course = await CreateAsync(Exercise);
        course.StartExam(Now);
        await course.SaveExamAsync();
        var id = course.Exam!.Instance.ExamId;
        var path = Paper(id);
        var backup = await File.ReadAllBytesAsync(path, Ct);
        File.Copy(path, path + ".bak");
        const string damaged = "{\"schema_version\":99999,\"course_id\":";
        await File.WriteAllTextAsync(path, damaged, Ct);
        var reader = await ReopenAsync();
        reader.Exam!.ToggleMark(Question);
        await Assert.ThrowsAsync<SchemaVersionMismatchException>(() => reader.SaveExamAsync());
        Assert.Equal(backup, await File.ReadAllBytesAsync(path + ".bak", Ct));
        Assert.Equal(damaged, await File.ReadAllTextAsync(path, Ct));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.corrupt"));
    }

    [Fact]
    public async Task BackupRecoveryPreservesTheReadableBackupAndRefusesToReplaceARestoredMain()
    {
        var course = await CreateAsync(Exercise);
        course.StartExam(Now);
        var session = course.Exam!;
        session.SetDraftAnswer(Question, "1");
        await course.SaveExamAsync();
        var path = Paper(session.Instance.ExamId);
        var bytes = await File.ReadAllBytesAsync(path, Ct);
        File.Copy(path, path + ".bak");
        await File.WriteAllTextAsync(path, "{", Ct);
        var stale = await ReopenAsync();
        var restored = await ReopenAsync();
        restored.Exam!.ToggleMark(Question);
        await restored.SaveExamAsync();
        Assert.Equal(bytes, await File.ReadAllBytesAsync(path + ".bak", Ct));
        var corrupt = Assert.Single(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.corrupt"));
        Assert.Equal("{", await File.ReadAllTextAsync(corrupt, Ct));
        stale.Exam!.SetDraftAnswer(Question, "0");
        await Assert.ThrowsAsync<ExamChangedException>(() => stale.SaveExamAsync());
        var current = await ReopenAsync();
        Assert.Equal("1", current.Exam!.Instance.DraftAnswers[Question]);
        Assert.Contains(Question, current.Exam.Instance.FlaggedQuestionIds);
        Assert.Single(Repo.ListExamIds(Course));
    }
}
