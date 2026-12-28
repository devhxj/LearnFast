using System.Text;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.Composition;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Speech;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class AppShellAndSpeechM15Tests
{
    [Fact]
    public void BothThemesSatisfyWcagContrastAndLocalizationStringsResolve()
    {
        foreach (var p in new[] { ThemePalette.WarmPaper, ThemePalette.PineInk })
        {
            Assert.True(ThemePalette.ContrastRatio(p.Ink, p.Paper) >= 4.5, $"{p.ModeId} Ink/Paper 对比度不足");
            Assert.True(ThemePalette.ContrastRatio(p.Ink, p.Card) >= 4.5, $"{p.ModeId} Ink/Card 对比度不足");
            Assert.True(ThemePalette.ContrastRatio(p.MutedInk, p.Card) >= 4.5, $"{p.ModeId} MutedInk/Card 对比度不足");
            Assert.True(ThemePalette.ContrastRatio(p.Card, p.Indigo) >= 4.5, $"{p.ModeId} Card/Indigo 按钮对比度不足");
        }

        // Windows CI 和开发机的系统语言可能不同，中文文案断言仅覆盖当前测试上下文。
        using var culture = AppStrings.PushScopedCulture(LearnFast.Contracts.LearnFastDomainConstants.UiLocales.ZhHans);
        Assert.Equal("今日", AppStrings.Get("nav.today"));
        Assert.Equal("设置", AppStrings.Get("settings.title"));
        Assert.Equal("按住 F9 说话", AppStrings.Format("speech.hold", AsrConfigPayload.DefaultHotkey));

        // 产品中文名只定义一次：简体中文文案引用同一常量，其他语言界面显示英文名；窗口标题读 app.title，见 01 · 一句话定位。
        // 按语言显式取值，不依赖运行测试的机器是什么系统语言。
        Assert.Equal("学得快", AppStrings.ProductDisplayName);
        Assert.Equal(AppStrings.ProductDisplayName, AppStrings.GetForCulture("app.title", LearnFast.Contracts.LearnFastDomainConstants.UiLocales.ZhHans));
        Assert.Equal($"欢迎使用{AppStrings.ProductDisplayName}", AppStrings.GetForCulture("onboarding.title", LearnFast.Contracts.LearnFastDomainConstants.UiLocales.ZhHans));
        Assert.Equal("LearnFast", AppStrings.GetForCulture("app.title", LearnFast.Contracts.LearnFastDomainConstants.UiLocales.En));
    }

    [Theory]
    [InlineData(MainPage.TabToday, "warm_paper")]
    [InlineData(MainPage.TabToday, "pine_ink")]
    [InlineData(MainPage.TabOnboarding, "warm_paper")]
    [InlineData(MainPage.TabSettings, "warm_paper")]
    [InlineData(MainPage.TabSettings, "pine_ink")]
    public void HeadlessRendersShellOnboardingAndSettingsViewsWithExpectedBackground(string tab, string themeMode)
    {
        using var headless = new LearnFast.App.HeadlessSession();
        var platform = headless.Platform;
        var options = new WindowOptions { Title = "LearnFast M1.5", Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        var dir = Directory.CreateTempSubdirectory("learnfast-m15-ui-");
        try
        {
            using var runtime = new DesktopAppRuntime(
                Path.Combine(dir.FullName, "cfg"),
                Path.Combine(dir.FullName, "data"),
                new InMemoryMasterKeyProvider(),
                new StubAudioProbe(AudioCaptureStatus.NoDevice, 0, "未检测到可用麦克风"));

            host.Mount(new MainPage
            {
                SoftwareMode = true,
                Runtime = runtime,
                InitialTab = tab,
                InitialThemeMode = themeMode
            });
            host.RunFrame();

            var snapshot = host.CaptureSnapshot(1.0f);
            Assert.NotNull(snapshot);
            Assert.Equal(1024, snapshot.Width);
            Assert.Equal(680, snapshot.Height);

            // 校验背景角落像素符合暖纸/松墨主题亮度预期（避免白屏或渲染失效）。
            var px = snapshot.GetPixel(1000, 650);
            if (themeMode == "pine_ink")
            {
                Assert.True(px.R < 0.35f && px.G < 0.35f, $"松墨背景亮度异常: ({px.R}, {px.G}, {px.B})");
            }
            else
            {
                Assert.True(px.R > 0.75f && px.G > 0.70f, $"暖纸背景亮度异常: ({px.R}, {px.G}, {px.B})");
            }
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RuntimeEncryptsConfigsRestoresSampleCourseAndDictationDegradesGracefully()
    {
        using var culture = AppStrings.PushScopedCulture("zh-Hans");
        var dir = Directory.CreateTempSubdirectory("learnfast-m15-rt-");
        try
        {
            var cfgDir = Path.Combine(dir.FullName, "cfg");
            var dataDir = Path.Combine(dir.FullName, "data");
            var fakeProbe = new StubAudioProbe(AudioCaptureStatus.NoDevice, 0, "未检测到可用麦克风");

            using var runtime = new DesktopAppRuntime(cfgDir, dataDir, new InMemoryMasterKeyProvider(), fakeProbe);

            // 1. 加密配置保存后磁盘不得出现明文密钥。
            await runtime.SaveLlmConfigAsync(new LlmProviderConfigPayload
            {
                ProviderKey = "deepseek",
                Protocol = "chat_completions",
                Endpoint = "https://api.deepseek.com",
                ApiKey = "sk-m15-secret-check",
                Model = "deepseek-chat"
            }, TestContext.Current.CancellationToken);
            var rawEnc = await File.ReadAllBytesAsync(Path.Combine(cfgDir, "llm", "config.enc"), TestContext.Current.CancellationToken);
            Assert.DoesNotContain("sk-m15-secret-check", Encoding.UTF8.GetString(rawEnc), StringComparison.Ordinal);
            Assert.Contains("/v1/chat/completions", runtime.PreviewLlmRequestUri(), StringComparison.Ordinal);

            // 2. 示例课一键复制与恢复。
            var manifest = await runtime.EnsureOrRestoreSampleCourseAsync(TestContext.Current.CancellationToken);
            Assert.Equal("三角函数与单位圆", manifest.Title);
            Assert.Equal(2, manifest.Topics.Count);

            // 3. 无麦克风降级提示清晰。
            var micRes = runtime.Dictation.RefreshAvailability();
            Assert.False(micRes.IsAvailable);
            Assert.Equal(DictationState.Unavailable, runtime.Dictation.State);
            Assert.Equal("mic_missing", runtime.Dictation.Diagnostic);
            Assert.Contains("麦克风", DiagnosticLocalizer.Dictation(runtime.Dictation), StringComparison.Ordinal);

            // 4. 有麦克风但缺本地 sherpa-onnx 模型/运行库时同样给出清晰中文降级提示。
            var withMic = new DictationController(
                new StubAudioProbe(AudioCaptureStatus.Available, 1, "已检测到 1 个设备"),
                () => new AsrConfigPayload { ProviderType = "local", LocalModelDir = Path.Combine(dir.FullName, "no-model") });
            withMic.RefreshAvailability();
            Assert.Equal(DictationState.Unavailable, withMic.State);
            Assert.True(withMic.Diagnostic is "missing_asr_runtime" or "missing_asr_model");
            Assert.Contains("sherpa-onnx", DiagnosticLocalizer.Dictation(withMic), StringComparison.Ordinal);

            // 5. 口述流式中间结果 → 术语纠偏 → 撤销。
            withMic.OnInterimSegment("参考脚");
            Assert.Equal(DictationState.Listening, withMic.State);
            var finalRes = withMic.CommitFinalSegment("计算参考脚大小", [new GlossaryEntryPayload("参考角", "定义", ["参考脚"])]);
            Assert.Equal("计算参考角大小", finalRes.CorrectedText);
            Assert.True(withMic.CanUndoCorrection);
            Assert.Equal("计算参考脚大小", withMic.UndoLastCorrection());
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    private sealed class StubAudioProbe(AudioCaptureStatus status, int count, string message) : IAudioCaptureProbe
    {
        public AudioCaptureProbeResult Probe() => new(status, count, message);
    }
}
