using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.Contracts;
using LearnFast.Core.Abstractions;

namespace LearnFast.App.UI.Pages;

/// <summary>答题、书签和模拟考的事件入口。模拟考只在前台考试页计时，重开继续上次剩余时间。</summary>
public sealed partial class MainPage
{
    private Timer? _clock;
    private long _previousTick;
    private int _studySeconds;

    private void StartClock()
    {
        _previousTick = Environment.TickCount64;
        _clock = new Timer(_ => DispatchUi(Tick), null, 1000, 1000);
    }

    protected override void OnUnmount()
    {
        _capture?.Finish();
        StopCook(true);
        _clock?.Dispose();
        _clock = null;
        if (_studySeconds > 0) SaveStudy();
        base.OnUnmount();
    }

    private void Tick()
    {
        if (_clock is null) return;
        var seconds = (int)((Environment.TickCount64 - _previousTick) / 1000);
        _previousTick += seconds * 1000L;
        if (seconds < 1 || _course is not { } course) return;
        if (_activeTab.Value == TabStudy)
        {
            _studySeconds += seconds;
            if (_studySeconds >= 15) SaveStudy();
        }
        if (_activeTab.Value != TabExam || course.Exam is not { Instance.Status: "in_progress" } exam) return;
        exam.TickSeconds(seconds);
        if (exam.Instance.RemainingSeconds == 0) SubmitExam();
        else SaveExam();
    }

    private void SaveStudy()
    {
        if (_course is { } course)
        {
            var elapsed = _studySeconds;
            _studySeconds = 0;
            RunBackgroundSave(() => course.SaveStudyAsync(elapsed));
        }
        _workflowVersion.Value++;
    }

    private void SubmitPractice(ExerciseCardState card)
    {
        if (_course is not { } course) return;
        var grade = card.Submit(card.InputText);
        if (grade.Outcome != LearnFastDomainConstants.GradingOutcomes.FormatError)
        {
            var assisted = card.RevealedHintCount > 0 || card.ShowSolution;
            course.RecordGrade(card.Exercise, grade, assisted, "practice", DateTimeOffset.UtcNow);
            if (StudyState?.Topic.TopicId == card.Exercise.TopicId)
                StudyState.RecordConceptCheck(card.Exercise.Id, !assisted && card.AttemptsUsed == 1
                    && grade.Outcome == LearnFastDomainConstants.GradingOutcomes.Correct);
            SaveStudy();
            RefreshPlan();
        }
        _workflowVersion.Value++;
    }

    private void StartExam()
    {
        if (_course is null) { NavigateTo(TabCourses); return; }
        _course.StartExam();
        if (_course.Exam is null) { SetStatusAndRefresh(AppStrings.Get("action.no_exam")); return; }
        _runtime!.Lifecycle.ActiveExam = _course.Exam;
        _previousTick = Environment.TickCount64;
        SaveExam();
    }

    private void SaveExam(bool render = true)
    {
        if (_course is { } course) RunBackgroundSave(course.SaveExamAsync);
        if (render) _workflowVersion.Value++;
    }

    private void SubmitExam()
    {
        if (_runtime is null || ExamState is not { Report: null } exam) return;
        var report = exam.Submit(_runtime.Grading);
        var now = DateTimeOffset.UtcNow;
        foreach (var item in report.Items)
        {
            _course?.RecordGrade(exam.Exercises[item.ExerciseId], new GradingResult(item.Outcome, item.Score / item.MaxScore),
                false, "exam", now);
        }
        SaveExam();
        SaveStudy();
        RefreshPlan();
    }
}
