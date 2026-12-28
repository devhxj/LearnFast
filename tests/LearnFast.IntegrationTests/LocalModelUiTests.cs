using LearnFast.App.Composition;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.LocalModels;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Speech;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>在真实设置和引导页检查选择、取消、离线导入与重新校验。默认用空目录，不访问网络或采集麦克风。</summary>
public sealed class LocalModelUiTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("lf-model-ui-");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    public void Dispose() => _root.Delete(true);

    private sealed class Microphone : IAudioCaptureProbe
    {
        public int Count { get; private set; }
        public AudioCaptureProbeResult Probe()
        {
            Count++;
            return new(AudioCaptureStatus.Available, 1, "stub");
        }
    }

    private sealed class FolderDialog : IPlatformFileDialogService
    {
        public string? Folder { get; set; }
        public CancellationToken Pending { get; private set; }
        public bool SupportsDirectorySelection => true;
        public async Task<string?> PickDirectoryAsync(string title, CancellationToken cancellationToken)
        {
            Pending = cancellationToken;
            if (Folder is null) await Task.Delay(Timeout.Infinite, cancellationToken);
            return Folder;
        }
        public Task<string?> PickOpenFileAsync(string title, IReadOnlyList<string> extensions, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<string?> PickSaveFileAsync(string title, string fileName, string extension, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private DesktopAppRuntime Create(FolderDialog dialogs, Microphone? mic = null) =>
        new(Path.Combine(_root.FullName, "config"), Path.Combine(_root.FullName, "data"),
            new InMemoryMasterKeyProvider(), mic ?? new(), fileDialogs: dialogs, useFakeAi: true);

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public async Task OnboardingOffersOnlySpeechPackagesAndDeviceProbeIgnoresDisabledDictation(string language)
    {
        using var culture = AppStrings.PushScopedCulture(language);
        var mic = new Microphone();
        var dialogs = new FolderDialog();
        using var runtime = Create(dialogs, mic);
        await runtime.SaveAsrConfigAsync(new AsrConfigPayload { ProviderType = "disabled", Hotkey = "F7" }, Ct);
        await runtime.SaveOnboardingAsync(runtime.Onboarding with { CurrentStep = 3 }, Ct);
        Assert.Equal(AppStrings.Format("speech.hold", "F7"), DiagnosticLocalizer.Dictation(runtime.Dictation));
        Assert.Equal(AudioCaptureStatus.Disabled, runtime.Dictation.RefreshAvailability().Status);
        Assert.Equal(0, mic.Count);
        using var window = new InteractionWindow(420, 2300);
        window.Mount(new MainPage { Runtime = runtime, InitialTab = MainPage.TabOnboarding, InitialLanguage = language });
        Assert.True(window.Has(AppStrings.Get("main.onboarding_detail_3")));
        Assert.Equal(0, mic.Count);
        Assert.False(window.Has(AppStrings.Get("speech.record")));
        Assert.False(window.Has(LocalModelPackage.Embedding.Name));
        Assert.False(window.Has(AppStrings.Get("weights.download")));
        window.Click(LocalModelPackage.Dictation.Name);
        Assert.True(window.Has(AppStrings.Get("weights.use.dictation")));
        window.Click(LocalModelPackage.Transcription.Name);
        Assert.True(window.Has(AppStrings.Get("weights.terms")));
        window.Bounds(AppStrings.Get("weights.download"));
        window.Capture("local-model-" + language);
        window.Click(LocalModelPackage.Vad.Name);
        window.Click(AppStrings.Get("weights.import"));
        window.WaitFor(AppStrings.Get("cook.cancel"));
        window.Click(AppStrings.Get("cook.cancel"));
        window.WaitFor(AppStrings.Get("weights.import"));
        Assert.True(dialogs.Pending.IsCancellationRequested);
        Assert.Equal(LocalModelInstallState.Missing, runtime.LocalModels.Inspect(LocalModelPackage.Vad));
        window.Click(AppStrings.Get("onboarding.probe_mic"));
        window.WaitFor(AppStrings.Get("speech.device_found"));
        Assert.Equal(1, mic.Count);
        Assert.True(runtime.Onboarding.MicAvailable);
        Assert.Equal("disabled", runtime.AsrConfig.ProviderType);
        window.Click(AppStrings.Get("weights.import"));
        window.Click(AppStrings.Get("onboarding.next") + " →");
        Assert.True(dialogs.Pending.IsCancellationRequested);
        Assert.False(window.Has(AppStrings.Get("weights.title")));
    }

    [Fact]
    public void SettingsHandleIncompleteOfflineFoldersAndNeverOverwriteExistingModels()
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        var dialogs = new FolderDialog { Folder = _root.FullName };
        using var runtime = Create(dialogs);
        var package = LocalModelPackage.Embedding;
        var target = Path.Combine(runtime.DataDirectory, "models", package.DirectoryName);
        using var window = new InteractionWindow(1040, 6200);
        window.Mount(new MainPage { Runtime = runtime, InitialTab = MainPage.TabSettings });
        foreach (var model in LocalModelPackage.All)
        {
            window.Click(model.Name);
            window.Bounds(AppStrings.Get("weights.use." + model.Id));
        }
        window.Click(package.Name);
        window.Click(AppStrings.Get("weights.import"));
        window.WaitFor(AppStrings.Get("weights.mismatch"));
        Assert.False(Directory.Exists(target));
        Directory.CreateDirectory(target);
        var modelFile = Path.Combine(target, "model.onnx");
        File.WriteAllText(modelFile, "local version");
        window.Click(package.Name);
        window.Click(package.Name);
        Assert.False(window.Has(AppStrings.Get("weights.download")));
        Assert.False(window.Has(AppStrings.Get("weights.import")));
        window.Click(AppStrings.Get("weights.verify"));
        window.WaitFor(AppStrings.Get("weights.mismatch"));
        Assert.Equal("local version", File.ReadAllText(modelFile));
        Assert.False(runtime.AsrConfig.OnlineConsent);
    }
}
