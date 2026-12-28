using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Core.Layout;
using LearnFast.Infrastructure.Speech;

namespace LearnFast.App.UI.Pages;

/// <summary>试录和试听期间冻结相应草稿。切页取消采集、推理和播放，试录文本只在当前表单展示。</summary>
public sealed partial class MainPage
{
    private SpeechEditor? _speechInput;
    private SpeechEditor? _narration;
    private SpeechEditor? _activeSpeech;
    private TimedDictationCapture? _sampleCapture;
    private CancellationTokenSource? _speechRequest;
    private bool _testingSpeech;
    private string? _inputFeedback;
    private string? _narrationFeedback;

    private void LeaveSpeech()
    {
        LeaveLocalModels();
        _speechRequest?.Cancel();
        _sampleCapture?.Finish();
        _sampleCapture = null;
        _activeSpeech = _speechInput = _narration = null;
        _inputFeedback = _narrationFeedback = null;
    }

    private void SetOnboardingStep(int step)
    {
        if (_onboardingStep.Value == 2) LeaveModels();
        if (_onboardingStep.Value == 3) LeaveSpeech();
        _onboardingStep.Value = step;
    }

    private Node BuildSpeechSettings(ThemePalette p, AdaptiveLayoutProfile layout, bool input)
    {
        var draft = input ? _speechInput ??= new(_runtime?.AsrConfig ?? new AsrConfigPayload())
            : _narration ??= new(_runtime?.EnhancersConfig.Tts ?? new EnhancerProviderCardPayload());
        return new SpeechSettingsView
        {
            Key = draft, Palette = p, Layout = layout, Draft = draft,
            Feedback = input ? _inputFeedback : _narrationFeedback,
            Busy = _speechRequest is not null, Testing = _testingSpeech && draft == _activeSpeech,
            Processing = input && _sampleCapture is { Processing: true },
            OnProbeDevice = input ? ProbeMicrophone : null,
            OnApply = probe => RunUiAction(() => ApplySpeechAsync(draft, probe)),
            OnStop = () =>
            {
                if (input && _sampleCapture is { Processing: false }) _sampleCapture.Finish();
                else _speechRequest?.Cancel();
            }
        };
    }

    private async Task ApplySpeechAsync(SpeechEditor draft, bool probe)
    {
        if (_runtime is not { } runtime || _speechRequest is not null) return;
        var input = draft.Microphone;
        string? feedback = null;
        var request = _speechRequest = new CancellationTokenSource();
        var ct = request.Token;
        _activeSpeech = draft;
        _testingSpeech = probe;
        if (input) _inputFeedback = AppStrings.Get(probe ? "speech.recording" : "settings.working");
        else _narrationFeedback = AppStrings.Get("settings.working");
        _workflowVersion.Value++;
        var saved = false;
        try
        {
            if (input)
            {
                var config = draft.Input();
                if (probe)
                {
                    feedback = await RecordSampleAsync(runtime, config, ct);
                    return;
                }
                await runtime.SaveAsrConfigAsync(config, ct);
            }
            else
            {
                var config = draft.Narration();
                if (probe)
                {
                    using var service = runtime.CreateNarrationProbe(config);
                    await using var wav = await service.SynthesizeAsync(AppStrings.Get("app.tagline"), "", config.Speed, ct);
                    await DesktopAudio.PlayAsync(wav, ct);
                    feedback = AppStrings.Get("settings.probe_ok");
                    return;
                }
                await runtime.UpdateEnhancerAsync("tts", _ => config, ct);
            }
            saved = true;
            feedback = AppStrings.Get("settings.model_saved");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (FormatException ex) { feedback = ex.Message; }
        catch (SpeechUnavailableException ex) { feedback = DiagnosticLocalizer.Format(ex.Code); }
        catch (TtsUnavailableException ex) { feedback = DiagnosticLocalizer.Format(ex.Code); }
        catch (Exception) { feedback = AppStrings.Get(probe ? "settings.probe_failed" : "settings.save_failed"); }
        finally
        {
            DispatchUi(() =>
            {
                request.Dispose();
                if (_speechRequest != request) return;
                _speechRequest = null;
                _testingSpeech = false;
                _sampleCapture = null;
                if (draft == _activeSpeech)
                {
                    if (input)
                    {
                        _inputFeedback = feedback;
                        if (saved) _speechInput = null;
                    }
                    else
                    {
                        _narrationFeedback = feedback;
                        if (saved) _narration = null;
                    }
                }
                _activeSpeech = null;
                _workflowVersion.Value++;
            });
        }
    }

    private async Task<string> RecordSampleAsync(DesktopAppRuntime runtime, AsrConfigPayload config, CancellationToken ct)
    {
        using var asr = runtime.CreateSpeechProbe(config);
        using var capture = _sampleCapture = new TimedDictationCapture(runtime.StartCapture(),
            TimeSpan.FromSeconds(8), stopped => DispatchUi(() =>
            {
                if (_sampleCapture != stopped || ct.IsCancellationRequested) return;
                _inputFeedback = AppStrings.Get("speech.processing");
                _workflowVersion.Value++;
            }));
        using var stop = ct.Register(capture.Finish);
        var transcript = new DictationTranscript();
        await foreach (var part in asr.StreamAsync(capture.Samples, config.Language, cancellationToken: ct).ConfigureAwait(false))
        {
            var preview = transcript.Update(part);
            DispatchUi(() =>
            {
                if (_sampleCapture != capture || capture.Processing || ct.IsCancellationRequested) return;
                _inputFeedback = preview;
                _workflowVersion.Value++;
            });
        }
        ct.ThrowIfCancellationRequested();
        var result = transcript.Text;
        if (result.Length == 0) return AppStrings.Get("speech.no_words");
        await runtime.SaveOnboardingAsync(runtime.Onboarding with { MicChecked = true, MicAvailable = true }, ct);
        return AppStrings.Format("speech.heard", result);
    }
}
