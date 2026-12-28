using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Core.Chunking;
using LearnFast.Core.Layout;
using LearnFast.Core.Speech;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.UI.Pages;

/// <summary>按住快捷键或单击开始和结束口述。切页、换题或手改文本后不覆盖新输入。</summary>
public sealed partial class MainPage
{
    private long _inputEpoch;
    private long _textRevision;
    private readonly State<string> _editInstruction = new(string.Empty);
    private bool _tutorFocused;
    private DictationTarget? _undoCorrection;
    private string[] _dictationTerms = [];
    private CancellationTokenSource? _proofreading;
    private IDictationCapture? _capture;
    private CancellationTokenSource? _dictationRequest;
    private ExerciseCardState? _focusedAnswer;
    private bool _keyHeld;

    private void LeaveInput()
    {
        // 即使立刻返回原页，之前采集的音频也不能提交到新会话。
        _inputEpoch++;
        _keyHeld = false;
        ResetProofreading();
        _dictationRequest?.Cancel();
        _capture?.Finish();
    }

    private void FocusStudyInput(ExerciseCardState? answer)
    {
        var tutor = answer is null;
        if (_tutorFocused == tutor && _focusedAnswer == answer) return;
        LeaveInput();
        _tutorFocused = tutor;
        _focusedAnswer = answer;
        _workflowVersion.Value++;
    }

    private void ChangeInstruction(string value)
    {
        if (_editInstruction.Value == value) return;
        _textRevision++;
        _editInstruction.Value = value;
    }

    /// <summary>确定本次录音的接收控件。录音期间可以重绘，但切换会话或改写输入后不得再自动落字。</summary>
    public DictationTarget? CaptureDictationTarget()
    {
        EnsureInitializedFromProps();
        var tab = ActiveTabId;
        DictationTarget Bind(Func<string> read, Action<string> write, Func<bool> active, Func<long>? revision = null,
            DictationPurpose purpose = DictationPurpose.Verbatim) =>
            new(read, write, () => ActiveTabId == tab && active(), () => (_inputEpoch, revision?.Invoke() ?? _textRevision), purpose);
        static bool AcceptsSpeech(string kind) => kind is LearnFastDomainConstants.ExerciseTypes.ShortAnswer
            or LearnFastDomainConstants.ExerciseTypes.OpenEnded;

        switch (tab)
        {
            case TabNewCourse when _topicSeedMode.Value && !MaterialsBusy:
                return Bind(() => _seed, s => _seed = s, () => _topicSeedMode.Value && !MaterialsBusy,
                    purpose: DictationPurpose.Prose);
            case TabSearch:
                return Bind(() => _query.Value, ChangeSearchQuery, () => true);
            case TabCourseEdit when _course is { } editing:
                return Bind(() => _editInstruction.Value, ChangeInstruction, () => _course == editing,
                    purpose: DictationPurpose.CourseMessage);
            case TabIngestReview when !MaterialsBusy && IngestState is { CanEdit: true, SelectedSourceId: { } source } review:
                var page = review.SelectedPageNumber;
                var region = review.SelectedRegion;
                return Bind(() => review.EditorText, s => review.ChangeEditorText(source, page, region, s),
                    () => !MaterialsBusy && IngestState == review && review.CanEdit && review.SelectedSourceId == source
                        && review.SelectedPageNumber == page && review.SelectedRegion == region, () => review.EditorRevision,
                    region.Kind is ReviewRegionKind.Page or ReviewRegionKind.Figure ? DictationPurpose.Prose : DictationPurpose.Verbatim);
            case TabTutor:
            case TabStudy when _studyTutorSidebarOpen && _tutorFocused:
                if (TutorState is not { PanelMode: not TutorPanelMode.MemoryPreview, IsStreaming: false } tutor) return null;
                bool Visible() => TutorState == tutor && !tutor.IsStreaming
                    && (tab == TabTutor || (_studyTutorSidebarOpen && _tutorFocused));
                if (tutor is { PanelMode: TutorPanelMode.MainChat, FocusedPractice: { } practice })
                {
                    if (practice.AwaitingGrade || !AcceptsSpeech(practice.Exercise.Type)) return null;
                    var current = tutor.EditorRevision;
                    return Bind(() => practice.InputText, s => practice.InputText = s,
                        () => Visible() && !practice.AwaitingGrade && tutor.EditorRevision == current, () => practice.EditorRevision);
                }
                if (tutor.LocalChangeDraft is not null)
                    return Bind(() => tutor.LocalChangeDraft ?? "", s => tutor.LocalChangeDraft = s,
                        () => Visible() && tutor.LocalChangeDraft is not null, () => tutor.EditorRevision);
                if (tutor.WebSearch is { } search)
                    return search.Busy ? null : Bind(() => search.Query, s => search.Query = s,
                        () => Visible() && tutor.WebSearch == search && !search.Busy, () => tutor.EditorRevision);
                if (tutor.PanelMode == TutorPanelMode.MainChat)
                    return Bind(() => tutor.DraftInput, s => tutor.DraftInput = s, Visible, () => tutor.EditorRevision,
                        DictationPurpose.CourseMessage);
                return tutor.EditingExcerpt
                    ? Bind(() => tutor.SideQuestionExcerpt ?? "", s => tutor.SideQuestionExcerpt = s, Visible, () => tutor.EditorRevision)
                    : Bind(() => tutor.SidePrompt, s => tutor.SidePrompt = s, Visible, () => tutor.EditorRevision,
                        DictationPurpose.CourseMessage);
            case TabStudy when _course is { } course:
                if (!course.ShowingPractice) return null;
                var modeRevision = course.Study?.ModeRevision;
                var target = _focusedAnswer is { } focused && course.Practice.Contains(focused) ? focused :
                    course.RecommendedPractice(DateTimeOffset.UtcNow) is { } next && AcceptsSpeech(next.Exercise.Type)
                        ? next : course.Practice.FirstOrDefault(c => AcceptsSpeech(c.Exercise.Type));
                if (target is null || !AcceptsSpeech(target.Exercise.Type) || target.AwaitingGrade) return null;
                return Bind(() => target.InputText, s => target.InputText = s,
                    () => _course == course && course.ShowingPractice && modeRevision == course.Study?.ModeRevision
                        && !target.AwaitingGrade && course.Practice.Contains(target),
                    () => target.EditorRevision);
            case TabExam when ExamState is { InProgress: true, Instance.QuestionIds.Count: > 0 } exam:
                var id = exam.Instance.QuestionIds[exam.CurrentIndex];
                if (!exam.Exercises.TryGetValue(id, out var exercise) || !AcceptsSpeech(exercise.Type)) return null;
                return Bind(() => exam.Instance.DraftAnswers.GetValueOrDefault(id, ""),
                    s => { exam.SetDraftAnswer(id, s); SaveExam(); },
                    () => ExamState == exam && exam.InProgress && exam.Instance.QuestionIds[exam.CurrentIndex] == id,
                    () => exam.EditorRevision);
            default: return null;
        }
    }

    private Node BuildDictation(ThemePalette palette, AdaptiveLayoutProfile layout)
    {
        if (_runtime?.AsrConfig is not { ProviderType: not "disabled" } settings || CaptureDictationTarget() is null) return new Div();
        _ = _micVersion.Value;
        var row = new Div { Style = "display:flex; flex-direction:row; gap:8px; align-items:center; flex-wrap:wrap;" };
        row.Children.Add(new DictationTrigger
        {
            Palette = palette, Layout = layout, Hotkey = settings.Hotkey, Recording = _capture is not null,
            Start = () => RunUiAction(DictateAsync), Finish = () => _capture?.Finish(), Cancel = LeaveInput
        });
        if (_capture is not null && _runtime.Dictation.InterimText is { Length: > 0 } pending)
            row.Children.Add(new Text(pending) { Style = $"color:{palette.MutedInk}; font-size:13px; flex:1; min-width:100px;" });
        if (_undoCorrection?.CanUndo == true)
            row.Children.Add(UiPrimitives.Button(palette, layout, AppStrings.Get("mic.undo"), UiButtonVariant.Secondary, UndoDictation, compact: true));
        if (_dictationTerms.Length > 0 && _undoCorrection is { CurrentResult: { } previous } current)
            row.Children.Add(UiPrimitives.Button(palette, layout, AppStrings.Get(_proofreading is null
                ? "mic.check_terms" : "mic.cancel_check"), UiButtonVariant.Secondary, () =>
            {
                if (_proofreading is { } pending) pending.Cancel();
                else RunUiAction(() => ProofreadAsync(current, previous));
            }, compact: true));
        return row;
    }

    private void ResetProofreading()
    {
        _proofreading?.Cancel();
        _proofreading = null;
        _dictationTerms = [];
        _undoCorrection = null;
    }

    /// <summary>仅响应本次点击。不会发送输入框原有前缀、对话、答题内容或音频。</summary>
    private async Task ProofreadAsync(DictationTarget target, HotwordCorrectionResult previous)
    {
        if (_runtime is not { } runtime || _undoCorrection != target || _dictationTerms.Length == 0
            || !ReferenceEquals(previous, target.CurrentResult) || _proofreading is not null) return;
        var request = _proofreading = new CancellationTokenSource();
        _micVersion.Value++;
        HotwordCorrectionResult? suggestion = null;
        try
        {
            suggestion = await runtime.DictationProofreader.CheckAsync(previous.CorrectedText, _dictationTerms, request.Token)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 失败时只提示未完成，不展示模型响应或可能包含用户口述的服务端消息。
            suggestion = null;
        }
        finally
        {
            DispatchUi(() =>
            {
                using var cleanup = request;
                if (_proofreading != request) return;
                _proofreading = null;
                _micVersion.Value++;
                if (request.IsCancellationRequested || !ReferenceEquals(previous, target.CurrentResult)) return;
                if (suggestion is null) { _statusBanner.Value = AppStrings.Get("mic.check_failed"); return; }
                _dictationTerms = [];
                if (!suggestion.WasModified) { _statusBanner.Value = AppStrings.Get("mic.no_changes"); return; }
                if (!target.TryCorrect(previous, suggestion)) return;
                runtime.Dictation.RememberCorrection(target.CurrentResult!);
                _statusBanner.Value = DiagnosticLocalizer.Dictation(runtime.Dictation);
                _workflowVersion.Value++;
            });
        }
    }

    private void ReleaseKey(string key)
    {
        if (_keyHeld && key.Equals(_runtime?.AsrConfig.Hotkey, StringComparison.OrdinalIgnoreCase))
        {
            _keyHeld = false;
            _capture?.Finish();
        }
    }

    private async Task DictateAsync()
    {
        if (_runtime is not { } runtime || _capture is not null || CaptureDictationTarget() is not { } target) return;
        var controller = runtime.Dictation;
        controller.RefreshAvailability();
        if (controller.State != DictationState.Idle)
        {
            SetStatusAndRefresh(DiagnosticLocalizer.Dictation(controller));
            return;
        }
        var glossary = ActiveTabId is TabStudy or TabExam or TabTutor or TabCourseEdit ? _course?.Manifest.Glossary : null;
        using var capture = _capture = runtime.StartCapture();
        var request = _dictationRequest = new CancellationTokenSource();
        var ct = request.Token;
        // 防止窗口失焦时丢失 KeyUp 后一直采集。
        using var timeout = new Timer(_ => capture.Finish(), null, TimeSpan.FromSeconds(DictationController.MaxRecordingSeconds), Timeout.InfiniteTimeSpan);
        ResetProofreading();
        _workflowVersion.Value++;
        try
        {
            var segments = new List<string>();
            await foreach (var part in runtime.SpeechRecognizer.StreamAsync(capture.Samples, runtime.AsrConfig.Language, cancellationToken: ct).ConfigureAwait(false))
            {
                if (part.IsFinal) segments.Add(part.Text);
                var preview = string.Join(" ", segments) + (part.IsFinal ? "" : part.Text);
                DispatchUi(() =>
                {
                    if (target.IsCurrent && _capture == capture)
                    {
                        controller.OnInterimSegment(preview);
                        _micVersion.Value++;
                    }
                });
            }
            var text = string.Join(" ", segments).Trim();
            DispatchUi(() =>
            {
                if (_capture != capture || !target.IsCurrent || ct.IsCancellationRequested) return;
                if (text.Length == 0) { _statusBanner.Value = AppStrings.Get("speech.no_words"); return; }
                var result = controller.CommitFinalSegment(text, glossary, target.Purpose);
                if (!target.TryAppend(result)) return;
                _statusBanner.Value = result.WasModified ? DiagnosticLocalizer.Dictation(controller) : "";
                if (target.Purpose == DictationPurpose.CourseMessage && runtime.AsrConfig.EnableGlossaryCorrection
                    && glossary is { Count: > 0 } && runtime.HasTextModel)
                    _dictationTerms = GlossaryHotwordCorrector.SelectCorrectionTerms(glossary);
                if (result.WasModified || _dictationTerms.Length > 0) _undoCorrection = target;
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        finally
        {
            DispatchUi(() =>
            {
                request.Dispose();
                if (_capture != capture) return;
                _dictationRequest = null;
                if (controller.State == DictationState.Listening)
                {
                    if (_statusBanner.Value == controller.InterimText) _statusBanner.Value = string.Empty;
                    controller.DiscardInterim();
                }
                _capture = null;
                _workflowVersion.Value++;
            });
        }
    }
}
