using System.Net;
using LearnFast.Agent.Harness;
using LearnFast.Contracts;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Llm;
using Microsoft.Extensions.AI;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class LlmAndBudgetTests
{
    [Fact]
    public void FiveProtocolsAndEnhancerEndpointsNormalizePathsAndRejectSsrf()
    {
        Assert.Equal(
            "https://api.openai.com/v1/chat/completions",
            LlmEndpoint.BuildUri("https://api.openai.com", LlmApiProtocol.ChatCompletions).ToString());
        Assert.Equal(
            "https://api.openai.com/v1/responses",
            LlmEndpoint.BuildUri("https://api.openai.com/v1", LlmApiProtocol.Responses).ToString());
        Assert.Equal(
            "https://api.anthropic.com/v1/messages",
            LlmEndpoint.BuildUri("https://api.anthropic.com", LlmApiProtocol.AnthropicMessages).ToString());
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/interactions",
            LlmEndpoint.BuildUri("https://generativelanguage.googleapis.com", LlmApiProtocol.GoogleInteractions).ToString());
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:streamGenerateContent",
            LlmEndpoint.BuildUri("https://generativelanguage.googleapis.com", LlmApiProtocol.GoogleGenerateContent, "gemini-2.5-flash").ToString());

        Assert.Equal(
            "https://api.example.com/v1/images/generations",
            LlmEndpoint.BuildEnhancerUri("https://api.example.com", EnhancerEndpointKind.ImageGeneration).ToString());
        Assert.Equal(
            "https://api.example.com/v1/audio/transcriptions",
            LlmEndpoint.BuildEnhancerUri("https://api.example.com/v1", EnhancerEndpointKind.AudioTranscription).ToString());
        Assert.Equal(
            "https://api.example.com/v1/audio/speech",
            LlmEndpoint.BuildEnhancerUri("https://api.example.com", EnhancerEndpointKind.AudioSpeech).ToString());

        Assert.Throws<InvalidOperationException>(() => LlmEndpoint.BuildUri("http://api.openai.com", LlmApiProtocol.ChatCompletions));
        Assert.Throws<InvalidOperationException>(() => LlmEndpoint.BuildUri("https://localhost:8080", LlmApiProtocol.ChatCompletions));
        Assert.Throws<InvalidOperationException>(() => LlmEndpoint.BuildUri("https://127.0.0.1/v1", LlmApiProtocol.ChatCompletions));
        Assert.Throws<InvalidOperationException>(() => LlmEndpoint.BuildUri("https://169.254.169.254/latest/meta-data", LlmApiProtocol.ChatCompletions));
        Assert.Throws<InvalidOperationException>(() => LlmEndpoint.BuildUri("https://192.168.1.10", LlmApiProtocol.ChatCompletions));
        Assert.Throws<InvalidOperationException>(() => LlmEndpoint.BuildUri("https://user:pass@api.openai.com", LlmApiProtocol.ChatCompletions));

        Assert.True(LlmEndpoint.IsDisallowedAddress(IPAddress.Parse("10.0.0.1")));
        Assert.True(LlmEndpoint.IsDisallowedAddress(IPAddress.Parse("172.16.0.5")));
        Assert.False(LlmEndpoint.IsDisallowedAddress(IPAddress.Parse("93.184.216.34")));
    }

    [Fact]
    public void ProviderRuntimeMemoryTracksRejectedParametersAndSignedReasoning()
    {
        var memory = new ProviderRuntimeMemory();
        memory.MarkParameterRejected("openai", "temperature");
        memory.SaveSignedReasoning("call-1", "sig-opaque-abc");

        Assert.True(memory.IsParameterRejected("openai", "TEMPERATURE"));
        Assert.False(memory.IsParameterRejected("anthropic", "temperature"));
        Assert.True(memory.TryGetSignedReasoning("call-1", out var sig));
        Assert.Equal("sig-opaque-abc", sig);
    }

    [Fact]
    public async Task GuardedChatClientRetriesOnceWithAggressiveTrimOnContextOverflow()
    {
        var fake = new FakeChatClient(
        [
            FakeChatTurn.Throw(new InvalidOperationException("context_length_exceeded: maximum context length reached")),
            FakeChatTurn.Text("裁剪重试成功。")
        ]);

        using var guarded = new GuardedChatClient(fake, contextWindowTokens: 1_000);
        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, "系统约束"),
            new(ChatRole.Tool, [new FunctionResultContent("old-1", new string('文', 1_500))]),
            new(ChatRole.Assistant, "中间结论"),
            new(ChatRole.User, "继续生成")
        };

        var resp = await guarded.GetResponseAsync(messages, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("裁剪重试成功。", resp.Text);
        Assert.Equal(2, fake.CallCount);
        Assert.True(guarded.ContextTrimCount >= 1);
    }

    [Fact]
    public void BudgetLedgerEnforcesRunDailyLimitsAndPreservesUnknownPrice()
    {
        var unknown = new BudgetLedger(ModelPricing.Unknown);
        Assert.Null(unknown.ReadTotals().Cost);
        Assert.False(unknown.HasUnknownPriceUsage);
        var free = new BudgetLedger(new ModelPricing(0, 0, 0));
        Assert.Equal(0m, free.ReadTotals().Cost);
        unknown.RecordCall(inputTokens: 1_000, outputTokens: 200);
        Assert.Equal(new BudgetTotals(1000, 200, null), unknown.ReadTotals());
        Assert.True(unknown.HasUnknownPriceUsage);
        Assert.Null(unknown.KnownCostSpent);
        Assert.Equal(LearnFastDomainConstants.PriceSources.Unknown, unknown.PriceSource);

        var pricing = new ModelPricing(
            InputPerMillion: 2.0m,
            OutputPerMillion: 8.0m,
            CachedInputPerMillion: 0.5m,
            Source: LearnFastDomainConstants.PriceSources.BuiltinTable,
            VerifiedDate: "2026-12-25");

        var noCache = new BudgetLedger(pricing);
        noCache.RecordCall(100_000, 10_000, cachedInputTokens: 0);

        var withCache = new BudgetLedger(pricing, maxDailyCost: 0.50m, dailyCostSpentBeforeRun: 0.45m);
        withCache.RecordCall(100_000, 10_000, cachedInputTokens: 80_000);

        Assert.True(withCache.KnownCostSpent < noCache.KnownCostSpent);
        var decision = withCache.CheckBeforeNextCall();
        Assert.False(decision.Allowed);
        Assert.Contains("每日金额上限", decision.PauseReason, StringComparison.Ordinal);
    }
}
