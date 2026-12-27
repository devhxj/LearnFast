using AwAUI.UI;
using LearnFast.App.State;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.UI.Pages;

/// <summary>按住快捷键或单击开始和结束口述。切页、换题或手改文本后不覆盖新输入。</summary>
public sealed partial class MainPage
{
    private sealed record DictationTarget(Func<string> Read, Action<string> Write, Func<bool> IsCurrent);
    private IDictationCapture? _capture;
    private ExerciseCardState? _focusedAnswer;
    private Action? _undoCorrection;
    private bool _keyHeld;

    private DictationTarget? GetTarget()
    {
        switch (ActiveTabId)
        {
            case TabNewCourse: return new(() => _seed, s => _seed = s, () => ActiveTabId == TabNewCourse);
            case TabSearch: return new(() => _query.Value, s => _query.Value = s, () => ActiveTabId == TabSearch);
            case TabIngestReview when IngestState is { SelectedSourceId: { } source, SelectedPage: { } page } review:
                return new(() => review.SelectedPage?.Text ?? "", s => review.ReplaceText(source, page.PageNumber, s),
                    () => ActiveTabId == TabIngestReview && IngestState == review && review.SelectedSourceId == source
                        && review.SelectedPageNumber == page.PageNumber);
            case TabStudy when _course is { } course:
                var cards = course.Practice.Where(c => c.Exercise.Type == LearnFastDomainConstants.ExerciseTypes.ShortAnswer);
                var target = cards.FirstOrDefault(c => c == _focusedAnswer) ?? cards.FirstOrDefault();
                if (target is null) return null;
                return new(() => target.InputText, s => target.InputText = s,
                    () => ActiveTabId == TabStudy && _course == course && course.Practice.Contains(target));
            default: return null;
        }
    }

    private Node BuildDictation(ThemePalette palette, AdaptiveLayoutProfile layout)
    {
        if (_runtime is null || GetTarget() is null) return new Div();
        var row = new Div { Style = "display:flex; flex-direction:row; gap:8px; align-items:center; flex-wrap:wrap;" };
        row.Children.Add(UiPrimitives.Button(palette, layout,
            AppStrings.Get(_capture is null ? "mic.hold_hint" : "mic.stop"), UiButtonVariant.Secondary,
            () => { if (_capture is not null) _capture.Finish(); else RunUiAction(DictateAsync); }, compact: true));
        if (_undoCorrection is not null)
            row.Children.Add(UiPrimitives.Button(palette, layout, AppStrings.Get("mic.undo"), UiButtonVariant.Secondary, UndoDictation, compact: true));
        return row;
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
        if (_runtime is not { } runtime || _capture is not null || GetTarget() is not { } target) return;
        var controller = runtime.Dictation;
        controller.RefreshAvailability();
        if (controller.State != DictationState.Idle)
        {
            SetStatusAndRefresh(controller.StatusMessage);
            return;
        }
        var original = target.Read();
        var glossary = _course?.Manifest.Glossary;
        using var capture = _capture = DesktopAudio.Start();
        // 防止窗口失焦时丢失 KeyUp 后一直采集。
        using var timeout = new Timer(_ => capture.Finish(), null, 60000, Timeout.Infinite);
        _undoCorrection = null;
        _workflowVersion.Value++;
        try
        {
            var segments = new List<string>();
            await foreach (var part in runtime.SpeechRecognizer.StreamAsync(capture.Samples, runtime.AsrConfig.Language).ConfigureAwait(false))
            {
                if (part.IsFinal) segments.Add(part.Text);
                var preview = string.Join(" ", segments) + (part.IsFinal ? "" : part.Text);
                DispatchUi(() => { controller.OnInterimSegment(preview); _statusBanner.Value = preview; });
            }
            var text = string.Join(" ", segments).Trim();
            DispatchUi(() =>
            {
                var result = controller.CommitFinalSegment(text, glossary);
                if (text.Length == 0 || !target.IsCurrent() || target.Read() != original) return;
                var updated = original + result.CorrectedText;
                target.Write(updated);
                _statusBanner.Value = controller.StatusMessage;
                if (result.WasModified)
                    _undoCorrection = () =>
                    {
                        if (target.IsCurrent() && target.Read() == updated) target.Write(original + result.OriginalText);
                    };
            });
        }
        finally
        {
            DispatchUi(() => { _capture = null; _workflowVersion.Value++; });
        }
    }
}
