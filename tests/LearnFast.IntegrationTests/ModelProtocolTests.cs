using System.Net;
using System.Text.Json;
using LearnFast.Contracts.Cook;
using LearnFast.Infrastructure.Llm;
using Microsoft.Extensions.AI;
using Xunit;

namespace LearnFast.IntegrationTests;

/// <summary>以离线 HTTP 边界验证真实请求和流式响应，包含最后一个事件才判定截断的供应商。</summary>
public sealed class ModelProtocolTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly ChatMessage Question = new(ChatRole.User, "Explain the angle.");

    private static LlmProviderConfigPayload Config(string protocol) => new()
    {
        Endpoint = "https://example.com/route", ProviderKey = "sample", ApiKey = "unit",
        Protocol = protocol, Model = "model-A"
    };

    private sealed class Handler(params string[] messages) : HttpMessageHandler
    {
        private int _index;
        public List<(Uri Uri, string Method, string Header, string? Body)> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string? body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            Requests.Add((request.RequestUri!, request.Method.Method, request.Headers.ToString(), body));
            return new(HttpStatusCode.OK) { Content = new StringContent(messages[_index++]) };
        }
    }

    private static StandardChatCompletionClient Client(string protocol, HttpClient http) =>
        new(() => Config(protocol), pacer: new ProviderRequestPacer(TimeSpan.Zero), httpClient: http);

    private static async Task<List<ChatResponseUpdate>> StreamAsync(IChatClient client) =>
        await client.GetStreamingResponseAsync([Question], cancellationToken: Ct).ToListAsync(Ct);

    [Fact]
    public async Task AClientCreatedBetweenRolesMustObserveTheOriginalRunConfiguration()
    {
        var handler = new Handler();
        using var http = new HttpClient(handler);
        var initial = Config("chat_completions");
        using var client = new StandardChatCompletionClient(() => initial with { ApiKey = "changed" },
            pacer: new ProviderRequestPacer(TimeSpan.Zero), httpClient: http, expectedConfig: initial);
        var failure = await Assert.ThrowsAsync<LlmFatalStopException>(() => client.GetResponseAsync([Question], cancellationToken: Ct));
        Assert.Equal("config_changed", failure.Code);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AnthropicStreamMergesCacheAndFinalOutputWithoutCountingTheFirstTokenTwice()
    {
        const string events = """
            event: message_start
            data: {"message":{"usage":{"input_tokens":10,"cache_creation_input_tokens":6,"cache_read_input_tokens":4,"output_tokens":1}}}

            event: content_block_start
            data: {"index":0,"content_block":{"type":"tool_use","id":"c","name":"find","input":{}}}

            event: content_block_delta
            data: {"index":0,"delta":{"type":"input_json_delta","partial_json":"{\"name\":"}}

            event: content_block_delta
            data: {"index":0,"delta":{"type":"input_json_delta","partial_json":"\"角\"}"}}

            event: message_delta
            data: {"delta":{"stop_reason":"tool_use"},"usage":{"output_tokens":14}}

            event: message_stop
            data: {"type":"message_stop"}

            """;
        using var http = new HttpClient(new Handler(events + "\n"));
        using var client = Client("anthropic_messages", http);
        var updates = await StreamAsync(client);
        var all = updates.SelectMany(u => u.Contents).ToArray();
        var usage = Assert.Single(all.OfType<UsageContent>()).Details;
        Assert.Equal(20, usage.InputTokenCount);
        Assert.Equal(4, usage.CachedInputTokenCount);
        Assert.Equal(14, usage.OutputTokenCount);
        Assert.Equal("角", Assert.Single(all.OfType<FunctionCallContent>()).Arguments!["name"]?.ToString());
    }

    [Fact]
    public async Task ResponsesCombinesArgumentsAndDoesNotRepeatCompletedTextOrFunctionCalls()
    {
        const string events = """
            data: {"type":"response.output_text.delta","delta":"ready"}

            data: {"type":"response.output_item.done","output_index":1,"item":{"type":"reasoning","encrypted_content":"opaque"}}

            data: {"type":"response.output_item.added","output_index":2,"item":{"type":"function_call","call_id":"c","name":"find","arguments":""}}

            data: {"type":"response.function_call_arguments.delta","output_index":2,"delta":"{\"name\":\"test\"}"}

            data: {"type":"response.completed","response":{"status":"completed","usage":{"input_tokens":55,"output_tokens":10},"output":[{"type":"message","content":[{"type":"output_text","text":"ready"}]},{"type":"reasoning","encrypted_content":"opaque"},{"type":"function_call","call_id":"c","name":"find","arguments":"{\"name\":\"test\"}"}]}}

            """;
        var handler = new Handler(events + "\n", """{"status":"completed","output":[{"type":"message","content":[{"type":"output_text","text":"done"}]}]}""");
        using var http = new HttpClient(handler);
        using var client = Client("responses", http);
        var updates = await StreamAsync(client);
        Assert.Equal("ready", string.Concat(updates.Select(u => u.Text)));
        var all = updates.SelectMany(u => u.Contents).ToArray();
        var call = Assert.Single(all.OfType<FunctionCallContent>());
        Assert.Equal("test", call.Arguments!["name"]?.ToString());
        Assert.Equal(55, Assert.Single(all.OfType<UsageContent>()).Details.InputTokenCount);
        var next = await client.GetResponseAsync([Question, new(ChatRole.Assistant, [call]),
            new(ChatRole.Tool, [new FunctionResultContent(call.CallId, "result")])], cancellationToken: Ct);
        Assert.Equal("done", next.Text);
        using var follow = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.Equal("opaque", follow.RootElement.GetProperty("input")[1].GetProperty("encrypted_content").GetString());
        Assert.False(follow.RootElement.GetProperty("store").GetBoolean());
    }

    [Fact]
    public async Task ChatStreamReplaysOpaqueReasoningOnlyOnTheMatchingToolTurn()
    {
        const string events = """
            data: {"choices":[{"delta":{"reasoning_content":"opaque"}}]}

            data: {"choices":[{"delta":{"tool_calls":[{"index":0,"id":"c","function":{"name":"find","arguments":"{}"}}]},"finish_reason":"tool_calls"}]}

            data: {"choices":[],"usage":{"prompt_tokens":15,"prompt_cache_hit_tokens":5,"completion_tokens":3}}

            data: [DONE]

            """;
        var handler = new Handler(events + "\n", """{"choices":[{"message":{"content":"done"},"finish_reason":"stop"}]}""");
        using var http = new HttpClient(handler);
        using var client = Client("chat_completions", http);
        var updates = await StreamAsync(client);
        Assert.Empty(string.Concat(updates.Select(u => u.Text)));
        var all = updates.SelectMany(u => u.Contents).ToArray();
        var call = Assert.Single(all.OfType<FunctionCallContent>());
        Assert.Equal(5, Assert.Single(all.OfType<UsageContent>()).Details.CachedInputTokenCount);
        await client.GetResponseAsync([Question, new(ChatRole.Assistant, [call]),
            new(ChatRole.Tool, [new FunctionResultContent(call.CallId, "result")])], cancellationToken: Ct);
        using var follow = JsonDocument.Parse(handler.Requests[1].Body!);
        Assert.Equal("opaque", follow.RootElement.GetProperty("messages")[1].GetProperty("reasoning_content").GetString());
    }

    [Theory]
    [InlineData("""{"choices":[{"message":{"tool_calls":[{"id":"c","function":{"name":"find","arguments":"{"}}]},"finish_reason":"tool_calls"}]}""")]
    [InlineData("""{"choices":[{"message":{"tool_calls":[{"id":"c","function":{"name":"find","arguments":"[]"}}]},"finish_reason":"tool_calls"}]}""")]
    [InlineData("""{"choices":[{"message":{"tool_calls":[{"id":"c","function":{"name":"find","arguments":"{\"a\":1,\"a\":2}"}}]},"finish_reason":"tool_calls"}]}""")]
    [InlineData("""{"choices":[{"message":{"tool_calls":[{"id":"c","function":{"name":"find","arguments":"{}"}}]}}]}""")]
    public async Task MalformedOrIncompleteCallsCannotRunAsAnEmptyObject(string body)
    {
        using var http = new HttpClient(new Handler(body));
        using var client = Client("chat_completions", http);
        var result = await client.GetResponseAsync([Question], cancellationToken: Ct);
        Assert.Equal(ChatFinishReason.Length, result.FinishReason);
        Assert.Empty(result.Messages.Single().Contents);
    }

    [Theory]
    [InlineData("google_generate_content", "/v1beta/models/model-A", "x-goog-api-key", """{"inputTokenLimit":2000,"outputTokenLimit":800}""", 2000, 800)]
    [InlineData("google_interactions", "/v1beta/models/model-A", "x-goog-api-key", """{"inputTokenLimit":4096}""", 4096, null)]
    [InlineData("anthropic_messages", "/v1/models/model-A", "x-api-key", """{"max_input_tokens":8192,"max_tokens":1024}""", 8192, 1024)]
    [InlineData("chat_completions", "/v1/models/model-A", "Authorization", """{"id":"model-A","owned_by":"test"}""", null, null)]
    [InlineData("responses", "/v1/models/model-A", "Authorization", """{"context_length":2048,"max_output_tokens":-1}""", 2048, null)]
    public async Task MetadataHonorsProtocolAndNeverInventsLimits(string protocol, string path, string header, string json, int? context, int? output)
    {
        var handler = new Handler(json);
        using var http = new HttpClient(handler);
        using var client = Client(protocol, http);
        var limits = await client.GetModelLimitsAsync(Ct);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("GET", request.Method);
        Assert.Equal("/route" + path, request.Uri.AbsolutePath);
        Assert.Contains(header, request.Header, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("unit", request.Uri.AbsoluteUri);
        Assert.Null(request.Body);
        Assert.Equal(context, limits.ContextTokens);
        Assert.Equal(output, limits.OutputTokens);
    }

    [Theory]
    [InlineData("learnfast_probe", "ok", "tool_calls", true)]
    [InlineData("learnfast_probe", "ok", "length", false)]
    [InlineData("other", "ok", "tool_calls", false)]
    [InlineData("learnfast_probe", "wrong", "tool_calls", false)]
    public async Task ToolProbeRequiresTheRequestedCallAndAnIntactReply(string name, string ping, string finish, bool expected)
    {
        var handler = new Handler($$$$"""{"choices":[{"message":{"tool_calls":[{"id":"c","function":{"name":"{{{{name}}}}","arguments":"{\"ping\":\"{{{{ping}}}}\"}"}}]},"finish_reason":"{{{{finish}}}}"}]}""");
        using var http = new HttpClient(handler);
        using var client = Client("chat_completions", http);
        Assert.Equal(expected, await client.ProbeToolSupportAsync(Ct));
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task GenerateContentDistinguishesMethodsAndRoundTripsDeclaredFunctions()
    {
        const string call = """{"candidates":[{"content":{"parts":[{"functionCall":{"id":"call-1","name":"learnfast_probe","args":{"ping":"ok"}},"thoughtSignature":"opaque"}]},"finishReason":"STOP"}]}""";
        var handler = new Handler(call, call,
            "data: {\"candidates\":[{\"content\":{\"parts\":[{\"text\":\"yes\"}]},\"finishReason\":\"STOP\"}]}\n\n");
        using var http = new HttpClient(handler);
        using var client = Client("google_generate_content", http);
        Assert.True(await client.ProbeToolSupportAsync(Ct));
        using var probe = JsonDocument.Parse(handler.Requests[0].Body!);
        var declaration = probe.RootElement.GetProperty("tools")[0].GetProperty("functionDeclarations")[0];
        Assert.Equal("learnfast_probe", declaration.GetProperty("name").GetString());
        Assert.Equal("/route/v1beta/models/model-A:generateContent", handler.Requests[0].Uri.AbsolutePath);
        var response = await client.GetResponseAsync([Question], cancellationToken: Ct);
        var function = Assert.IsType<FunctionCallContent>(Assert.Single(response.Messages.Single().Contents));
        Assert.Equal("call-1", function.CallId);
        var stream = await client.GetStreamingResponseAsync(
            [Question, response.Messages.Single(), new(ChatRole.Tool, [new FunctionResultContent(function.CallId, "ok")])],
            cancellationToken: Ct).ToListAsync(Ct);
        Assert.Equal("yes", string.Concat(stream.Select(u => u.Text)));
        Assert.Equal("/route/v1beta/models/model-A:streamGenerateContent?alt=sse", handler.Requests[2].Uri.PathAndQuery);
        using var follow = JsonDocument.Parse(handler.Requests[2].Body!);
        var contents = follow.RootElement.GetProperty("contents");
        var assistant = contents[1].GetProperty("parts")[0];
        Assert.Equal("opaque", assistant.GetProperty("thoughtSignature").GetString());
        var result = contents[2].GetProperty("parts")[0].GetProperty("functionResponse");
        Assert.Equal("learnfast_probe", result.GetProperty("name").GetString());
        Assert.Equal("call-1", result.GetProperty("id").GetString());
    }

    [Fact]
    public async Task InteractionsKeepsTypedStepsAndReplaysSignatureWithoutExposingThoughts()
    {
        const string call = """{"status":"requires_action","steps":[{"type":"thought","signature":"signed","summary":[{"type":"text","text":"hidden"}]},{"type":"function_call","id":"c","name":"learnfast_probe","arguments":{"ping":"ok"}}]}""";
        var handler = new Handler(call, call, """{"status":"completed","steps":[{"type":"model_output","content":[{"type":"text","text":"ok"}]}],"usage":{"total_input_tokens":12,"total_cached_tokens":5,"total_output_tokens":2}}""");
        using var http = new HttpClient(handler);
        using var client = Client("google_interactions", http);
        Assert.True(await client.ProbeToolSupportAsync(Ct));
        using var probe = JsonDocument.Parse(handler.Requests[0].Body!);
        Assert.Equal("function", probe.RootElement.GetProperty("tools")[0].GetProperty("type").GetString());
        var first = await client.GetResponseAsync([Question], cancellationToken: Ct);
        Assert.Empty(first.Text);
        Assert.Equal(ChatFinishReason.ToolCalls, first.FinishReason);
        var second = await client.GetResponseAsync([Question, first.Messages.Single(),
            new(ChatRole.Tool, [new FunctionResultContent("c", "ok")])], cancellationToken: Ct);
        using var follow = JsonDocument.Parse(handler.Requests[2].Body!);
        Assert.False(follow.RootElement.GetProperty("store").GetBoolean());
        var steps = follow.RootElement.GetProperty("input");
        Assert.Equal("user_input", steps[0].GetProperty("type").GetString());
        Assert.Equal("signed", steps[1].GetProperty("signature").GetString());
        Assert.Equal("function_call", steps[2].GetProperty("type").GetString());
        Assert.Equal("function_result", steps[3].GetProperty("type").GetString());
        Assert.Equal("learnfast_probe", steps[3].GetProperty("name").GetString());
        Assert.Equal("c", steps[3].GetProperty("call_id").GetString());
        Assert.Equal("ok", second.Text);
        Assert.Equal(12, second.Usage?.InputTokenCount);
        Assert.Equal(2, second.Usage?.OutputTokenCount);
        Assert.Equal(5, second.Usage?.CachedInputTokenCount);
    }

    [Fact]
    public async Task InteractionStepStreamSupportsSplitArgumentsAndReportsUsageOnce()
    {
        const string events = """
            data: {"event_type":"step.start","index":0,"step":{"type":"model_output"}}

            data: {"event_type":"step.delta","index":0,"delta":{"type":"text","text":"hi"}}

            data: {"event_type":"step.stop","index":0}

            data: {"event_type":"step.start","index":1,"step":{"type":"function_call","id":"a","name":"search","arguments":{}}}

            data: {"event_type":"step.delta","index":1,"delta":{"type":"arguments_delta","arguments":"{\"q\":"}}

            data: {"event_type":"step.delta","index":1,"delta":{"type":"arguments_delta","arguments":"\"book\"}"}}

            data: {"event_type":"step.stop","index":1,"usage":{"total_input_tokens":8}}

            data: {"event_type":"interaction.completed","interaction":{"status":"requires_action","usage":{"total_input_tokens":10,"total_output_tokens":2}}}

            """;
        using var http = new HttpClient(new Handler(events + "\n"));
        using var client = Client("google_interactions", http);
        var stream = await StreamAsync(client);
        Assert.Equal("hi", string.Concat(stream.Select(u => u.Text)));
        var content = stream.SelectMany(u => u.Contents).ToArray();
        var call = Assert.Single(content.OfType<FunctionCallContent>());
        Assert.Equal("book", call.Arguments!["q"]?.ToString());
        Assert.Equal(10, Assert.Single(content.OfType<UsageContent>()).Details.InputTokenCount);
        Assert.Equal(ChatFinishReason.ToolCalls, stream.Last().FinishReason);
    }

    [Theory]
    [InlineData("chat_completions", """{"choices":[{"delta":{"tool_calls":[{"id":"one","index":0,"function":{"name":"a","arguments":"{}"}}]}}]}""", """{"choices":[{"finish_reason":"length"}]}""")]
    [InlineData("responses", """{"type":"response.output_item.done","item":{"type":"function_call","name":"a","call_id":"one","arguments":"{}"}}""", """{"type":"response.incomplete","response":{"status":"incomplete","incomplete_details":{"reason":"max_output_tokens"}}}""")]
    [InlineData("anthropic_messages", """{"type":"content_block_start","index":0,"content_block":{"type":"tool_use","id":"one","name":"a","input":{}}}""", """{"type":"message_delta","delta":{"stop_reason":"max_tokens"}}""")]
    [InlineData("google_generate_content", """{"candidates":[{"content":{"parts":[{"functionCall":{"name":"a","args":{}}}]}}]}""", """{"candidates":[{"finishReason":"MAX_TOKENS"}]}""")]
    [InlineData("google_interactions", """{"event_type":"step.start","index":0,"step":{"type":"function_call","id":"one","name":"a","arguments":{}}}""", """{"event_type":"interaction.completed","interaction":{"status":"incomplete"}}""")]
    public async Task IncompleteOrDisconnectedStreamNeverYieldsToolCalls(string protocol, string body, string finish)
    {
        using var http = new HttpClient(new Handler($"data: {body}\n\ndata: {finish}\n\n", $"data: {body}\n\n"));
        using var client = Client(protocol, http);
        foreach (var attempt in Enumerable.Range(1, 2))
        {
            var stream = await StreamAsync(client);
            Assert.DoesNotContain(stream.SelectMany(u => u.Contents), c => c is FunctionCallContent);
            Assert.Equal(ChatFinishReason.Length, stream.Last().FinishReason);
        }
    }
}
