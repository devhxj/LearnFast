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
        _restoreVersion++;
        if (Root is { } root) root.LayoutCompleted -= OnDesktopLayout;
        if (Root?.Host is { } host) host.FrameCompleted -= OnCompletedFrame;
        _workspaceScroll.Stop();
        _scrollFrames.Dispose();
        if (_systemMotion is not null) _systemMotion.PrefersReducedMotionChanged -= OnSystemMotionChanged;
        _systemMotion = null;
        if (!_clearing) _dataRequest?.Cancel();
        StopReading();
        LeaveInput();
        CloseTutorInput();
        _searching?.Cancel();
        _retrievalRequest?.Cancel();
        LeaveModels();
        LeaveSpeech();
        CancelMaterialRead();
        IngestState?.DiscardRecognition();
        _ = SaveCourseDraft();
        OutlineEditor?.Cover.Cancel();
        DiscardAttachment();
        StopCook(true);
        _clock?.Dispose();
        _clock = null;
        if (_studySeconds > 0 && !_dataRetired) SaveStudy();
        FinishLocalSaves();
        base.OnUnmount();
    }

    private void Tick()
    {
        if (_clock is null) return;
        var now = Environment.TickCount64;
        if (_dataTask is not null)
        {
            _previousTick = _filmTick = now;
            return;
        }
        var interval = 1000 / LearnFast.Core.Watercolor.WatercolorFilmClock.Fps;
        var frames = (int)((now - _filmTick) / interval);
        _filmTick += frames * (long)interval;
        if (_activeTab.Value is TabTutor or TabStudy) TutorState?.Reply?.Present();
        if (_materialRead?.TakeProgress() is { } progress && _readProgress != progress)
        {
            _readProgress = progress;
            _workflowVersion.Value++;
        }
        if (_cookPresentationPending && _activeTab.Value == TabCookPanel)
        {
            _cookPresentationPending = false;
            _workflowVersion.Value++;
        }
        if (frames > 0 && _activeTab.Value == TabStudy && _course?.Activity is null or StudyActivity.Lesson
            && StudyState is { } study
            && CurrentMotion == AwA.Arc.ArcMotionLevel.Full)
            study.AdvanceFilms(frames);
        var seconds = (int)((now - _previousTick) / 1000);
        _previousTick += seconds * 1000L;
        if (seconds < 1) return;
        if (_activeTab.Value is TabIngestReview or TabOutline) _ = SaveCourseDraft(periodic: true);
        var utcNow = DateTimeOffset.UtcNow;
        if (_course?.Review.Advance(utcNow) == true || _plan is not null && _plan.LocalDate != CourseWorkspace.LocalDate(utcNow)) RefreshPlan();
        if (_course is not { } course) return;
        if (_activeTab.Value == TabStudy)
        {
            _studySeconds += seconds;
            // 定时记账只更新进度快照。滚动、输入和播放不应每隔 15 秒重建一次学习页。
            if (_studySeconds >= 15) PersistStudy();
        }
        if (_activeTab.Value != TabExam || course.Exam is not { InProgress: true } exam) return;
        exam.TickSeconds(seconds);
        if (exam.Instance.RemainingSeconds == 0) SubmitExam();
        else SaveExam(render: false);
    }

    private void SaveStudy()
    {
        PersistStudy();
        _workflowVersion.Value++;
    }

    private void PersistStudy()
    {
        if (_course is { } course)
        {
            var elapsed = _studySeconds;
            _studySeconds = 0;
            RunBackgroundSave(() => course.SaveStudyAsync(elapsed));
        }
    }

    private void SubmitPractice(ExerciseCardState card)
    {
        if (_course is not { ShowingPractice: true } course || !course.Practice.Contains(card)) return;
        if (card.Exercise.Type == LearnFastDomainConstants.ExerciseTypes.OpenEnded)
        {
            GradeOpenAnswer(card, null);
            return;
        }
        RecordPractice(course, card, card.Submit(card.InputText));
    }

    private void GradeOpenAnswer(ExerciseCardState card, ExamSessionState? exam, TutorPageState? tutor = null)
    {
        if (card.AwaitingGrade || _course is not { } course || _runtime is not { } runtime) return;
        var answer = card.InputText;
        var revision = card.EditorRevision;
        var modeRevision = course.Study?.ModeRevision;
        var method = card.GradingMethod;
        if (exam is not null && (exam != course.Exam || !exam.IsPending(card))) return;
        if (method != RubricMethod.Self && !runtime.HasTextModel)
        {
            SetStatusAndRefresh(AppStrings.Get("exercise.no_model"));
            return;
        }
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
                    if (_course != course || revision != card.EditorRevision) return;
                    if (grade.GraderScores.Count == 0)
                    {
                        SetStatusAndRefresh(AppStrings.Get("exercise.retry"));
                        return;
                    }
                    if (tutor is not null && tutor == course.Tutor)
                        card.ApplyRubric(grade);
                    else if (exam is null && tutor is null && course.ShowingPractice && course.Practice.Contains(card)
                        && modeRevision == course.Study?.ModeRevision)
                        RecordPractice(course, card, card.ApplyRubric(grade));
                    else if (exam is not null && exam == course.Exam && exam.IsPending(card))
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
        if (course.RecordPractice(card, grade, DateTimeOffset.UtcNow))
        {
            SaveStudy();
            RefreshPlan();
        }
        _workflowVersion.Value++;
    }

    private int _examRequest;

    private void PreviewExam()
    {
        if (_course is not { HasActiveExam: false } course) return;
        _examRequest++;
        course.PreviewNextExam();
        _runtime!.Lifecycle.ActiveExam = null;
        _workspaceScroll.ChangePage();
        _workflowVersion.Value++;
    }

    private async Task OpenExamReportAsync(ExamHistoryItem entry)
    {
        if (_course is not { HasActiveExam: false } course || ActiveTabId != TabExam) return;
        var version = ++_examRequest;
        var record = await Task.Run(() => course.ReadReportAsync(entry)).ConfigureAwait(false);
        DispatchUi(() =>
        {
            if (ActiveTabId != TabExam || _course != course || version != _examRequest || course.HasActiveExam) return;
            if (record is null || !course.ShowReport(record))
            {
                SetStatusAndRefresh(AppStrings.Get("exam.history_changed"));
                return;
            }
            _runtime!.Lifecycle.ActiveExam = course.Exam;
            _workspaceScroll.ChangePage();
            _workflowVersion.Value++;
        });
    }

    private void StartExam()
    {
        if (_course is null) { NavigateTo(TabCourses); return; }
        if (_course.HasActiveExam) return;
        _examRequest++;
        _course.StartExam();
        if (_course.Exam is not { InProgress: true }) { SetStatusAndRefresh(AppStrings.Get("action.no_exam")); return; }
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
        if (_runtime is null || ExamState is not { Report: null, CanFinish: true } exam) return;
        if (exam.BeginAssessment()) { SaveExam(); return; }
        FinishExam(abandon: false);
    }

    private void FinishExam(bool abandon)
    {
        if (_course is not { Exam: { CanFinish: true } exam } course || _runtime is null) return;
        LeaveInput();
        _examRequest++;
        RunUiAction(async () =>
        {
            try
            {
                var saving = course.FinishExamAsync(exam, DateTimeOffset.UtcNow, abandon);
                _workflowVersion.Value++;
                // 关窗只等待不依赖 UI 的存盘阶段。如果窗口先销毁，下次打开会按试卷编号补记成绩。
                await TrackLocalSaveAsync(saving).ConfigureAwait(false);
                var saved = await saving.ConfigureAwait(false);
                DispatchUi(() =>
                {
                    if (_course != course || course.Exam != exam) return;
                    var changed = course.ApplyExamResult(exam, saved);
                    _runtime.Lifecycle.ActiveExam = course.Exam;
                    if (changed) SaveStudy();
                    if (ActiveTabId == TabExam) _workspaceScroll.ChangePage();
                    RefreshPlan();
                });
            }
            catch
            {
                DispatchUi(() => { exam.CancelFinish(); _workflowVersion.Value++; });
                throw;
            }
        });
    }
}
