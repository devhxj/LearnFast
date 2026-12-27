using LearnFast.App.State;
using LearnFast.App.UI.Styles;
using LearnFast.App.UI.Components;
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
    private long _filmTick;
    private int _frameScheduled;

    private void StartClock()
    {
        _previousTick = Environment.TickCount64;
        _filmTick = _previousTick;
        var interval = 1000 / LearnFast.Core.Watercolor.WatercolorFilmClock.Fps;
        _clock = new Timer(_ =>
        {
            // UI 忙时合并过期帧，只按真实经过时间推进，避免一串过时重绘挤占用户输入。
            if (Interlocked.Exchange(ref _frameScheduled, 1) == 0)
                DispatchUi(() => { Interlocked.Exchange(ref _frameScheduled, 0); Tick(); });
        }, null, interval, interval);
    }

    protected override void OnUnmount()
    {
        if (Root is { } root) root.LayoutCompleted -= OnDesktopLayout;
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
        var now = Environment.TickCount64;
        var interval = 1000 / LearnFast.Core.Watercolor.WatercolorFilmClock.Fps;
        var frames = (int)((now - _filmTick) / interval);
        _filmTick += frames * (long)interval;
        if (frames > 0 && _activeTab.Value == TabStudy && StudyState is { FilmStepPageMode: false } study
            && study.CurrentBlocks.FirstOrDefault(b => b.Type == LearnFastDomainConstants.BlockTypes.Film) is { } film
            && ArcMotionPolicy.Resolve(_motionLevel.Value, SystemPrefersReducedMotion) == AwA.Arc.ArcMotionLevel.Full)
        {
            var last = study.FilmLength(film) - 1;
            if (study.FilmGlobalFrame < last)
            {
                study.FilmGlobalFrame = Math.Min(last, study.FilmGlobalFrame + frames);
                _workflowVersion.Value++;
            }
        }
        var seconds = (int)((now - _previousTick) / 1000);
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
        if (card.Exercise.Type == LearnFastDomainConstants.ExerciseTypes.OpenEnded)
        {
            GradeOpenAnswer(card, null);
            return;
        }
        RecordPractice(course, card, card.Submit(card.InputText));
    }

    private void GradeOpenAnswer(ExerciseCardState card, ExamSessionState? exam)
    {
        if (card.AwaitingGrade || _course is not { } course || _runtime is not { } runtime) return;
        var answer = card.InputText;
        var method = card.GradingMethod;
        var scores = card.ReadSelfAssessment();
        if (string.IsNullOrWhiteSpace(answer) || (method == RubricMethod.Self && scores is null))
        {
            SetStatusAndRefresh(AppStrings.Get("exercise.invalid"));
            return;
        }
        card.AwaitingGrade = true;
        _workflowVersion.Value++;
        RunUiAction(async () =>
        {
            try
            {
                var grade = method == RubricMethod.Self
                    ? LearnFast.Infrastructure.Grading.OpenEndedGradingService.CreateSelfGraded(card.Exercise, scores!)
                    : await runtime.OpenEndedGrader.GradeAsync(card.Exercise, answer, method == RubricMethod.Multiple);
                DispatchUi(() =>
                {
                    // 延迟返回不能把上一个课程或已修改的作答计入当前进度。
                    if (_course != course || answer != card.InputText || grade.GraderScores.Count == 0) return;
                    if (exam is null && course.Practice.Contains(card))
                        RecordPractice(course, card, card.ApplyRubric(grade));
                    else if (exam is not null && exam == course.Exam)
                    {
                        exam.ScoreRubric(card.Exercise.Id, grade);
                        SubmitExam();
                    }
                });
            }
            catch (Exception) when (method != RubricMethod.Self)
            {
                SetStatusAndRefresh(AppStrings.Get("exercise.retry"));
            }
            finally { DispatchUi(() => { card.AwaitingGrade = false; _workflowVersion.Value++; }); }
        });
    }

    private void RecordPractice(CourseWorkspace course, ExerciseCardState card, GradingResult grade)
    {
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
        if (exam.BeginAssessment()) { SaveExam(); return; }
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
