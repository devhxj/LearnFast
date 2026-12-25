using System.Text.Json;
using AwAUI;
using AwAUI.Headless;
using AwAUI.Platform;
using AwAUI.Render;
using AwAUI.Text.Testing;
using AwAUI.UI;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Serialization;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class LocalizationCjkEnTests
{
    [Fact]
    public void AllFourCjkEnCatalogsHaveExactKeyParityAndNoEmptyValues()
    {
        var zh = AppStrings.GetCatalogSnapshot(LearnFastDomainConstants.UiLocales.ZhHans);
        var ja = AppStrings.GetCatalogSnapshot(LearnFastDomainConstants.UiLocales.Ja);
        var ko = AppStrings.GetCatalogSnapshot(LearnFastDomainConstants.UiLocales.Ko);
        var en = AppStrings.GetCatalogSnapshot(LearnFastDomainConstants.UiLocales.En);

        Assert.NotEmpty(zh);
        Assert.Equal(4, AppStrings.SupportedLanguages.Count);

        foreach (var (code, catalog) in new[] { ("ja", ja), ("ko", ko), ("en", en) })
        {
            var missing = zh.Keys.Except(catalog.Keys, StringComparer.Ordinal).ToList();
            var extra = catalog.Keys.Except(zh.Keys, StringComparer.Ordinal).ToList();
            Assert.True(missing.Count == 0, $"{code} 缺少文案键：{string.Join(", ", missing)}");
            Assert.True(extra.Count == 0, $"{code} 多余文案键：{string.Join(", ", extra)}");
            Assert.All(catalog, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"{code} 键 {kv.Key} 不能为空"));
        }

        Assert.All(zh, kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), $"zh-Hans 键 {kv.Key} 不能为空"));
    }

    [Fact]
    public void ResolveSupportedCultureAndTranslationsMapRegionalTagsAccurately()
    {
        Assert.Equal("zh-Hans", AppStrings.ResolveSupportedCulture("zh-CN"));
        Assert.Equal("zh-Hans", AppStrings.ResolveSupportedCulture("zh-SG"));
        Assert.Equal("ja", AppStrings.ResolveSupportedCulture("ja-JP"));
        Assert.Equal("ko", AppStrings.ResolveSupportedCulture("ko-KR"));
        Assert.Equal("en", AppStrings.ResolveSupportedCulture("en-GB"));
        Assert.Equal("en", AppStrings.ResolveSupportedCulture("fr-FR"));

        Assert.Equal("学得快", AppStrings.GetForCulture("app.title", "zh-Hans"));
        Assert.Equal("LearnFast", AppStrings.GetForCulture("app.title", "en"));
        Assert.Equal("設定", AppStrings.GetForCulture("nav.settings", "ja"));
        Assert.Equal("설정", AppStrings.GetForCulture("nav.settings", "ko"));
        Assert.Equal("Settings", AppStrings.GetForCulture("nav.settings", "en"));
        Assert.Equal("오늘", AppStrings.GetForCulture("nav.today", "ko"));
        Assert.Equal("Today", AppStrings.GetForCulture("nav.today", "en"));
    }

    [Fact]
    public void UiThemePayload_RoundTripsLanguageAndDefaultsLegacyFilesToSystem()
    {
        var payload = new UiThemePayload { Mode = "pine_ink", Language = LearnFastDomainConstants.UiLocales.Ja };
        var json = JsonSerializer.Serialize(payload, ContractsJsonContext.Default.UiThemePayload);
        Assert.Contains("\"language\":\"ja\"", json, StringComparison.Ordinal);

        var loaded = JsonSerializer.Deserialize(json, ContractsJsonContext.Default.UiThemePayload);
        Assert.Equal("ja", loaded!.Language);

        // 旧版本 ui-theme.json 未包含 language 字段时默认回退 system，不破坏既有用户配置。
        var legacy = JsonSerializer.Deserialize("""{"schema_version":1,"mode":"warm_paper"}""", ContractsJsonContext.Default.UiThemePayload);
        Assert.Equal(LearnFastDomainConstants.UiLocales.System, legacy!.Language);
    }

    [Theory]
    [InlineData("zh-Hans", MainPage.TabSettings, "warm_paper")]
    [InlineData("ja", MainPage.TabSettings, "pine_ink")]
    [InlineData("ko", MainPage.TabToday, "warm_paper")]
    [InlineData("en", MainPage.TabSettings, "pine_ink")]
    public void HeadlessRendersMainPageInAllFourCjkEnLocales(string locale, string tab, string themeMode)
    {
        var platform = new HeadlessPlatform();
        var options = new WindowOptions { Title = "LearnFast i18n", Size = new Size(1024, 680) };
        var window = platform.CreateWindow(options);
        using var backend = new SoftwareRenderBackend();
        var host = new UIHost(window, backend, new TestTextEngine(), platform.Dispatcher, platform.HeadlessSettings, options);

        host.Mount(new MainPage
        {
            SoftwareMode = true,
            InitialTab = tab,
            InitialThemeMode = themeMode,
            InitialLanguage = locale
        });
        host.RunFrame();

        var snapshot = host.CaptureSnapshot(1.0f);
        Assert.NotNull(snapshot);
        Assert.Equal(1024, snapshot.Width);
        Assert.Equal(680, snapshot.Height);
        var px = snapshot.GetPixel(1000, 650);
        Assert.True(themeMode == "pine_ink" ? px.R < 0.35f && px.G < 0.35f : px.R > 0.75f && px.G > 0.70f);
    }

    [Fact]
    public void DiagnosticLocalizer_MapsKnownCodesAcrossAllFourLocalesAndFallsBackGracefully()
    {
        string[] locales = ["zh-Hans", "ja", "ko", "en"];
        string[] codes =
        [
            "anti_bot_or_auth_wall", "invalid_url", "non_https_scheme", "embedded_credentials",
            "ssrf_private_or_loopback", "cross_origin_blocked", "mutating_http_method",
            "auth_challenge_path", "mutating_lms_action", "read_only_allowed",
            "tts_disabled", "empty_text", "missing_local_tts_model",
            "online_tts_not_configured", "unsupported_tts_provider",
            "asr_disabled", "missing_asr_model", "missing_asr_runtime",
            "online_stream_unsupported", "online_asr_not_configured", "local_transcribe_pending",
            "format_error", "empty_input", "invalid_number", "invalid_expression",
            "domain_error", "wrong_unit", "missing_unit", "near_miss",
            "form_not_factored", "requires_rubric_grader", "invalid_rubric",
            "out_of_tolerance", "not_equivalent"
        ];

        foreach (var code in codes)
        {
            var values = new HashSet<string>(StringComparer.Ordinal);
            foreach (var locale in locales)
            {
                var localized = DiagnosticLocalizer.FormatForCulture(code, locale);
                Assert.False(string.IsNullOrWhiteSpace(localized));
                Assert.NotEqual($"diag.{code}", localized);
                Assert.NotEqual(code, localized);
                values.Add(localized);
            }

            // 四种语言应对同一诊断码给出各自本地化表述。
            Assert.Equal(4, values.Count);
        }

        Assert.Equal("fallback text", DiagnosticLocalizer.FormatForCulture("unregistered_code", "en", "fallback text"));
        Assert.Equal("unregistered_code", DiagnosticLocalizer.FormatForCulture("unregistered_code", "en"));
        Assert.Equal("Unknown", DiagnosticLocalizer.FormatForCulture(null, "en"));
    }
}
