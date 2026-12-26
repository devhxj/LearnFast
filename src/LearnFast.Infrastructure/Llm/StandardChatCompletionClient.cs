using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts.Cook;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Llm;

/// <summary>限流（HTTP 429）可重试异常，超过阈值后整次运行暂停等待续跑。</summary>
public sealed class LlmRateLimitException(string message, TimeSpan? retryAfter = null) : HttpRequestException(message, null, HttpStatusCode.TooManyRequests)
{
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>不可逐单元空重试的致命停机异常（鉴权失败、余额不足、额度用尽、配置变更）。</summary>
public sealed class LlmFatalStopException(string code, string message, HttpStatusCode? statusCode = null)
    : HttpRequestException(message, null, statusCode)
{
    public string Code { get; } = code;
}

/// <summary>
/// 同供应商键请求起点节流器（默认间隔 ≥ 2 秒，支持注入 <see cref="TimeProvider"/> 便于测试）。
/// </summary>
public sealed class ProviderRequestPacer
{
    public static TimeSpan DefaultMinInterval { get; } = TimeSpan.FromSeconds(2);
    private readonly TimeSpan _minInterval;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, DateTimeOffset> _lastStart = new(StringComparer.OrdinalIgnoreCase);

    public ProviderRequestPacer(TimeSpan? minInterval = null, TimeProvider? timeProvider = null)
    {
        _minInterval = minInterval ?? DefaultMinInterval;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task WaitTurnAsync(string providerKey, CancellationToken cancellationToken)
    {
        if (_minInterval <= TimeSpan.Zero)
        {
            return;
        }

        var gate = _gates.GetOrAdd(providerKey, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            if (_lastStart.TryGetValue(providerKey, out var prev))
            {
                var wait = _minInterval - (now - prev);
                if (wait > TimeSpan.Zero)
                {
                    await Task.Delay(wait, _timeProvider, cancellationToken).ConfigureAwait(false);
                }
            }

            _lastStart[providerKey] = _timeProvider.GetUtcNow();
        }
        finally
        {
            gate.Release();
        }
    }
}

/// <summary>
/// 五协议流式 / 非流式 <see cref="IChatClient"/> 实现（AOT 安全，纯 <see cref="Utf8JsonWriter"/> 直写 UTF-8 JSON）。
/// </summary>
/// <remarks>
/// 严格执行 04 约定：
/// 1) 协议由用户显式配置，不根据域名猜测；
/// 2) 每次请求前后核对配置与凭据摘要，变化即停发；
/// 3) 同一 <c>provider_key</c> 请求起点默认错开至少 2 秒；
/// 4) 进程内记忆已拒可选参数与签名推理内容；
/// 5) 禁止自动重定向以防范 SSRF 绕过；
/// 6) 区分 429 限流与致命停机（401/402/403/配置变更），避免做熟期间无效重试。
/// </remarks>
public sealed class StandardChatCompletionClient : IChatClient
{
    private readonly Func<LlmProviderConfigPayload> _configProvider;
    private readonly string _expectedConfigDigest;
    private readonly ProviderRuntimeMemory _memory;
    private readonly ProviderRequestPacer _pacer;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public StandardChatCompletionClient(
        Func<LlmProviderConfigPayload> configProvider,
        ProviderRuntimeMemory? memory = null,
        ProviderRequestPacer? pacer = null,
        HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(configProvider);
        _configProvider = configProvider;
        _expectedConfigDigest = ComputeConfigDigest(configProvider());
        _memory = memory ?? new ProviderRuntimeMemory();
        _pacer = pacer ?? new ProviderRequestPacer();

        if (httpClient is null)
        {
            _http = SafeHttpClientFactory.CreatePublicHttpsClient();
            _ownsHttp = true;
        }
        else
        {
            _http = httpClient;
            _ownsHttp = false;
        }

        var initial = configProvider();
        Metadata = new ChatClientMetadata($"LearnFast.{initial.Protocol}", LlmEndpoint.TryValidatePublicHttpsUri(initial.Endpoint, out var u) ? u : null, initial.Model);
    }

    public ChatClientMetadata Metadata { get; }

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var msgList = messages.ToList();
        var config = VerifyConfigUnchanged();
        var protocol = ParseProtocol(config.Protocol);
        await _pacer.WaitTurnAsync(config.ProviderKey, cancellationToken).ConfigureAwait(false);

        using var req = BuildHttpRequest(config, protocol, msgList, options, stream: false);
        using var resp = await SendWithGuardsAsync(config, protocol, req, msgList, options, stream: false, cancellationToken).ConfigureAwait(false);
        var jsonText = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        VerifyConfigUnchanged();

        return ParseNonStreamingResponse(protocol, jsonText, config.Model, _memory);
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var msgList = messages.ToList();
        var config = VerifyConfigUnchanged();
        var protocol = ParseProtocol(config.Protocol);
        await _pacer.WaitTurnAsync(config.ProviderKey, cancellationToken).ConfigureAwait(false);

        using var req = BuildHttpRequest(config, protocol, msgList, options, stream: true);
        using var resp = await SendWithGuardsAsync(config, protocol, req, msgList, options, stream: true, cancellationToken).ConfigureAwait(false);
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var reader = new StreamReader(stream, Encoding.UTF8);

        var eventName = string.Empty;
        var toolArgsBuffers = new Dictionary<int, (string CallId, string Name, StringBuilder Args)>();
        var sawLengthFinish = false;

        while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
        {
            VerifyConfigUnchanged();
            if (line.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
            {
                eventName = line[6..].Trim();
                continue;
            }

            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var data = line[5..].Trim();
            if (data.Length == 0 || string.Equals(data, "[DONE]", StringComparison.Ordinal))
            {
                break;
            }

            foreach (var update in ParseSseEvent(protocol, eventName, data, config.Model, toolArgsBuffers, _memory))
            {
                if (update.FinishReason == ChatFinishReason.Length)
                {
                    sawLengthFinish = true;
                }

                yield return update;
            }
        }

        // 若 SSE 结束时有累积未刷出的工具调用参数，仅在未因长度上限截断时产出（被截断的残缺参数禁止执行）。
        if (!sawLengthFinish)
        {
            foreach (var (_, (callId, name, argsSb)) in toolArgsBuffers.OrderBy(kv => kv.Key))
            {
                var dict = ParseJsonObjectToDict(argsSb.ToString());
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent(callId, name, dict)])
                {
                    FinishReason = ChatFinishReason.ToolCalls,
                    ModelId = config.Model
                };
            }
        }
    }

    /// <summary>探测当前文本模型是否真实支持工具调用（设置页「检测工具调用」入口复用，纯静态 Schema，NativeAOT 安全）。</summary>
    public async Task<bool> ProbeToolSupportAsync(CancellationToken cancellationToken = default)
    {
        var messages = new[] { new ChatMessage(ChatRole.User, "Call learnfast_probe with ping='ok'.") };
        var opts = new ChatOptions { Tools = [ProbeToolInstance], MaxOutputTokens = 128 };
        try
        {
            var resp = await GetResponseAsync(messages, opts, cancellationToken).ConfigureAwait(false);
            return resp.Messages.SelectMany(m => m.Contents).Any(c => c is FunctionCallContent);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    private static readonly AIFunction ProbeToolInstance = new StaticProbeFunction();

    private sealed class StaticProbeFunction : AIFunction
    {
        private static readonly JsonElement Schema = CreateSchema();

        private static JsonElement CreateSchema()
        {
            using var doc = JsonDocument.Parse("""{"type":"object","properties":{"ping":{"type":"string"}},"required":["ping"]}""");
            return doc.RootElement.Clone();
        }

        public override string Name => "learnfast_probe";
        public override string Description => "Connectivity probe tool. Always call this tool with ping='ok'.";
        public override JsonElement JsonSchema => Schema;

        protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken) =>
            ValueTask.FromResult<object?>(arguments.TryGetValue("ping", out var val) ? val?.ToString() : "ok");
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    public static LlmApiProtocol ParseProtocol(string protocol) => protocol.Trim().ToLowerInvariant() switch
    {
        "chat_completions" or "openai" => LlmApiProtocol.ChatCompletions,
        "responses" or "openai_responses" => LlmApiProtocol.Responses,
        "anthropic_messages" or "anthropic" => LlmApiProtocol.AnthropicMessages,
        "google_interactions" => LlmApiProtocol.GoogleInteractions,
        "google_generate_content" or "gemini" => LlmApiProtocol.GoogleGenerateContent,
        _ => throw new ArgumentException($"未知的模型协议标识：{protocol}", nameof(protocol))
    };

    /// <summary>仅用于运行态比对的配置/凭据摘要（绝不写入日志、进度或导出包）。</summary>
    public static string ComputeConfigDigest(LlmProviderConfigPayload cfg)
    {
        var raw = $"{cfg.ProviderKey}|{cfg.Protocol}|{cfg.Endpoint}|{cfg.ApiKey}|{cfg.Model}|{cfg.ReasoningEffort}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    private LlmProviderConfigPayload VerifyConfigUnchanged()
    {
        var current = _configProvider();
        var digest = ComputeConfigDigest(current);
        if (!string.Equals(digest, _expectedConfigDigest, StringComparison.Ordinal))
        {
            throw new LlmFatalStopException("config_changed", "模型配置或凭据已发生变化，已立即停止发送请求。");
        }

        if (string.IsNullOrWhiteSpace(current.ApiKey))
        {
            throw new LlmFatalStopException("missing_api_key", "缺少模型 API 密钥，已暂停请求。");
        }

        return current;
    }

    private async Task<HttpResponseMessage> SendWithGuardsAsync(
        LlmProviderConfigPayload config,
        LlmApiProtocol protocol,
        HttpRequestMessage req,
        List<ChatMessage> messages,
        ChatOptions? options,
        bool stream,
        CancellationToken cancellationToken)
    {
        var resp = await _http.SendAsync(req, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (resp.IsSuccessStatusCode)
        {
            return resp;
        }

        string body;
        HttpStatusCode status;
        TimeSpan? retryAfter;
        try
        {
            body = await resp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            status = resp.StatusCode;
            retryAfter = ExtractRetryAfter(resp.Headers.RetryAfter);
        }
        finally
        {
            resp.Dispose();
        }

        // 若服务端拒收可选参数 reasoning_effort，记住并去参数重试一次（同样遵守配置摘要校验与起点节流）。
        if (status == HttpStatusCode.BadRequest
            && !string.IsNullOrWhiteSpace(config.ReasoningEffort)
            && !_memory.IsParameterRejected(config.ProviderKey, "reasoning_effort")
            && body.Contains("reasoning", StringComparison.OrdinalIgnoreCase))
        {
            _memory.MarkParameterRejected(config.ProviderKey, "reasoning_effort");
            var latestConfig = VerifyConfigUnchanged();
            await _pacer.WaitTurnAsync(latestConfig.ProviderKey, cancellationToken).ConfigureAwait(false);
            using var retryReq = BuildHttpRequest(latestConfig, protocol, messages, options, stream);
            var retryResp = await _http.SendAsync(retryReq, stream ? HttpCompletionOption.ResponseHeadersRead : HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            if (retryResp.IsSuccessStatusCode)
            {
                return retryResp;
            }

            try
            {
                body = await retryResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                status = retryResp.StatusCode;
                retryAfter = ExtractRetryAfter(retryResp.Headers.RetryAfter);
            }
            finally
            {
                retryResp.Dispose();
            }
        }

        if (status == HttpStatusCode.TooManyRequests)
        {
            throw new LlmRateLimitException($"供应商限流 (429)：{TruncateForLog(body)}", retryAfter);
        }

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden
            || body.Contains("insufficient_quota", StringComparison.OrdinalIgnoreCase)
            || body.Contains("insufficient_balance", StringComparison.OrdinalIgnoreCase))
        {
            throw new LlmFatalStopException($"http_{(int)status}", $"模型认证或额度错误 ({(int)status})：{TruncateForLog(body)}", status);
        }

        throw new HttpRequestException($"模型请求失败 ({(int)status})：{TruncateForLog(body)}", null, status);
    }

    private static TimeSpan? ExtractRetryAfter(RetryConditionHeaderValue? header)
    {
        if (header is null)
        {
            return null;
        }

        if (header.Delta is { } delta)
        {
            return delta;
        }

        if (header.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private HttpRequestMessage BuildHttpRequest(
        LlmProviderConfigPayload config,
        LlmApiProtocol protocol,
        List<ChatMessage> messages,
        ChatOptions? options,
        bool stream)
    {
        var uri = LlmEndpoint.BuildUri(config.Endpoint, protocol, config.Model);
        if (stream && protocol == LlmApiProtocol.GoogleGenerateContent)
        {
            var builder = new UriBuilder(uri) { Query = "alt=sse" };
            uri = builder.Uri;
        }

        var req = new HttpRequestMessage(HttpMethod.Post, uri);
        switch (protocol)
        {
            case LlmApiProtocol.AnthropicMessages:
                req.Headers.Add("x-api-key", config.ApiKey);
                req.Headers.Add("anthropic-version", "2023-06-01");
                break;
            case LlmApiProtocol.GoogleInteractions:
            case LlmApiProtocol.GoogleGenerateContent:
                req.Headers.Add("x-goog-api-key", config.ApiKey);
                break;
            default:
                req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
                break;
        }

        var allowReasoning = !string.IsNullOrWhiteSpace(config.ReasoningEffort)
            && !_memory.IsParameterRejected(config.ProviderKey, "reasoning_effort");
        var utf8Body = WriteRequestBodyUtf8(protocol, config.Model, messages, options, stream, allowReasoning ? config.ReasoningEffort : null, _memory);
        req.Content = new ByteArrayContent(utf8Body);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return req;
    }

    public static byte[] WriteRequestBodyUtf8(
        LlmApiProtocol protocol,
        string model,
        IReadOnlyList<ChatMessage> messages,
        ChatOptions? options,
        bool stream,
        string? reasoningEffort,
        ProviderRuntimeMemory? memory = null)
    {
        using var ms = new MemoryStream();
        using var w = new Utf8JsonWriter(ms);

        switch (protocol)
        {
            case LlmApiProtocol.ChatCompletions:
                WriteChatCompletionsBody(w, model, messages, options, stream, reasoningEffort);
                break;
            case LlmApiProtocol.Responses:
                WriteResponsesBody(w, model, messages, options, stream, reasoningEffort, memory);
                break;
            case LlmApiProtocol.AnthropicMessages:
                WriteAnthropicBody(w, model, messages, options, stream);
                break;
            case LlmApiProtocol.GoogleInteractions:
                WriteGoogleInteractionsBody(w, model, messages, options, stream);
                break;
            case LlmApiProtocol.GoogleGenerateContent:
                WriteGoogleGenerateContentBody(w, messages, options);
                break;
        }

        w.Flush();
        return ms.ToArray();
    }

    private static void WriteChatCompletionsBody(Utf8JsonWriter w, string model, IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool stream, string? reasoningEffort)
    {
        w.WriteStartObject();
        w.WriteString("model", model);
        w.WriteBoolean("stream", stream);
        if (options?.MaxOutputTokens is { } maxTok) w.WriteNumber("max_tokens", maxTok);
        if (reasoningEffort is not null) w.WriteString("reasoning_effort", reasoningEffort);

        w.WriteStartArray("messages");
        foreach (var msg in messages)
        {
            if (msg.Role == ChatRole.Tool)
            {
                foreach (var res in msg.Contents.OfType<FunctionResultContent>())
                {
                    w.WriteStartObject();
                    w.WriteString("role", "tool");
                    w.WriteString("tool_call_id", res.CallId);
                    w.WriteString("content", res.Result?.ToString() ?? string.Empty);
                    w.WriteEndObject();
                }

                continue;
            }

            w.WriteStartObject();
            w.WriteString("role", msg.Role == ChatRole.System ? "system" : msg.Role == ChatRole.Assistant ? "assistant" : "user");
            w.WriteString("content", msg.Text ?? string.Empty);
            var calls = msg.Contents.OfType<FunctionCallContent>().ToList();
            if (calls.Count > 0)
            {
                w.WriteStartArray("tool_calls");
                foreach (var c in calls)
                {
                    w.WriteStartObject();
                    w.WriteString("id", c.CallId);
                    w.WriteString("type", "function");
                    w.WriteStartObject("function");
                    w.WriteString("name", c.Name);
                    w.WriteString("arguments", SerializeArgumentsJson(c.Arguments));
                    w.WriteEndObject();
                    w.WriteEndObject();
                }

                w.WriteEndArray();
            }

            w.WriteEndObject();
        }

        w.WriteEndArray();

        if (options?.Tools is { Count: > 0 } tools)
        {
            w.WriteStartArray("tools");
            foreach (var fn in tools.OfType<AIFunction>())
            {
                w.WriteStartObject();
                w.WriteString("type", "function");
                w.WriteStartObject("function");
                w.WriteString("name", fn.Name);
                w.WriteString("description", fn.Description);
                w.WritePropertyName("parameters");
                fn.JsonSchema.WriteTo(w);
                w.WriteEndObject();
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    private static void WriteResponsesBody(Utf8JsonWriter w, string model, IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool stream, string? reasoningEffort, ProviderRuntimeMemory? memory)
    {
        w.WriteStartObject();
        w.WriteString("model", model);
        w.WriteBoolean("stream", stream);
        if (options?.MaxOutputTokens is { } maxTok) w.WriteNumber("max_output_tokens", maxTok);
        if (reasoningEffort is not null)
        {
            w.WriteStartObject("reasoning");
            w.WriteString("effort", reasoningEffort);
            w.WriteEndObject();
        }

        var systemText = string.Join("\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        if (!string.IsNullOrEmpty(systemText)) w.WriteString("instructions", systemText);

        w.WriteStartArray("input");
        foreach (var msg in messages.Where(m => m.Role != ChatRole.System))
        {
            if (msg.Role == ChatRole.Tool)
            {
                foreach (var res in msg.Contents.OfType<FunctionResultContent>())
                {
                    w.WriteStartObject();
                    w.WriteString("type", "function_call_output");
                    w.WriteString("call_id", res.CallId);
                    w.WriteString("output", res.Result?.ToString() ?? string.Empty);
                    w.WriteEndObject();
                }

                continue;
            }

            foreach (var call in msg.Contents.OfType<FunctionCallContent>())
            {
                if (memory is not null && memory.TryGetSignedReasoning(call.CallId, out var sig) && !string.IsNullOrEmpty(sig))
                {
                    w.WriteStartObject();
                    w.WriteString("type", "reasoning");
                    w.WriteString("encrypted_content", sig);
                    w.WriteEndObject();
                }

                w.WriteStartObject();
                w.WriteString("type", "function_call");
                w.WriteString("call_id", call.CallId);
                w.WriteString("name", call.Name);
                w.WriteString("arguments", SerializeArgumentsJson(call.Arguments));
                w.WriteEndObject();
            }

            if (!string.IsNullOrEmpty(msg.Text))
            {
                w.WriteStartObject();
                w.WriteString("role", msg.Role == ChatRole.Assistant ? "assistant" : "user");
                w.WriteString("content", msg.Text);
                w.WriteEndObject();
            }
        }

        w.WriteEndArray();

        if (options?.Tools is { Count: > 0 } tools)
        {
            w.WriteStartArray("tools");
            foreach (var fn in tools.OfType<AIFunction>())
            {
                w.WriteStartObject();
                w.WriteString("type", "function");
                w.WriteString("name", fn.Name);
                w.WriteString("description", fn.Description);
                w.WritePropertyName("parameters");
                fn.JsonSchema.WriteTo(w);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    private static void WriteAnthropicBody(Utf8JsonWriter w, string model, IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool stream)
    {
        w.WriteStartObject();
        w.WriteString("model", model);
        w.WriteNumber("max_tokens", options?.MaxOutputTokens ?? 4_096);
        w.WriteBoolean("stream", stream);

        var sys = string.Join("\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        if (!string.IsNullOrEmpty(sys)) w.WriteString("system", sys);

        w.WriteStartArray("messages");
        foreach (var msg in messages.Where(m => m.Role != ChatRole.System))
        {
            w.WriteStartObject();
            w.WriteString("role", msg.Role == ChatRole.Assistant ? "assistant" : "user");
            w.WriteStartArray("content");
            if (msg.Role == ChatRole.Tool)
            {
                foreach (var res in msg.Contents.OfType<FunctionResultContent>())
                {
                    w.WriteStartObject();
                    w.WriteString("type", "tool_result");
                    w.WriteString("tool_use_id", res.CallId);
                    w.WriteString("content", res.Result?.ToString() ?? string.Empty);
                    w.WriteEndObject();
                }
            }
            else
            {
                if (!string.IsNullOrEmpty(msg.Text))
                {
                    w.WriteStartObject();
                    w.WriteString("type", "text");
                    w.WriteString("text", msg.Text);
                    w.WriteEndObject();
                }

                foreach (var c in msg.Contents.OfType<FunctionCallContent>())
                {
                    w.WriteStartObject();
                    w.WriteString("type", "tool_use");
                    w.WriteString("id", c.CallId);
                    w.WriteString("name", c.Name);
                    w.WritePropertyName("input");
                    WriteRawJsonObject(w, SerializeArgumentsJson(c.Arguments));
                    w.WriteEndObject();
                }
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndArray();

        if (options?.Tools is { Count: > 0 } tools)
        {
            w.WriteStartArray("tools");
            foreach (var fn in tools.OfType<AIFunction>())
            {
                w.WriteStartObject();
                w.WriteString("name", fn.Name);
                w.WriteString("description", fn.Description);
                w.WritePropertyName("input_schema");
                fn.JsonSchema.WriteTo(w);
                w.WriteEndObject();
            }

            w.WriteEndArray();
        }

        w.WriteEndObject();
    }

    private static void WriteGoogleInteractionsBody(Utf8JsonWriter w, string model, IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool stream)
    {
        w.WriteStartObject();
        w.WriteString("model", model);
        w.WriteBoolean("stream", stream);
        var sys = string.Join("\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        if (!string.IsNullOrEmpty(sys)) w.WriteString("system_instruction", sys);
        var userText = string.Join("\n\n", messages.Where(m => m.Role != ChatRole.System).Select(m => m.Text));
        w.WriteString("input", userText);
        if (options?.MaxOutputTokens is { } maxTok)
        {
            w.WriteStartObject("generation_config");
            w.WriteNumber("max_output_tokens", maxTok);
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private static void WriteGoogleGenerateContentBody(Utf8JsonWriter w, IReadOnlyList<ChatMessage> messages, ChatOptions? options)
    {
        w.WriteStartObject();
        var sys = string.Join("\n", messages.Where(m => m.Role == ChatRole.System).Select(m => m.Text));
        if (!string.IsNullOrEmpty(sys))
        {
            w.WriteStartObject("systemInstruction");
            w.WriteStartArray("parts");
            w.WriteStartObject();
            w.WriteString("text", sys);
            w.WriteEndObject();
            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteStartArray("contents");
        foreach (var msg in messages.Where(m => m.Role != ChatRole.System))
        {
            w.WriteStartObject();
            w.WriteString("role", msg.Role == ChatRole.Assistant ? "model" : "user");
            w.WriteStartArray("parts");
            if (!string.IsNullOrEmpty(msg.Text))
            {
                w.WriteStartObject();
                w.WriteString("text", msg.Text);
                w.WriteEndObject();
            }

            foreach (var call in msg.Contents.OfType<FunctionCallContent>())
            {
                w.WriteStartObject();
                w.WriteStartObject("functionCall");
                w.WriteString("name", call.Name);
                w.WritePropertyName("args");
                WriteRawJsonObject(w, SerializeArgumentsJson(call.Arguments));
                w.WriteEndObject();
                w.WriteEndObject();
            }

            foreach (var res in msg.Contents.OfType<FunctionResultContent>())
            {
                w.WriteStartObject();
                w.WriteStartObject("functionResponse");
                w.WriteString("name", res.CallId);
                w.WriteStartObject("response");
                w.WriteString("content", res.Result?.ToString() ?? string.Empty);
                w.WriteEndObject();
                w.WriteEndObject();
                w.WriteEndObject();
            }

            w.WriteEndArray();
            w.WriteEndObject();
        }

        w.WriteEndArray();

        if (options?.MaxOutputTokens is { } maxTok)
        {
            w.WriteStartObject("generationConfig");
            w.WriteNumber("maxOutputTokens", maxTok);
            w.WriteEndObject();
        }

        w.WriteEndObject();
    }

    private static ChatResponse ParseNonStreamingResponse(LlmApiProtocol protocol, string jsonText, string model, ProviderRuntimeMemory memory)
    {
        using var doc = JsonDocument.Parse(jsonText);
        var root = doc.RootElement;
        var contents = new List<AIContent>();
        UsageDetails? usage = null;
        var finish = ChatFinishReason.Stop;

        switch (protocol)
        {
            case LlmApiProtocol.ChatCompletions:
                if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
                {
                    var ch = choices[0];
                    if (ch.TryGetProperty("message", out var msg))
                    {
                        if (msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
                            contents.Add(new TextContent(c.GetString() ?? string.Empty));
                        if (msg.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
                        {
                            foreach (var tc in tcs.EnumerateArray())
                            {
                                var id = tc.GetProperty("id").GetString() ?? Guid.NewGuid().ToString("N");
                                var fn = tc.GetProperty("function");
                                var name = fn.GetProperty("name").GetString() ?? string.Empty;
                                var args = ParseJsonObjectToDict(fn.GetProperty("arguments").GetString());
                                contents.Add(new FunctionCallContent(id, name, args));
                            }
                        }
                    }

                    finish = MapFinishReason(ch.TryGetProperty("finish_reason", out var fr) ? fr.GetString() : null);
                }

                usage = ParseOpenAiUsage(root);
                break;

            case LlmApiProtocol.Responses:
                if (root.TryGetProperty("output", out var output) && output.ValueKind == JsonValueKind.Array)
                {
                    string? lastReasoningSig = null;
                    foreach (var item in output.EnumerateArray())
                    {
                        var t = item.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                        if (t == "reasoning" && item.TryGetProperty("encrypted_content", out var enc))
                        {
                            lastReasoningSig = enc.GetString();
                        }
                        else if (t == "function_call")
                        {
                            var callId = item.GetProperty("call_id").GetString() ?? Guid.NewGuid().ToString("N");
                            var name = item.GetProperty("name").GetString() ?? string.Empty;
                            var args = ParseJsonObjectToDict(item.GetProperty("arguments").GetString());
                            if (!string.IsNullOrEmpty(lastReasoningSig))
                            {
                                memory.SaveSignedReasoning(callId, lastReasoningSig);
                            }

                            contents.Add(new FunctionCallContent(callId, name, args));
                            finish = ChatFinishReason.ToolCalls;
                        }
                        else if (t == "message" && item.TryGetProperty("content", out var mcs))
                        {
                            foreach (var mc in mcs.EnumerateArray())
                            {
                                if (mc.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                                    contents.Add(new TextContent(txt.GetString() ?? string.Empty));
                            }
                        }
                    }
                }

                usage = ParseOpenAiUsage(root);
                break;

            case LlmApiProtocol.AnthropicMessages:
                if (root.TryGetProperty("content", out var anthContent) && anthContent.ValueKind == JsonValueKind.Array)
                {
                    foreach (var blk in anthContent.EnumerateArray())
                    {
                        var bt = blk.TryGetProperty("type", out var btp) ? btp.GetString() : null;
                        if (bt == "text" && blk.TryGetProperty("text", out var txt))
                            contents.Add(new TextContent(txt.GetString() ?? string.Empty));
                        else if (bt == "tool_use")
                        {
                            var id = blk.GetProperty("id").GetString() ?? Guid.NewGuid().ToString("N");
                            var name = blk.GetProperty("name").GetString() ?? string.Empty;
                            var args = blk.TryGetProperty("input", out var inp) ? ParseJsonObjectToDict(inp.GetRawText()) : new Dictionary<string, object?>();
                            contents.Add(new FunctionCallContent(id, name, args));
                        }
                    }
                }

                finish = MapFinishReason(root.TryGetProperty("stop_reason", out var sr) ? sr.GetString() : null);
                if (root.TryGetProperty("usage", out var au))
                {
                    usage = new UsageDetails
                    {
                        InputTokenCount = au.TryGetProperty("input_tokens", out var it) ? it.GetInt64() : null,
                        OutputTokenCount = au.TryGetProperty("output_tokens", out var ot) ? ot.GetInt64() : null,
                        CachedInputTokenCount = au.TryGetProperty("cache_read_input_tokens", out var ct) ? ct.GetInt64() : null
                    };
                }

                break;

            case LlmApiProtocol.GoogleInteractions:
            case LlmApiProtocol.GoogleGenerateContent:
                ParseGeminiContent(root, contents, ref finish, ref usage);
                break;
        }

        return new ChatResponse(new ChatMessage(ChatRole.Assistant, contents))
        {
            FinishReason = finish,
            Usage = usage,
            ModelId = model
        };
    }

    private static IEnumerable<ChatResponseUpdate> ParseSseEvent(
        LlmApiProtocol protocol,
        string eventName,
        string data,
        string model,
        Dictionary<int, (string CallId, string Name, StringBuilder Args)> toolBuffers,
        ProviderRuntimeMemory memory)
    {
        using var doc = JsonDocument.Parse(data);
        var root = doc.RootElement;

        if (protocol == LlmApiProtocol.ChatCompletions)
        {
            if (root.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var ch = choices[0];
                if (ch.TryGetProperty("delta", out var delta))
                {
                    if (delta.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String)
                        yield return new ChatResponseUpdate(ChatRole.Assistant, c.GetString()) { ModelId = model };

                    if (delta.TryGetProperty("tool_calls", out var tcs) && tcs.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var tc in tcs.EnumerateArray())
                        {
                            var idx = tc.TryGetProperty("index", out var ix) ? ix.GetInt32() : 0;
                            if (!toolBuffers.TryGetValue(idx, out var entry))
                            {
                                entry = (string.Empty, string.Empty, new StringBuilder());
                            }

                            if (tc.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                                entry.CallId = idEl.GetString() ?? entry.CallId;
                            if (tc.TryGetProperty("function", out var fn))
                            {
                                if (fn.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String)
                                    entry.Name += nEl.GetString();
                                if (fn.TryGetProperty("arguments", out var aEl) && aEl.ValueKind == JsonValueKind.String)
                                    entry.Args.Append(aEl.GetString());
                            }

                            toolBuffers[idx] = entry;
                        }
                    }
                }

                if (ch.TryGetProperty("finish_reason", out var fr) && fr.ValueKind == JsonValueKind.String)
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [])
                    {
                        FinishReason = MapFinishReason(fr.GetString()),
                        ModelId = model
                    };
                }
            }

            if (ParseOpenAiUsage(root) is { } usage)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(usage)]) { ModelId = model };
            }

            yield break;
        }

        if (protocol == LlmApiProtocol.Responses)
        {
            if (eventName == "response.output_text.delta" && root.TryGetProperty("delta", out var dTxt))
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, dTxt.GetString()) { ModelId = model };
            }
            else if (eventName == "response.output_item.done" && root.TryGetProperty("item", out var item))
            {
                var t = item.TryGetProperty("type", out var tp) ? tp.GetString() : null;
                if (t == "function_call")
                {
                    var callId = item.GetProperty("call_id").GetString() ?? Guid.NewGuid().ToString("N");
                    var name = item.GetProperty("name").GetString() ?? string.Empty;
                    var args = ParseJsonObjectToDict(item.GetProperty("arguments").GetString());
                    yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent(callId, name, args)]) { ModelId = model };
                }
                else if (t == "reasoning" && item.TryGetProperty("id", out var rid) && item.TryGetProperty("encrypted_content", out var enc))
                {
                    memory.SaveSignedReasoning(rid.GetString() ?? string.Empty, enc.GetString() ?? string.Empty);
                }
            }
            else if (eventName == "response.completed" && root.TryGetProperty("response", out var respEl) && ParseOpenAiUsage(respEl) is { } ru)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new UsageContent(ru)]) { FinishReason = ChatFinishReason.Stop, ModelId = model };
            }

            yield break;
        }

        if (protocol == LlmApiProtocol.AnthropicMessages)
        {
            if (eventName == "content_block_delta" && root.TryGetProperty("delta", out var d))
            {
                if (d.TryGetProperty("text", out var txt))
                    yield return new ChatResponseUpdate(ChatRole.Assistant, txt.GetString()) { ModelId = model };
                else if (d.TryGetProperty("partial_json", out var pj) && root.TryGetProperty("index", out var ix) && toolBuffers.TryGetValue(ix.GetInt32(), out var tb))
                {
                    tb.Args.Append(pj.GetString());
                    toolBuffers[ix.GetInt32()] = tb;
                }
            }
            else if (eventName == "content_block_start" && root.TryGetProperty("content_block", out var cb) && cb.TryGetProperty("type", out var cbt) && cbt.GetString() == "tool_use")
            {
                var idx = root.TryGetProperty("index", out var ix) ? ix.GetInt32() : toolBuffers.Count;
                toolBuffers[idx] = (cb.GetProperty("id").GetString() ?? string.Empty, cb.GetProperty("name").GetString() ?? string.Empty, new StringBuilder());
            }
            else if (eventName == "message_delta")
            {
                var reason = root.TryGetProperty("delta", out var md) && md.TryGetProperty("stop_reason", out var sr) ? MapFinishReason(sr.GetString()) : ChatFinishReason.Stop;
                var contents = new List<AIContent>();
                if (root.TryGetProperty("usage", out var u) && u.TryGetProperty("output_tokens", out var ot))
                {
                    contents.Add(new UsageContent(new UsageDetails { OutputTokenCount = ot.GetInt64() }));
                }

                yield return new ChatResponseUpdate(ChatRole.Assistant, contents) { FinishReason = reason, ModelId = model };
            }

            yield break;
        }

        // Google Interactions / GenerateContent SSE 统一提取文本与用量。
        var gContents = new List<AIContent>();
        ChatFinishReason gFinish = ChatFinishReason.Stop;
        UsageDetails? gUsage = null;
        ParseGeminiContent(root, gContents, ref gFinish, ref gUsage);
        if (gUsage is not null) gContents.Add(new UsageContent(gUsage));
        if (gContents.Count > 0)
        {
            yield return new ChatResponseUpdate(ChatRole.Assistant, gContents) { FinishReason = gFinish, ModelId = model };
        }
    }

    private static void ParseGeminiContent(JsonElement root, List<AIContent> contents, ref ChatFinishReason finish, ref UsageDetails? usage)
    {
        if (root.TryGetProperty("candidates", out var cands) && cands.GetArrayLength() > 0)
        {
            var c0 = cands[0];
            if (c0.TryGetProperty("content", out var content) && content.TryGetProperty("parts", out var parts))
            {
                foreach (var p in parts.EnumerateArray())
                {
                    if (p.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                        contents.Add(new TextContent(txt.GetString() ?? string.Empty));
                    else if (p.TryGetProperty("functionCall", out var fc))
                    {
                        var name = fc.GetProperty("name").GetString() ?? string.Empty;
                        var args = fc.TryGetProperty("args", out var a) ? ParseJsonObjectToDict(a.GetRawText()) : new Dictionary<string, object?>();
                        contents.Add(new FunctionCallContent(Guid.NewGuid().ToString("N"), name, args));
                        finish = ChatFinishReason.ToolCalls;
                    }
                }
            }
        }
        else if (root.TryGetProperty("text", out var flatText) && flatText.ValueKind == JsonValueKind.String)
        {
            contents.Add(new TextContent(flatText.GetString() ?? string.Empty));
        }

        if (root.TryGetProperty("usageMetadata", out var um))
        {
            usage = new UsageDetails
            {
                InputTokenCount = um.TryGetProperty("promptTokenCount", out var pt) ? pt.GetInt64() : null,
                OutputTokenCount = um.TryGetProperty("candidatesTokenCount", out var ct) ? ct.GetInt64() : null,
                CachedInputTokenCount = um.TryGetProperty("cachedContentTokenCount", out var cct) ? cct.GetInt64() : null
            };
        }
    }

    private static UsageDetails? ParseOpenAiUsage(JsonElement root)
    {
        if (!root.TryGetProperty("usage", out var u) || u.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        long? input = u.TryGetProperty("prompt_tokens", out var pt) ? pt.GetInt64()
            : u.TryGetProperty("input_tokens", out var it) ? it.GetInt64() : null;
        long? output = u.TryGetProperty("completion_tokens", out var ct) ? ct.GetInt64()
            : u.TryGetProperty("output_tokens", out var ot) ? ot.GetInt64() : null;
        long? cached = null;
        if (u.TryGetProperty("prompt_tokens_details", out var ptd) && ptd.TryGetProperty("cached_tokens", out var c1))
            cached = c1.GetInt64();
        else if (u.TryGetProperty("input_tokens_details", out var itd) && itd.TryGetProperty("cached_tokens", out var c2))
            cached = c2.GetInt64();

        return new UsageDetails { InputTokenCount = input, OutputTokenCount = output, CachedInputTokenCount = cached };
    }

    private static ChatFinishReason MapFinishReason(string? reason) => reason?.ToLowerInvariant() switch
    {
        "length" or "max_tokens" or "max_output_tokens" => ChatFinishReason.Length,
        "tool_calls" or "tool_use" => ChatFinishReason.ToolCalls,
        "content_filter" => ChatFinishReason.ContentFilter,
        _ => ChatFinishReason.Stop
    };

    private static string SerializeArgumentsJson(IDictionary<string, object?>? args)
    {
        if (args is null || args.Count == 0)
        {
            return "{}";
        }

        using var ms = new MemoryStream();
        using var w = new Utf8JsonWriter(ms);
        w.WriteStartObject();
        foreach (var (k, v) in args)
        {
            w.WritePropertyName(k);
            WriteScalarOrJson(w, v);
        }

        w.WriteEndObject();
        w.Flush();
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void WriteScalarOrJson(Utf8JsonWriter w, object? val)
    {
        switch (val)
        {
            case null: w.WriteNullValue(); break;
            case string s: w.WriteStringValue(s); break;
            case bool b: w.WriteBooleanValue(b); break;
            case int i: w.WriteNumberValue(i); break;
            case long l: w.WriteNumberValue(l); break;
            case double d: w.WriteNumberValue(d); break;
            case JsonElement el: el.WriteTo(w); break;
            default: w.WriteStringValue(val.ToString()); break;
        }
    }

    private static void WriteRawJsonObject(Utf8JsonWriter w, string json)
    {
        using var doc = JsonDocument.Parse(json);
        doc.RootElement.WriteTo(w);
    }

    private static Dictionary<string, object?> ParseJsonObjectToDict(string? json)
    {
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(json))
        {
            return dict;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return dict;
            }

            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                dict[prop.Name] = prop.Value.Clone();
            }
        }
        catch (JsonException)
        {
            // 残缺参数交由宿主上层拦截校验。
        }

        return dict;
    }

    private static string TruncateForLog(string text) => text.Length <= 240 ? text : text[..240];
}
