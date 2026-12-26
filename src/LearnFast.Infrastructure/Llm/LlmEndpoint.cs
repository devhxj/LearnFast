using System.Collections.Concurrent;
using System.Net;
using LearnFast.Core.Security;

namespace LearnFast.Infrastructure.Llm;

/// <summary>支持的五种文本模型 API 协议（沿用 novelist）。</summary>
public enum LlmApiProtocol
{
    ChatCompletions,
    Responses,
    AnthropicMessages,
    GoogleInteractions,
    GoogleGenerateContent
}

/// <summary>增强模型接口类型（OpenAI 兼容接缝，V14）。</summary>
public enum EnhancerEndpointKind
{
    Vision,
    ImageGeneration,
    AudioTranscription,
    AudioSpeech
}

/// <summary>
/// 构造文本与增强模型请求地址，并委托 <see cref="PublicNetworkAddressPolicy"/> 执行在线公网 HTTPS 与统一 SSRF 防护。
/// </summary>
public static class LlmEndpoint
{
    public static Uri BuildUri(string baseUrl, LlmApiProtocol protocol, string? model = null)
    {
        var root = ValidatePublicHttpsUri(baseUrl);
        var path = root.AbsolutePath.TrimEnd('/');

        var suffix = protocol switch
        {
            LlmApiProtocol.ChatCompletions => path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? "/chat/completions" : "/v1/chat/completions",
            LlmApiProtocol.Responses => path.EndsWith("/responses", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? "/responses" : "/v1/responses",
            LlmApiProtocol.AnthropicMessages => path.EndsWith("/messages", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? "/messages" : "/v1/messages",
            LlmApiProtocol.GoogleInteractions => path.EndsWith("/interactions", StringComparison.OrdinalIgnoreCase)
                ? string.Empty
                : "/v1beta/interactions",
            LlmApiProtocol.GoogleGenerateContent => string.IsNullOrWhiteSpace(model)
                ? throw new ArgumentException("Google generateContent 协议必须提供模型名。", nameof(model))
                : $"/v1beta/models/{Uri.EscapeDataString(model)}:streamGenerateContent",
            _ => throw new ArgumentOutOfRangeException(nameof(protocol))
        };

        var combined = new UriBuilder(root) { Path = path + suffix };
        return combined.Uri;
    }

    public static Uri BuildEnhancerUri(string baseUrl, EnhancerEndpointKind kind)
    {
        var root = ValidatePublicHttpsUri(baseUrl);
        var path = root.AbsolutePath.TrimEnd('/');
        var prefix = path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) ? string.Empty : "/v1";

        var suffix = kind switch
        {
            EnhancerEndpointKind.Vision => $"{prefix}/chat/completions",
            EnhancerEndpointKind.ImageGeneration => $"{prefix}/images/generations",
            EnhancerEndpointKind.AudioTranscription => $"{prefix}/audio/transcriptions",
            EnhancerEndpointKind.AudioSpeech => $"{prefix}/audio/speech",
            _ => throw new ArgumentOutOfRangeException(nameof(kind))
        };

        return new UriBuilder(root) { Path = path + suffix }.Uri;
    }

    /// <summary>校验在线端点：仅允许公网 HTTPS，禁止凭据内嵌、回环、私网、CGNAT、云元数据与保留地址。</summary>
    public static Uri ValidatePublicHttpsUri(string rawUrl)
    {
        if (!Uri.TryCreate(rawUrl?.Trim(), UriKind.Absolute, out var uri))
        {
            throw new InvalidOperationException($"端点地址无效: {rawUrl}");
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("在线端点只允许 HTTPS 协议。");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidOperationException("禁止在地址中内嵌用户名或密码。");
        }

        if (PublicNetworkAddressPolicy.IsDisallowedHostOrIp(uri.DnsSafeHost))
        {
            throw new InvalidOperationException($"在线端点禁止指向本地主机、回环、私网或保留地址: {uri.Host}");
        }

        return uri;
    }

    public static bool TryValidatePublicHttpsUri(string? rawUrl, out Uri? uri)
    {
        try
        {
            uri = ValidatePublicHttpsUri(rawUrl ?? string.Empty);
            return true;
        }
        catch (InvalidOperationException)
        {
            uri = null;
            return false;
        }
    }

    public static bool IsDisallowedAddress(IPAddress ip) =>
        PublicNetworkAddressPolicy.IsDisallowedAddress(ip);
}

/// <summary>
/// 按供应商键在进程内记忆两类运行态事实：已拒绝的可选参数，以及必须原样回传的签名推理内容（V10）。
/// </summary>
public sealed class ProviderRuntimeMemory
{
    private const int MaxSignedReasoningEntries = 512;
    private readonly ConcurrentDictionary<string, HashSet<string>> _rejectedParams = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _signedReasoningTokens = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<string> _signedReasoningOrder = new();

    public void MarkParameterRejected(string providerKey, string parameterName)
    {
        var set = _rejectedParams.GetOrAdd(providerKey, _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        lock (set)
        {
            set.Add(parameterName);
        }
    }

    public bool IsParameterRejected(string providerKey, string parameterName)
    {
        if (!_rejectedParams.TryGetValue(providerKey, out var set))
        {
            return false;
        }

        lock (set)
        {
            return set.Contains(parameterName);
        }
    }

    public void SaveSignedReasoning(string callId, string signature)
    {
        if (_signedReasoningTokens.TryAdd(callId, signature))
        {
            _signedReasoningOrder.Enqueue(callId);
            while (_signedReasoningTokens.Count > MaxSignedReasoningEntries && _signedReasoningOrder.TryDequeue(out var oldest))
            {
                _signedReasoningTokens.TryRemove(oldest, out _);
            }
        }
        else
        {
            _signedReasoningTokens[callId] = signature;
        }
    }

    public bool TryGetSignedReasoning(string callId, out string? signature) => _signedReasoningTokens.TryGetValue(callId, out signature);
}
