using LearnFast.App.Composition;
using LearnFast.App.State;
using LearnFast.App.UI.Localization;
using LearnFast.App.UI.Pages;
using LearnFast.App.UI.Styles;
using LearnFast.Contracts.Cook;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Persistence;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class TextModelSettingsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static LlmProviderConfigPayload Original => new()
    {
        ProviderKey = "service", Protocol = "chat_completions", Endpoint = "https://api.example.org",
        Model = "model", ApiKey = "fixture-key", SupportsTools = true, ContextWindowTokens = 8000, MaxOutputTokens = 1000
    };

    [Fact]
    public void EditingTheConnectionResetsToolsAndNeverSendsOldCredentialsToNewService()
    {
        var draft = new TextModelEditor(Original);
        Assert.Empty(draft.NewKey);
        Assert.Equal(Original.ApiKey, draft.ReadConfiguration().ApiKey);
        draft.ChangeProtocol("google_generate_content");
        Assert.False(draft.SupportsTools);
        draft.SupportsTools = true;
        draft.ChangeModel("models/next");
        Assert.Equal("https://api.example.org/v1beta/models/next:generateContent", draft.Preview);
        Assert.False(draft.SupportsTools);
        draft.ChangeKey("replacement");
        draft.ChangeEndpoint("https://other.example.org/v1beta");
        Assert.Empty(draft.NewKey);
        Assert.Throws<FormatException>(() => draft.ReadConnection());
        draft.ChangeKey("next-key");
        Assert.Equal("next-key", draft.ReadConnection().ApiKey);
        draft.ApplyLimits(new(16000, null));
        Assert.Equal(16000, draft.ReadConfiguration().ContextWindowTokens);
        Assert.Equal(1000, draft.ReadConfiguration().MaxOutputTokens);
        draft.ContextTokens = "0";
        Assert.Throws<FormatException>(() => draft.ReadConfiguration());
        Assert.Equal(8000, Original.ContextWindowTokens);
    }

    [Theory]
    [InlineData("https://example.org/v1?key=private")]
    [InlineData("https://example.org/v1#private")]
    [InlineData("https://private@example.org")]
    [InlineData("private")]
    public void InvalidAddressNeverLeaksInPreviewOrDiagnostic(string uri)
    {
        var draft = new TextModelEditor(Original);
        draft.ChangeEndpoint(uri);
        Assert.Null(draft.Preview);
        Assert.DoesNotContain("private", Assert.Throws<FormatException>(() => draft.ReadConfiguration()).Message);
    }

    [Fact]
    public void FullGatewayPathSurvivesMetadataAndRequestAddressNormalization()
    {
        Assert.Equal("https://example.org/proxy/messages",
            LlmEndpoint.BuildUri("https://example.org/proxy/messages/", LlmApiProtocol.AnthropicMessages).AbsoluteUri);
        Assert.Equal("https://example.org/proxy/models/abc",
            LlmEndpoint.BuildModelUri("https://example.org/proxy/messages", LlmApiProtocol.AnthropicMessages, "abc").AbsoluteUri);
        Assert.Equal("https://example.org/v1beta/models/current:generateContent",
            LlmEndpoint.BuildUri("https://example.org/v1beta/models/old:streamGenerateContent",
                LlmApiProtocol.GoogleGenerateContent, "current", false).AbsoluteUri);
    }

    [Theory]
    [InlineData("zh-Hans")]
    [InlineData("en")]
    [InlineData("ja")]
    [InlineData("ko")]
    public void NarrowSettingsCanChangeProtocolTestAndSaveSeparately(string locale)
    {
        using var culture = AppStrings.PushScopedCulture(locale);
        var draft = new TextModelEditor(Original);
        var actions = new List<TextModelAction>();
        using var window = new InteractionWindow(420, 2000);
        window.Mount(new TextModelSettingsView
        {
            Draft = draft, Palette = ThemePalette.WarmPaper, Layout = window.Layout,
            OnApply = actions.Add
        });
        window.Click("Google generateContent");
        Assert.Equal("google_generate_content", draft.Protocol);
        window.Click(AppStrings.Get("settings.test_connection"));
        window.Click(AppStrings.Get("settings.probe_tools"));
        window.Click(AppStrings.Get("settings.read_limits"));
        Assert.Equal([TextModelAction.Test, TextModelAction.ProbeTools, TextModelAction.ReadLimits], actions);
        window.Click(AppStrings.Get("settings.tools_on"));
        Assert.True(draft.SupportsTools);
        window.Click(AppStrings.Get("settings.save_model"));
        Assert.Equal(TextModelAction.Save, actions.Last());
        window.Capture("text-model-" + locale);
    }

    [Fact]
    public async Task TutorOverrideIsEncryptedIndependentAndCanRejoinPrimaryAfterRestart()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-model-");
        var provider = new InMemoryMasterKeyProvider();
        DesktopAppRuntime Open(bool fake = false) => new(Path.Join(dir.FullName, "cfg"), Path.Join(dir.FullName, "data"), provider, useFakeAi: fake);
        try
        {
            using (var runtime = Open())
            {
                await runtime.SaveLlmConfigAsync(Original, Ct);
                Assert.Same(runtime.LlmConfig, runtime.EffectiveTutorModel);
                await runtime.SaveTutorModelAsync(Original with { Model = "tutor", ApiKey = "tutor-key", SupportsTools = false, ContextWindowTokens = 4096 }, Ct);
                Assert.Equal("model", runtime.LlmConfig.Model);
                Assert.True(runtime.BuildCapabilitySnapshot().SupportsTools);
                Assert.False(runtime.BuildTutorCapabilities().SupportsTools);
                Assert.Equal(4096, runtime.BuildTutorCapabilities().ContextWindowTokens);
                Assert.DoesNotContain("tutor-key", await File.ReadAllTextAsync(Path.Join(runtime.ConfigDirectory, "tutor_model", "config.enc"), Ct));
            }
            using (var runtime = Open())
            {
                Assert.Equal("tutor-key", runtime.EffectiveTutorModel.ApiKey);
                await runtime.SaveTutorModelAsync(null, Ct);
                await runtime.SaveLlmConfigAsync(Original with { Model = "next" }, Ct);
            }
            using var restored = Open(true);
            Assert.Equal("next", restored.EffectiveTutorModel.Model);
            Assert.Null(restored.TutorModel.Override);
            Assert.Throws<InvalidOperationException>(() => restored.CreateModelProbe(Original));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }
}
