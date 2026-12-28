using System.Net.Http.Headers;
using System.Text.Json;
using LearnFast.Contracts.Cook;
using Microsoft.Extensions.AI;

namespace LearnFast.Infrastructure.Llm;

/// <summary>服务明确报告的上下文与输出上限。缺失的字段不覆盖用户手填值。</summary>
public readonly record struct ModelLimits(int? ContextTokens, int? OutputTokens);

public sealed partial class StandardChatCompletionClient
{
    /// <summary>一次无工具的最小文本请求。验证有正常结束且非空的回复，不把提供方返回的内容写入日志。</summary>
    public async Task<bool> ProbeConnectionAsync(CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync([new ChatMessage(ChatRole.User, "Reply with OK.")],
            new ChatOptions { MaxOutputTokens = 128 }, cancellationToken).ConfigureAwait(false);
        return response.FinishReason == ChatFinishReason.Stop && !string.IsNullOrWhiteSpace(response.Text);
    }

    /// <summary>仅在设置页显式请求时查询模型元数据。使用对话同一出站客户端、鉴权和节流规则。</summary>
    public async Task<ModelLimits> GetModelLimitsAsync(CancellationToken cancellationToken = default)
    {
        var config = VerifyConfigUnchanged();
        var protocol = ParseProtocol(config.Protocol);
        var uri = LlmEndpoint.BuildModelUri(config.Endpoint, protocol, config.Model);
        using var request = AuthorizedRequest(HttpMethod.Get, uri, config, protocol);
        await _pacer.WaitTurnAsync(config.ProviderKey, cancellationToken).ConfigureAwait(false);
        VerifyConfigUnchanged();
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(1024 * 1024, cancellationToken).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
        VerifyConfigUnchanged();
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.TryGetProperty("error", out _))
            throw new InvalidDataException("模型元数据无效。");
        int? Limit(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number &&
            v.TryGetInt32(out var n) && n > 0 ? n : null;
        return protocol switch
        {
            LlmApiProtocol.GoogleGenerateContent or LlmApiProtocol.GoogleInteractions =>
                new(Limit("inputTokenLimit"), Limit("outputTokenLimit")),
            LlmApiProtocol.AnthropicMessages => new(Limit("max_input_tokens"), Limit("max_tokens")),
            // OpenAI 的标准模型对象不保证返回上限，仅识别兼容服务显式提供的扩展字段。
            _ => new(Limit("context_length") ?? Limit("context_window"), Limit("max_output_tokens"))
        };
    }

    private static HttpRequestMessage AuthorizedRequest(HttpMethod method, Uri uri, LlmProviderConfigPayload config, LlmApiProtocol protocol)
    {
        var request = new HttpRequestMessage(method, uri);
        switch (protocol)
        {
            case LlmApiProtocol.AnthropicMessages:
                request.Headers.Add("x-api-key", config.ApiKey);
                request.Headers.Add("anthropic-version", "2023-06-01");
                break;
            case LlmApiProtocol.GoogleInteractions:
            case LlmApiProtocol.GoogleGenerateContent:
                request.Headers.Add("x-goog-api-key", config.ApiKey);
                break;
            default:
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config.ApiKey);
                break;
        }
        return request;
    }
}
