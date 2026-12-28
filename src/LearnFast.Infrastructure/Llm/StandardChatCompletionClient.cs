using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts.Cook;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Llm;

/// <summary>限流（HTTP 429）可重试异常，超过阈值后整次运行暂停等待续跑。</summary>
public sealed class LlmRateLimitException(string message, TimeSpan? retryAfter = null)
    : HttpRequestException(message, null, HttpStatusCode.TooManyRequests), IModelRequestFailure
{
    public bool IsRateLimit => true;
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>不可逐单元空重试的致命停机异常（鉴权失败、余额不足、额度用尽、配置变更）。</summary>
public sealed class LlmFatalStopException(string code, string message, HttpStatusCode? statusCode = null)
    : HttpRequestException(message, null, statusCode), IModelRequestFailure
{
    public bool IsRateLimit => false;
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
/// 6) 区分 429 限流与致命停机（401/402/403/配置变更），避免生成课程期间无效重试。
/// </remarks>
public sealed partial class StandardChatCompletionClient : IChatClient
{
    private readonly Func<LlmProviderConfigPayload> _configProvider;
    private readonly string _expectedConfigDigest;
    private readonly LlmProviderConfigPayload _expectedConfig;
    private readonly ProviderRuntimeMemory _memory;
    // 回传签名只属于本客户端的一段会话。不同服务或并行任务可产生相同调用编号，不能共用该映射。
    private readonly ProviderRuntimeMemory _reasoning = new();
    private readonly ProviderRequestPacer _pacer;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public StandardChatCompletionClient(
        Func<LlmProviderConfigPayload> configProvider,
        ProviderRuntimeMemory? memory = null,
        ProviderRequestPacer? pacer = null,
        HttpClient? httpClient = null,
        LlmProviderConfigPayload? expectedConfig = null)
    {
        ArgumentNullException.ThrowIfNull(configProvider);
        _configProvider = configProvider;
        _expectedConfig = expectedConfig ?? configProvider();
        _expectedConfigDigest = ComputeConfigDigest(_expectedConfig);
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

        var initial = _expectedConfig;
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

        return ParseNonStreamingResponse(protocol, jsonText, config.Model, _reasoning);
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
        var decoder = new ResponseDecoder(protocol, config.Model, _reasoning);
        await foreach (var item in SseParser.Create(stream).EnumerateAsync(cancellationToken).ConfigureAwait(false))
        {
            VerifyConfigUnchanged();
            if (string.IsNullOrWhiteSpace(item.Data)) continue;
            if (item.Data.Trim() == "[DONE]") break;
            if (decoder.AcceptEvent(item.EventType, item.Data) is { } update)
                yield return update;
        }
        VerifyConfigUnchanged();
        yield return decoder.FinishStream();
    }

    /// <summary>探测当前文本模型是否真实支持工具调用（设置页「检测工具调用」入口复用，纯静态 Schema，NativeAOT 安全）。</summary>
    public async Task<bool> ProbeToolSupportAsync(CancellationToken cancellationToken = default)
    {
        var messages = new[] { new ChatMessage(ChatRole.User, "Call learnfast_probe with ping='ok'.") };
        var opts = new ChatOptions { Tools = [ProbeToolInstance], MaxOutputTokens = 128 };
        try
        {
            var resp = await GetResponseAsync(messages, opts, cancellationToken).ConfigureAwait(false);
            var calls = resp.Messages.SelectMany(m => m.Contents).OfType<FunctionCallContent>().ToArray();
            return resp.FinishReason == ChatFinishReason.ToolCalls && calls is [var call] &&
                call.Name == ProbeToolInstance.Name && call.Arguments is { Count: 1 } args &&
                args.TryGetValue("ping", out var value) && value is JsonElement { ValueKind: JsonValueKind.String } ping &&
                ping.GetString() == "ok";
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
        var bytes = JsonSerializer.SerializeToUtf8Bytes(cfg, ContractsJsonContext.Default.LlmProviderConfigPayload);
        try { return Convert.ToHexStringLower(SHA256.HashData(bytes)); }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }

    private LlmProviderConfigPayload VerifyConfigUnchanged()
    {
        var current = _configProvider();
        // 运行时以不可变记录整份替换配置。流式正文每个事件都核对，但同一份记录只计算一次摘要。
        if (!ReferenceEquals(current, _expectedConfig) && !string.Equals(ComputeConfigDigest(current), _expectedConfigDigest, StringComparison.Ordinal))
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
        VerifyConfigUnchanged(); // 节流等待期间配置也可能已切换。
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

        // 仅在服务明确拒绝请求中携带的可选参数时重试一次，避免对额度不足等错误重复发送。
        if (status == HttpStatusCode.BadRequest && !IsQuotaExhausted(body)
            && RejectedOptionalParameter(body, config, protocol, stream) is { } rejected
            && !_memory.IsParameterRejected(config.ProviderKey, rejected))
        {
            _memory.MarkParameterRejected(config.ProviderKey, rejected);
            var latestConfig = VerifyConfigUnchanged();
            await _pacer.WaitTurnAsync(latestConfig.ProviderKey, cancellationToken).ConfigureAwait(false);
            VerifyConfigUnchanged();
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

        // 部分供应商用 429 表示余额耗尽。永久性拒绝优先于按状态码退避。
        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.PaymentRequired or HttpStatusCode.Forbidden || IsQuotaExhausted(body))
        {
            throw new LlmFatalStopException($"http_{(int)status}", $"模型认证或额度错误 ({(int)status})。", status);
        }

        if (status == HttpStatusCode.TooManyRequests)
        {
            throw new LlmRateLimitException("供应商限流 (429)。", retryAfter);
        }

        if (status == HttpStatusCode.BadRequest && IsContextLimit(body))
            throw new HttpRequestException("context_length_exceeded", null, status);

        // 网关可能在响应里回显请求、课程资料甚至鉴权头。异常会进入桌面状态和持久化运行记录。
        throw new HttpRequestException($"模型请求失败 ({(int)status})。", null, status);
    }

    private static string? RejectedOptionalParameter(string body, LlmProviderConfigPayload config, LlmApiProtocol protocol, bool stream)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object) return null;
            var name = error.TryGetProperty("param", out var param) && param.ValueKind == JsonValueKind.String ? param.GetString() : null;
            var detail = error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String ? message.GetString() : null;
            bool Mentions(string field) => name == field || name is null && detail?.Contains(field, StringComparison.OrdinalIgnoreCase) == true;
            if (protocol == LlmApiProtocol.ChatCompletions && stream && Mentions("stream_options")) return "stream_options";
            if (!string.IsNullOrWhiteSpace(config.ReasoningEffort) &&
                (protocol == LlmApiProtocol.ChatCompletions && Mentions("reasoning_effort")
                || protocol == LlmApiProtocol.Responses && (Mentions("reasoning.effort") || Mentions("reasoning")))) return "reasoning_effort";
            return null;
        }
        catch (JsonException) { return null; }
    }

    private static bool IsContextLimit(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.Object &&
                error.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String &&
                code.GetString() is "context_length_exceeded" or "context_window_exceeded";
        }
        catch (JsonException) { return false; }
    }

    /// <summary>只解释协议的错误字段，消息里引用的用户输入不能改变重试决策。</summary>
    private static bool IsQuotaExhausted(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return false;
            var error = root.TryGetProperty("error", out var nested) ? nested : root;
            if (error.ValueKind == JsonValueKind.String) return IsQuotaCode(error);
            return error.ValueKind == JsonValueKind.Object &&
                ((error.TryGetProperty("code", out var code) && IsQuotaCode(code))
                 || (error.TryGetProperty("type", out var type) && IsQuotaCode(type)));
        }
        catch (JsonException)
        {
            // HTML 网关错误等非结构化响应仅按 HTTP 状态码处理。
            return false;
        }

        static bool IsQuotaCode(JsonElement field) => field.ValueKind == JsonValueKind.String &&
            field.GetString() is "insufficient_quota" or "insufficient_balance";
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
        var uri = LlmEndpoint.BuildUri(config.Endpoint, protocol, config.Model, stream);
        if (stream && protocol == LlmApiProtocol.GoogleGenerateContent)
        {
            var builder = new UriBuilder(uri) { Query = "alt=sse" };
            uri = builder.Uri;
        }

        var req = AuthorizedRequest(HttpMethod.Post, uri, config, protocol);
        // 即使改课和导师有自己的预算，也必须遵守用户配置的输出上限。
        if (config.MaxOutputTokens > 0 && (options?.MaxOutputTokens is not { } requested || requested > config.MaxOutputTokens))
        {
            options = options?.Clone() ?? new ChatOptions();
            options.MaxOutputTokens = config.MaxOutputTokens;
        }

        var allowReasoning = !string.IsNullOrWhiteSpace(config.ReasoningEffort)
            && !_memory.IsParameterRejected(config.ProviderKey, "reasoning_effort");
        var utf8Body = WriteRequestBodyUtf8(protocol, config.Model, messages, options, stream, allowReasoning ? config.ReasoningEffort : null, _reasoning,
            !_memory.IsParameterRejected(config.ProviderKey, "stream_options"));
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
        ProviderRuntimeMemory? memory = null,
        bool includeUsage = true)
    {
        using var ms = new MemoryStream();
        using var w = new Utf8JsonWriter(ms);

        switch (protocol)
        {
            case LlmApiProtocol.ChatCompletions:
                WriteChatCompletionsBody(w, model, messages, options, stream, reasoningEffort, memory, includeUsage);
                break;
            case LlmApiProtocol.Responses:
                WriteResponsesBody(w, model, messages, options, stream, reasoningEffort, memory);
                break;
            case LlmApiProtocol.AnthropicMessages:
                WriteAnthropicBody(w, model, messages, options, stream);
                break;
            case LlmApiProtocol.GoogleInteractions:
                WriteGoogleInteractionsBody(w, model, messages, options, stream, memory);
                break;
            case LlmApiProtocol.GoogleGenerateContent:
                WriteGoogleGenerateContentBody(w, messages, options, memory);
                break;
        }

        w.Flush();
        return ms.ToArray();
    }

    private static void WriteChatCompletionsBody(Utf8JsonWriter w, string model, IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool stream, string? reasoningEffort,
        ProviderRuntimeMemory? memory, bool includeUsage)
    {
        w.WriteStartObject();
        w.WriteString("model", model);
        w.WriteBoolean("stream", stream);
        if (options?.MaxOutputTokens is { } maxTok) w.WriteNumber("max_tokens", maxTok);
        if (stream && includeUsage)
        {
            w.WriteStartObject("stream_options");
            w.WriteBoolean("include_usage", true);
            w.WriteEndObject();
        }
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
                if (memory?.TryGetSignedReasoning(calls[0].CallId, out var trace) == true)
                    w.WriteString("reasoning_content", trace);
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
        w.WriteBoolean("store", false);
        w.WriteStartArray("include");
        w.WriteStringValue("reasoning.encrypted_content");
        w.WriteEndArray();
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
                    w.WriteStartArray("summary");
                    w.WriteEndArray();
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

        WriteFunctionDeclarations(w, options);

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

    private static ChatResponse ParseNonStreamingResponse(LlmApiProtocol protocol, string jsonText, string model, ProviderRuntimeMemory memory) =>
        new ResponseDecoder(protocol, model, memory).ReadResponse(jsonText);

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
        long? cached = u.TryGetProperty("prompt_cache_hit_tokens", out var hits) && hits.ValueKind == JsonValueKind.Number ? hits.GetInt64() : null;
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
        "content_filter" or "safety" or "recitation" or "prohibited_content" or "blocklist" or "refusal" => ChatFinishReason.ContentFilter,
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

    private static Dictionary<string, object?> ParseJsonObjectToDict(string json)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("工具调用参数必须是对象。");
        var dict = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var prop in doc.RootElement.EnumerateObject())
        {
            if (!dict.TryAdd(prop.Name, prop.Value.Clone()))
                throw new InvalidDataException("工具调用包含重复参数。");
        }
        return dict;
    }

}
