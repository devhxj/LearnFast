using System.Net;
using System.Text;
using LearnFast.Agent.Runners;
using LearnFast.App.State;
using LearnFast.Contracts;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Capabilities;
using LearnFast.Core.Grading;
using LearnFast.Core.Validation;
using LearnFast.Infrastructure.Cook;
using LearnFast.Infrastructure.Git;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Persistence;
using LearnFast.Infrastructure.Retrieval;
using Xunit;

namespace LearnFast.IntegrationTests;

public sealed class CookPipelineG7Tests
{
    [Theory]
    [InlineData(true, 429, 2, LearnFastDomainConstants.RunEndReasons.RateLimited)]
    [InlineData(false, 429, 2, LearnFastDomainConstants.RunEndReasons.RateLimited)]
    [InlineData(true, 503, 1, LearnFastDomainConstants.RunEndReasons.Failed)]
    [InlineData(false, 503, 1, LearnFastDomainConstants.RunEndReasons.Failed)]
    [InlineData(true, 0, 1, LearnFastDomainConstants.RunEndReasons.Failed)]
    [InlineData(false, 0, 1, LearnFastDomainConstants.RunEndReasons.Failed)]
    [InlineData(true, 402, 1, LearnFastDomainConstants.RunEndReasons.Paused)]
    [InlineData(false, 402, 1, LearnFastDomainConstants.RunEndReasons.Paused)]
    [InlineData(true, 429, 1, LearnFastDomainConstants.RunEndReasons.RateLimited, true)]
    [InlineData(false, 429, 1, LearnFastDomainConstants.RunEndReasons.RateLimited, true)]
    public async Task RateLimitUsesTypedResponseAndPersistsReplayableStop(bool tools, int status, int calls, string reason,
        bool waitExceedsDeadline = false)
    {
        var ct = TestContext.Current.CancellationToken;
        var dir = Directory.CreateTempSubdirectory("learnfast-typed-retry-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var (_, _, source, _) = BuiltinSampleCourseFactory.Create();
            var retrieval = new HybridRetrievalService(repo, new DisabledEmbeddingClient(), new EmbeddingRequestOptions(),
                new RerankService(new RerankConfigPayload { Mode = "disabled" }));
            Exception error = status switch
            {
                402 => new LlmFatalStopException("insufficient_quota", "余额不足", HttpStatusCode.TooManyRequests),
                429 when waitExceedsDeadline => new LlmRateLimitException("busy", TimeSpan.FromHours(1)),
                429 => new HttpRequestException("busy", null, HttpStatusCode.TooManyRequests),
                0 => new HttpRequestException("敏感响应：连接失败"),
                _ => new HttpRequestException("敏感响应：第 429 页出现限流字样", null, HttpStatusCode.ServiceUnavailable)
            };
            var fake = new FakeChatClient([FakeChatTurn.Throw(error), FakeChatTurn.Throw(error)]);
            var runner = new CookOrchestrator(repo, retrieval, new CookPipelineRoleRunner(() => fake,
                new CourseValidator(new GradingEngine())), new GradingEngine());
            var result = await runner.RunAsync(new CookPipelineRequest
            {
                CourseId = "course", RunId = "run", Sources = [source], MaxRateLimitRetries = 1,
                RateLimitBackoff = TimeSpan.Zero, CapabilitiesProvider = () => new CapabilityProfile { SupportsTools = tools }
            }, ct);
            Assert.Equal(reason, result.EndReason);
            Assert.Equal(calls, fake.CallCount);
            var runDir = Path.Combine(repo.GetCourseDirectory("course"), "runs", "run");
            var events = await File.ReadAllLinesAsync(Path.Combine(runDir, "events.jsonl"), ct);
            var panel = new CookPanelState();
            Assert.Equal(events.Length, panel.ReplayEventsJsonl(events));
            Assert.True(panel.CanResume);
            Assert.Equal(reason, panel.EndReason);
            var usage = (await AtomicJsonStore.ReadAsync(Path.Combine(runDir, "usage.json"), ContractsJsonContext.Default.CookUsageSummaryPayload, ct)).Value!;
            Assert.Equal(calls, usage.ByRole["planner"].Calls);
            Assert.DoesNotContain("敏感响应", await File.ReadAllTextAsync(Path.Combine(runDir, "run.json"), ct));
        }
        finally { CookPipelineG7Tests.DeleteDirectoryForce(dir); }
    }

    [Fact]
    public void BuiltinSampleCoursePassesCourseValidatorWithZeroIssues()
    {
        var (manifest, topics, seedSource, allowed) = BuiltinSampleCourseFactory.Create();
        var validator = new CourseValidator(new GradingEngine());

        Assert.Equal(LearnFastDomainConstants.SourcePageStatuses.Confirmed, seedSource.Pages[0].Status);
        foreach (var topic in topics)
        {
            var result = validator.ValidateTopic(manifest, topic, allowed);
            Assert.True(result.IsValid, $"示例课主题 {topic.TopicId} 校验失败: {string.Join("; ", result.Issues.Select(i => $"{i.Path}:{i.Code}:{i.Message}"))}");
        }
    }

    [Fact]
    public async Task EndToEndG7CookPipelineRunsOutlinePauseRepairResumeGitSnapshotAndNoToolFallback()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-m14-g7-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var git = new GitCourseHistoryService();
            var grading = new GradingEngine();
            var validator = new CourseValidator(grading);

            var seedText = "参考角定义为终边与 x 轴所夹的锐角。例如 150° 的参考角为 30°。";
            var source = new SourceManifestPayload
            {
                SourceId = "s01",
                Title = "三角讲义",
                SourceKind = LearnFastDomainConstants.SourceKinds.TopicSeed,
                RawSha256 = "sha256:seed",
                ConfirmedRawSha256 = "sha256:seed",
                Pages = [new SourcePagePayload { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = seedText }]
            };
            await repo.SaveSourceAsync("c_g7", source, TestContext.Current.CancellationToken);

            var retrieval = new HybridRetrievalService(
                repo,
                new DisabledEmbeddingClient(),
                new EmbeddingRequestOptions(),
                new RerankService(new RerankConfigPayload { Mode = "disabled" }));

            // 工具模式 + 首次故意提交未授权引用，验证宿主校验拒绝并触发自纠。
            var fakeClient = new ScriptedCookFakeChatClient(injectInvalidFirstDraft: true);
            var roleRunner = new CookPipelineRoleRunner(() => fakeClient, validator);
            var orchestrator = new CookOrchestrator(repo, retrieval, roleRunner, grading, git);
            var caps = new CapabilityProfile { SupportsTools = true, ContextWindowTokens = 16_384 };

            // 1. 首次启动暂停在大纲确认门禁（outlineApproved = false）。
            var paused = await orchestrator.RunAsync(new CookPipelineRequest
            {
                CourseId = "c_g7",
                RunId = "run-1",
                Sources = [source],
                CapabilitiesProvider = () => caps,
                OutlineApproved = false,
                Budget = new BudgetLedger(ModelPricing.Unknown)
            }, TestContext.Current.CancellationToken);

            Assert.Equal("awaiting_outline_approval", paused.EndReason);
            Assert.NotNull(paused.Outline);
            var topicCount = CourseScaleProfile.Compact.Topics.Min;
            Assert.Equal(topicCount, paused.Outline.Topics.Count);

            // 2. 确认大纲后继续运行：规划命中 ReuseKey 直接跳过；全部主题 ready；生成 Git 快照。
            var done = await orchestrator.RunAsync(new CookPipelineRequest
            {
                CourseId = "c_g7",
                RunId = "run-1",
                Sources = [source],
                CapabilitiesProvider = () => caps,
                OutlineApproved = true,
                Budget = new BudgetLedger(ModelPricing.Unknown)
            }, TestContext.Current.CancellationToken);

            Assert.Equal(LearnFastDomainConstants.RunEndReasons.Completed, done.EndReason);
            Assert.Equal(topicCount, done.TopicsReady);
            Assert.True(done.ReusedUnitsSkipped >= 1); // 规划单元复用跳过
            Assert.False(string.IsNullOrWhiteSpace(done.GitCommitSha));
            Assert.True(git.HasRepository(repo.GetCourseDirectory("c_g7")));

            var manifest = await repo.LoadManifestAsync("c_g7", TestContext.Current.CancellationToken);
            Assert.NotNull(manifest);
            Assert.All(manifest.Topics, t => Assert.Equal(LearnFastDomainConstants.TopicStatuses.Ready, t.Status));

            // 校验 unknown 单价不记为 0。
            var usagePath = Path.Combine(repo.GetCourseDirectory("c_g7"), "runs", "run-1", "usage.json");
            var usage = (await AtomicJsonStore.ReadAsync(usagePath, ContractsJsonContext.Default.CookUsageSummaryPayload, TestContext.Current.CancellationToken)).Value;
            Assert.NotNull(usage);
            Assert.True(usage.HasUnknownPriceUsage);
            Assert.Null(usage.KnownCostSpent);

            // 3. 再次重跑相同 run-1：所有写作单元命中 ReuseKey 跳过，零重复写作。
            var callsBefore = fakeClient.TotalCalls;
            var rerun = await orchestrator.RunAsync(new CookPipelineRequest
            {
                CourseId = "c_g7",
                RunId = "run-1",
                Sources = [source],
                CapabilitiesProvider = () => caps,
                OutlineApproved = true,
                Budget = new BudgetLedger(ModelPricing.Unknown)
            }, TestContext.Current.CancellationToken);
            Assert.Equal(LearnFastDomainConstants.RunEndReasons.Completed, rerun.EndReason);
            Assert.Equal(callsBefore, fakeClient.TotalCalls);
            Assert.Equal(1 + 3 * topicCount, rerun.ReusedUnitsSkipped);

            var restored = (await AtomicJsonStore.ReadAsync(usagePath, ContractsJsonContext.Default.CookUsageSummaryPayload, TestContext.Current.CancellationToken)).Value;
            Assert.NotNull(restored);
            Assert.NotEmpty(restored.ByRole);
            Assert.Equal(usage.ByRole.OrderBy(pair => pair.Key), restored.ByRole.OrderBy(pair => pair.Key));
            Assert.Equal(usage.TotalInputTokens, restored.TotalInputTokens);
            Assert.Equal(usage.TotalOutputTokens, restored.TotalOutputTokens);
            Assert.True(restored.HasUnknownPriceUsage);

            // 4. 无工具调用模型回退路径（SupportsTools = false）。
            var noToolClient = new ScriptedCookFakeChatClient(injectInvalidFirstDraft: true);
            var noToolRunner = new CookPipelineRoleRunner(() => noToolClient, validator);
            var noToolOrch = new CookOrchestrator(repo, retrieval, noToolRunner, grading);
            var noToolResult = await noToolOrch.RunAsync(new CookPipelineRequest
            {
                CourseId = "c_notool",
                RunId = "run-nt",
                Sources = [source],
                CapabilitiesProvider = () => CapabilityProfile.BaselineTextOnly,
                OutlineApproved = true
            }, TestContext.Current.CancellationToken);
            Assert.Equal(LearnFastDomainConstants.RunEndReasons.Completed, noToolResult.EndReason);
            Assert.Equal(topicCount, noToolResult.TopicsReady);
        }
        finally
        {
            DeleteDirectoryForce(dir);
        }
    }

    internal static void DeleteDirectoryForce(DirectoryInfo dir)
    {
        if (!dir.Exists) return;
        foreach (var file in dir.EnumerateFiles("*", SearchOption.AllDirectories))
        {
            if (file.Attributes.HasFlag(FileAttributes.ReadOnly))
            {
                file.Attributes = FileAttributes.Normal;
            }
        }

        // Windows 索引器会短暂持有刚写出的 JSON。仅重试临时目录的共享冲突，持续占用仍使测试失败。
        for (var attempt = 0; ; attempt++)
        {
            try { dir.Delete(recursive: true); return; }
            catch (IOException ex) when (OperatingSystem.IsWindows() && (ex.HResult & 0xffff) == 32 && attempt < 6)
            {
                Thread.Sleep(25 << attempt);
            }
        }
    }

    [Fact]
    public async Task CookOrchestratorPausesCleanlyOnRateLimit429()
    {
        var dir = Directory.CreateTempSubdirectory("learnfast-m14-429-");
        try
        {
            var repo = new FileSystemCourseRepository(dir.FullName);
            var source = new SourceManifestPayload
            {
                SourceId = "s01", Title = "讲义", SourceKind = LearnFastDomainConstants.SourceKinds.TopicSeed,
                RawSha256 = "sha256:1", ConfirmedRawSha256 = "sha256:1",
                Pages = [new SourcePagePayload { PageNumber = 1, Status = LearnFastDomainConstants.SourcePageStatuses.Confirmed, Text = "参考角" }]
            };
            var retrieval = new HybridRetrievalService(repo, new DisabledEmbeddingClient(), new EmbeddingRequestOptions(), new RerankService(new RerankConfigPayload { Mode = "disabled" }));
            var fake429 = new ScriptedCookFakeChatClient(injectRateLimitAtCall: 1);
            var orch = new CookOrchestrator(repo, retrieval, new CookPipelineRoleRunner(() => fake429, new CourseValidator(new GradingEngine())), new GradingEngine());

            var result = await orch.RunAsync(new CookPipelineRequest
            {
                CourseId = "c_429",
                RunId = "run-429",
                Sources = [source],
                CapabilitiesProvider = () => new CapabilityProfile { SupportsTools = true },
                OutlineApproved = true,
                MaxRateLimitRetries = 0
            }, TestContext.Current.CancellationToken);

            Assert.Equal(LearnFastDomainConstants.RunEndReasons.RateLimited, result.EndReason);
        }
        finally
        {
            if (dir.Exists) dir.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(429, """{"error":{"code":"insufficient_quota","message":"private"}}""", true)]
    [InlineData(429, """{"error":{"type":"insufficient_balance","message":"private"}}""", true)]
    [InlineData(400, """{"error":{"code":"insufficient_quota","message":"private reasoning"}}""", true)]
    [InlineData(429, """{"error":{"code":"busy","message":"private insufficient_quota"}}""", false)]
    [InlineData(429, "private 502 gateway error", false)]
    [InlineData(503, """{"message":"private insufficient_quota 429"}""", false)]
    public async Task HttpFailureUsesStructuredQuotaFieldsAndNeverEchoesResponse(int status, string body, bool fatal)
    {
        var calls = 0;
        using var http = new HttpClient(new StubHttpHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(body) };
        }));
        using var client = new StandardChatCompletionClient(() => new LlmProviderConfigPayload
        {
            ProviderKey = "quota", Endpoint = "https://api.example.com", Protocol = "chat_completions",
            ApiKey = "test", Model = "test-model", ReasoningEffort = "high"
        }, pacer: new ProviderRequestPacer(TimeSpan.Zero), httpClient: http);

        var error = await Assert.ThrowsAnyAsync<HttpRequestException>(() => client.GetResponseAsync(
            [new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "hello")],
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(1, calls);
        Assert.Equal((HttpStatusCode)status, error.StatusCode);
        Assert.DoesNotContain("private", error.Message);
        if (fatal) Assert.IsType<LlmFatalStopException>(error);
        else if (status == 429) Assert.IsType<LlmRateLimitException>(error);
        else Assert.IsType<HttpRequestException>(error);
    }

    [Fact]
    public async Task StandardChatCompletionClientStopsOnConfigChangeAndRemembersRejectedReasoningParam()
    {
        var calls = 0;
        var handler = new StubHttpHandler(req =>
        {
            Interlocked.Increment(ref calls);
            var body = req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty;
            if (body.Contains("reasoning_effort", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(HttpStatusCode.BadRequest)
                {
                    Content = new StringContent("""{"error":{"message":"unknown parameter reasoning_effort"}}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"choices":[{"message":{"content":"ok"},"finish_reason":"stop"}],"usage":{"prompt_tokens":10,"completion_tokens":5}}""", Encoding.UTF8, "application/json")
            };
        });

        using var http = new HttpClient(handler);
        var memory = new ProviderRuntimeMemory();
        var cfg = new LlmProviderConfigPayload
        {
            ProviderKey = "deepseek-test",
            Protocol = "chat_completions",
            Endpoint = "https://api.example.com",
            ApiKey = "sk-dummy-key",
            Model = "test-model",
            ReasoningEffort = "high"
        };

        using var client = new StandardChatCompletionClient(() => cfg, memory, new ProviderRequestPacer(TimeSpan.Zero), http);
        var resp = await client.GetResponseAsync([new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "hi")], cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("ok", resp.Text);
        Assert.Equal(2, calls);
        Assert.True(memory.IsParameterRejected("deepseek-test", "reasoning_effort"));

        // 配置/凭据变更后立即停止发送请求。
        cfg = cfg with { ApiKey = "sk-changed-key" };
        await Assert.ThrowsAsync<LlmFatalStopException>(() =>
            client.GetResponseAsync([new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "hi")], cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData(LlmApiProtocol.ChatCompletions, "reasoning_effort")]
    [InlineData(LlmApiProtocol.Responses, "instructions")]
    [InlineData(LlmApiProtocol.AnthropicMessages, "max_tokens")]
    [InlineData(LlmApiProtocol.GoogleInteractions, "system_instruction")]
    [InlineData(LlmApiProtocol.GoogleGenerateContent, "systemInstruction")]
    public void AllFiveProtocolsEncodeValidUtf8JsonPayloads(LlmApiProtocol protocol, string expectedField)
    {
        var messages = new[]
        {
            new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.System, "只作数据阅读。"),
            new Microsoft.Extensions.AI.ChatMessage(Microsoft.Extensions.AI.ChatRole.User, "讲解参考角。")
        };
        var opts = new Microsoft.Extensions.AI.ChatOptions { MaxOutputTokens = 512 };
        var bytes = StandardChatCompletionClient.WriteRequestBodyUtf8(protocol, "test-model", messages, opts, stream: true, reasoningEffort: "low");
        var json = Encoding.UTF8.GetString(bytes);

        using var doc = System.Text.Json.JsonDocument.Parse(json);
        Assert.True(doc.RootElement.TryGetProperty(expectedField, out _), $"协议 {protocol} 缺少字段 {expectedField}，实际 JSON: {json}");
    }

    private sealed class DisabledEmbeddingClient : IEmbeddingClient
    {
        public bool IsAvailable(EmbeddingRequestOptions options) => false;
        public Task<EmbeddingBatchResult?> EmbedAsync(IReadOnlyList<string> inputs, EmbeddingRequestOptions options, CancellationToken cancellationToken = default) =>
            Task.FromResult<EmbeddingBatchResult?>(null);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
