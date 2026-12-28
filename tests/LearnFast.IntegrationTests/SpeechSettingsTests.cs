using System.Net;
using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Components;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Speech;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class SpeechSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static AsrConfigPayload Online => new()
    {
        ProviderType = "online", Endpoint = "https://api.example.org", Model = "asr", ApiKey = "test",
        OnlineConsent = true, Language = "zh"
    };

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public int Requests { get; private set; }
        public byte[] Audio { get; private set; } = [];
        public string? Language { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal("/v1/audio/transcriptions", request.RequestUri!.AbsolutePath);
            var form = Assert.IsType<MultipartFormDataContent>(request.Content);
            foreach (var part in form)
            {
                if (part.Headers.ContentDisposition?.Name?.Trim('"') == "language")
                    Language = await part.ReadAsStringAsync(cancellationToken);
                else if (part.Headers.ContentDisposition?.Name?.Trim('"') == "file")
                    Audio = await part.ReadAsByteArrayAsync(cancellationToken);
            }
            return new(HttpStatusCode.OK) { Content = new StringContent("""{"text":"test"}""") };
        }
    }

    [Fact]
    public async Task ExplicitOnlineDictationSendsOneWaveWithNoSharedFileConsent()
    {
        var settings = Online;
        var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        using var recognizer = new HybridSpeechRecognizer(() => settings, http, fileConfig: () => settings with { OnlineConsent = false });
        using var pcm = new MemoryStream(new byte[3200]);
        // 单个最低有效位仍是信号，不能把低音量录音误判为全零。
        pcm.Position = 3198;
        pcm.WriteByte(1);
        pcm.Position = 0;
        var item = Assert.Single(await recognizer.StreamAsync(pcm, cancellationToken: Ct).ToListAsync(Ct));
        Assert.True(item.IsFinal);
        Assert.Equal("test", item.Text);
        Assert.Equal(0.1, item.EndSeconds, 3);
        Assert.Equal("zh", handler.Language);
        Assert.Equal(0.1, WavePcmReader.DurationSeconds(new MemoryStream(handler.Audio)));
        await Assert.ThrowsAsync<SpeechUnavailableException>(() => recognizer.TranscribeAsync("audio.wav", cancellationToken: Ct));
        Assert.Equal(1, handler.Requests);
    }

    [Fact]
    public async Task CancelledOrRevokedOnlineCaptureIsNeverUploaded()
    {
        var settings = Online;
        var handler = new CaptureHandler();
        using var http = new HttpClient(handler);
        using var recognizer = new HybridSpeechRecognizer(() => settings, http);
        using var source = new CallbackStream(() => settings = settings with { OnlineConsent = false });
        await Assert.ThrowsAsync<SpeechUnavailableException>(async () =>
            await recognizer.StreamAsync(source, cancellationToken: Ct).ToListAsync(Ct));
        settings = Online;
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var cancelled = new CallbackStream(cancel.Cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
            await recognizer.StreamAsync(cancelled, cancellationToken: cancel.Token).ToListAsync(cancel.Token));
        using var empty = new MemoryStream();
        Assert.Empty(await recognizer.StreamAsync(empty, cancellationToken: Ct).ToListAsync(Ct));
        using var silent = new MemoryStream(new byte[5 * 32000]);
        Assert.Empty(await recognizer.StreamAsync(silent, cancellationToken: Ct).ToListAsync(Ct));
        using var excess = new MemoryStream(new byte[DictationController.MaxRecordingSeconds * 32000 + 2]);
        await Assert.ThrowsAsync<InvalidDataException>(async () =>
            await recognizer.StreamAsync(excess, cancellationToken: Ct).ToListAsync(Ct));
        Assert.Equal(0, handler.Requests);
    }

    private sealed class CallbackStream(Action duringRead) : MemoryStream(new byte[3200])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            duringRead();
            return base.ReadAsync(buffer, cancellationToken);
        }
    }

    [Fact]
    public void HoldToSpeakEndsOnReleaseAndShortPressKeepsRecording()
    {
        using var window = new InteractionWindow(420, 300);
        var events = new List<string>();
        window.Mount(new DictationTrigger
        {
            Palette = ThemePalette.WarmPaper, Hotkey = "F6", Start = () => events.Add("start"),
            Finish = () => events.Add("end"), Cancel = () => events.Add("cancel")
        });
        var label = AppStrings.Format("speech.hold", "F6");
        var bounds = window.Bounds(label);
        window.Press(new(bounds.X + 12, bounds.Y + 12), 550);
        Assert.Equal(["start", "end"], events);
        window.Click(label);
        Assert.Equal(["start", "end", "start"], events);
    }

    private sealed class AvailableMicrophone : IAudioCaptureProbe
    {
        public AudioCaptureProbeResult Probe() => new(AudioCaptureStatus.Available, 1, "stub");
    }

    // 模拟设备停止后尚未读完最后一帧。只有取消能解除读取，不返回采样，也不会发出网络请求。
    private sealed class PendingCapture : MemoryStream, IDictationCapture
    {
        public Stream Samples => this;
        public int StopCount { get; private set; }
        public CancellationToken Request { get; private set; }
        public void Finish() => StopCount++;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Request = cancellationToken;
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UserCanCancelAfterRecordingStopsWithoutRestartingTheDevice(bool trial)
    {
        var root = Directory.CreateTempSubdirectory("learnfast-stopping-");
        try
        {
            using var device = new PendingCapture();
            var starts = 0;
            using var runtime = new DesktopAppRuntime(Path.Join(root.FullName, "cfg"), Path.Join(root.FullName, "data"),
                new InMemoryMasterKeyProvider(), new AvailableMicrophone(), useFakeAi: true)
            {
                StartCapture = () => { starts++; return device; }
            };
            await runtime.SaveAsrConfigAsync(Online, Ct);
            await runtime.SaveOnboardingAsync(runtime.Onboarding with { CurrentStep = 3 }, Ct);
            using var window = new InteractionWindow(1024, trial ? 2200 : 768);
            window.Mount(new MainPage { Runtime = runtime, InitialTab = trial ? MainPage.TabOnboarding : MainPage.TabSearch });
            var start = trial ? AppStrings.Get("speech.record") : AppStrings.Format("speech.hold", Online.Hotkey);
            var finish = AppStrings.Get(trial ? "speech.stop" : "mic.stop");
            var cancel = AppStrings.Get("speech.cancel_asr");
            Assert.Equal(0, starts);
            window.Click(start);
            window.WaitFor(finish);
            Assert.Equal(1, starts);
            Assert.Equal(0, device.StopCount);
            window.Click(finish);
            window.WaitFor(cancel);
            Assert.True(window.Has(AppStrings.Get("speech.processing")));
            Assert.False(window.Has(finish));
            Assert.Equal(1, device.StopCount);
            Assert.False(device.Request.IsCancellationRequested);
            if (!trial) Assert.Equal(DictationState.Processing, runtime.Dictation.State);
            window.Capture(trial ? "speech-processing-trial" : "speech-processing-search");
            window.Click(cancel);
            window.WaitFor(start);
            Assert.True(device.Request.IsCancellationRequested);
            Assert.Equal(1, starts);
            Assert.Equal(1, device.StopCount);
            Assert.Equal(DictationState.Idle, runtime.Dictation.State);
            Assert.Empty(runtime.Dictation.CommittedText);
            Assert.False(window.Has(cancel));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(root); }
    }

    [Fact]
    public void LatePreviewDoesNotReturnToListeningOrChangeCommittedText()
    {
        var controller = new DictationController(new AvailableMicrophone(), () => Online);
        controller.CommitFinalSegment("original");
        controller.OnCaptureFinished();
        controller.OnInterimSegment("tail");
        Assert.Equal(DictationState.Processing, controller.State);
        Assert.Equal("tail", controller.InterimText);
        controller.DiscardInterim();
        Assert.Equal(DictationState.Idle, controller.State);
        Assert.Empty(controller.InterimText);
        Assert.Equal("original", controller.CommittedText);
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public void InputSettingsUseTheSelectedLanguageHotkeyAndIndependentPermission(string locale)
    {
        using var culture = AppStrings.PushScopedCulture(locale);
        var input = new SpeechEditor(new AsrConfigPayload());
        var actions = new List<bool>();
        using var window = new InteractionWindow(420, 1400);
        window.Mount(new SpeechSettingsView
        {
            Draft = input, Palette = ThemePalette.WarmPaper, Layout = window.Layout, OnApply = actions.Add
        });
        Assert.True(input.Input().ConfirmAutoDictation);
        window.Click(AppStrings.Get("speech.speed_first"));
        Assert.False(input.Input().ConfirmAutoDictation);
        window.Click(AppStrings.Get("speech.en"));
        Assert.False(input.Input().ConfirmAutoDictation);
        window.Click("F10");
        window.Click(AppStrings.Get("speech.correction_off"));
        window.Click(AppStrings.Get("speech.format_off"));
        window.Click(AppStrings.Get("speech.record"));
        var config = input.Input();
        Assert.Equal("F10", config.Hotkey);
        Assert.Equal("en", config.Language);
        Assert.False(config.EnableGlossaryCorrection);
        Assert.False(config.FormatProse);
        Assert.Equal([true], actions);
        window.Capture("dictation-" + locale);
        window.Click(AppStrings.Get("speech.online"));
        window.Click(AppStrings.Get("speech.record"));
        Assert.Single(actions);
        window.Click(AppStrings.Get("share.consent_no"));
        Assert.True(input.Consent);
        window.Click(AppStrings.Get("speech.record"));
        Assert.Equal(2, actions.Count);
    }

    [Fact]
    public void VoicePreviewAndSaveAreIndependentAndSwitchingModeInvalidatesConsent()
    {
        var draft = new SpeechEditor(new EnhancerProviderCardPayload());
        var actions = new List<bool>();
        using var window = new InteractionWindow(420, 1300);
        window.Mount(new SpeechSettingsView
        {
            Draft = draft, Palette = ThemePalette.WarmPaper, Layout = window.Layout, OnApply = actions.Add
        });
        window.Click(AppStrings.Get("speech.local"));
        window.Click(1.25.ToString("0.##") + "×");
        window.Click(AppStrings.Get("speech.play"));
        var cfg = draft.Narration();
        Assert.Equal(1.25, cfg.Speed);
        Assert.Equal("0", cfg.Voice);
        Assert.Equal("local", cfg.ProviderType);
        Assert.False(cfg.OnlineConsent);
        Assert.Equal([true], actions);
        window.Click(AppStrings.Get("settings.save_model"));
        Assert.Equal([true, false], actions);
        draft.Speed = "2.1";
        Assert.Throws<FormatException>(() => draft.Narration());
        draft.Speed = "1";
        draft.Voice = "-1";
        Assert.Throws<FormatException>(() => draft.Narration());
        draft.Choose("online");
        draft.ChangeEndpoint("https://example.org");
        draft.ChangeKey("test");
        draft.ChangeModel("tts");
        draft.Voice = "voice";
        draft.ToggleConsent();
        Assert.True(draft.Narration().OnlineConsent);
        draft.ChangeEndpoint("https://other.example.org");
        Assert.False(draft.Consent);
        Assert.Empty(draft.NewKey);
        Assert.Throws<FormatException>(() => draft.Narration());
    }

    [Fact]
    public async Task RuntimePreservesLanguageHotkeyAndUnrelatedEnhancementChanges()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-speech-");
        var provider = new InMemoryMasterKeyProvider();
        DesktopAppRuntime Open() => new(Path.Join(dir.FullName, "cfg"), Path.Join(dir.FullName, "data"), provider, useFakeAi: true);
        try
        {
            using (var app = Open())
            {
                await app.SaveAsrConfigAsync(Online with { Hotkey = "F7", ConfirmAutoDictation = false }, Ct);
                await app.SaveThemeAsync(app.Theme with { LineHeight = 1.9 }, Ct);
                await Task.WhenAll(app.UpdateEnhancerAsync("tts", card => card with { Voice = "3", Speed = 1.25 }, Ct),
                    app.UpdateEnhancerAsync("vision", card => card with { Model = "v" }, Ct));
            }
            using var restored = Open();
            Assert.Equal("F7", restored.AsrConfig.Hotkey);
            Assert.False(restored.AsrConfig.ConfirmAutoDictation);
            Assert.Equal("zh", restored.AsrConfig.Language);
            Assert.Equal(1.9, restored.Theme.LineHeight);
            Assert.Equal("3", restored.EnhancersConfig.Tts.Voice);
            Assert.Equal(1.25, restored.EnhancersConfig.Tts.Speed);
            Assert.Equal("v", restored.EnhancersConfig.Vision.Model);
            Assert.False(restored.BuildCapabilitySnapshot().OnlineAsrAvailable);
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public void ReadingLineHeightChangesParagraphLayoutWithoutChangingContent()
    {
        var (manifest, topics, _, _) = BuiltinSampleCourseFactory.Create();
        var lesson = topics[0].Lessons[0];
        var body = string.Concat(Enumerable.Repeat("这是一段用来检查行距的正文。", 10));
        var state = new StudyPageState(manifest, topics[0], lesson with
        {
            Steps = [[new ContentBlockPayload { Type = LearnFastDomainConstants.BlockTypes.Text, Text = body }]]
        });
        float Height(double height)
        {
            using var window = new InteractionWindow(580, 1600);
            window.Mount(new StudyView { State = state, Palette = ThemePalette.WarmPaper, Layout = window.Layout, ReadingHeight = height });
            var bounds = window.Bounds(body);
            window.Capture("line-height-" + UiDesignTokens.ReadingLineHeight(height));
            return (float)bounds.Height;
        }
        Assert.True(Height(2.2) > Height(1.4));
        Assert.Equal("1.65", UiDesignTokens.ReadingLineHeight(double.NaN));
    }
}
