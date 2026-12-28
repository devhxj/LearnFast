using System.Text.Json;
using LearnFast.Contracts;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Events;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Capabilities;
using Xunit;

namespace LearnFast.Tests;

public sealed class ContractsAndCapabilityTests
{
    [Fact]
    public void LegacySpeechSettingsDefaultToConfirmationAndPreserveExplicitOptOut()
    {
        var type = ContractsJsonContext.Default.AsrConfigPayload;
        var legacy = JsonSerializer.Deserialize("""{"schema_version":1,"language":"auto","future_flag":7}""", type);
        Assert.NotNull(legacy);
        Assert.True(legacy.ConfirmAutoDictation);
        Assert.False(legacy.OnlineConsent);
        var saved = JsonSerializer.Serialize(legacy with { ConfirmAutoDictation = false }, type);
        Assert.Contains("\"confirm_auto_dictation\":false", saved, StringComparison.Ordinal);
        var restored = JsonSerializer.Deserialize(saved, type);
        Assert.NotNull(restored);
        Assert.False(restored.ConfirmAutoDictation);
        Assert.Equal(7, restored.ExtraFields!["future_flag"].GetInt32());
    }

    [Fact]
    public void CourseManifestRoundTripsWithSnakeCaseFields()
    {
        var manifest = new CourseManifestPayload
        {
            Id = "c01",
            Title = "三角函数",
            Origin = LearnFastDomainConstants.CourseOrigins.Local,
            ExamDate = "2027-05-20",
            Topics =
            [
                new TopicSummaryPayload
                {
                    Id = "t01",
                    Title = "任意角的三角函数",
                    Weight = 3,
                    EstimatedMinutes = 35,
                    Status = LearnFastDomainConstants.TopicStatuses.Ready,
                    File = "topics/t01.json"
                }
            ]
        };

        var json = JsonSerializer.Serialize(manifest, ContractsJsonContext.Default.CourseManifestPayload);
        Assert.Contains("\"schema_version\":1", json, StringComparison.Ordinal);
        Assert.Contains("\"exam_date\":\"2027-05-20\"", json, StringComparison.Ordinal);
        Assert.Contains("\"estimated_minutes\":35", json, StringComparison.Ordinal);

        var restored = JsonSerializer.Deserialize(json, ContractsJsonContext.Default.CourseManifestPayload);
        Assert.NotNull(restored);
        Assert.Equal("c01", restored.Id);
        Assert.Equal("三角函数", restored.Title);
        Assert.Single(restored.Topics);
        Assert.Equal("topics/t01.json", restored.Topics[0].File);
    }

    [Fact]
    public void BaselineCapabilityProfileDisablesEnhancementsAndTools()
    {
        var baseline = CapabilityProfile.BaselineTextOnly;

        Assert.False(baseline.SupportsTools);
        Assert.False(baseline.SupportsStructuredOutput);
        Assert.False(baseline.EmbeddingAvailable);
        Assert.False(baseline.RerankAvailable);
        Assert.False(baseline.VisionAvailable);
        Assert.False(baseline.ImageGenerationAvailable);
        Assert.False(baseline.OnlineAsrAvailable);
        Assert.False(baseline.OnlineTtsAvailable);
    }

    [Fact]
    public void AgentRunOutcomeSerializesCachedTokensAndEndReason()
    {
        var outcome = new AgentRunOutcome
        {
            RunId = "run-1",
            RunKey = "topic-t01-lesson",
            EndReason = LearnFastDomainConstants.RunEndReasons.MaxIterations,
            CachedInputTokens = 1280,
            TruncatedToolCallsRejected = 1,
            ContextTrimCount = 2
        };

        var json = JsonSerializer.Serialize(outcome, ContractsJsonContext.Default.AgentRunOutcome);
        Assert.Contains("\"cached_input_tokens\":1280", json, StringComparison.Ordinal);
        Assert.Contains("\"end_reason\":\"max_iterations\"", json, StringComparison.Ordinal);

        var restored = JsonSerializer.Deserialize(json, ContractsJsonContext.Default.AgentRunOutcome);
        Assert.NotNull(restored);
        Assert.Equal(1, restored.TruncatedToolCallsRejected);
        Assert.Equal(2, restored.ContextTrimCount);
    }

    [Fact]
    public void EventChannelFormatterScopesByRunKey()
    {
        var channel = LearnFastDomainConstants.EventChannels.CookAgent("t01-lesson");
        Assert.Equal("cook:agent:t01-lesson", channel);

        var evt = new CookAgentEventPayload("r1", "t01-lesson", 3, "tool_call", "search_sources", "search_sources");
        var json = JsonSerializer.Serialize(evt, ContractsJsonContext.Default.CookAgentEventPayload);
        Assert.Contains("\"tool_name\":\"search_sources\"", json, StringComparison.Ordinal);
    }
}
