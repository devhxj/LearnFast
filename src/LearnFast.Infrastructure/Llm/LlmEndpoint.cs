using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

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
/// 构造文本与增强模型请求地址，并执行在线公网 HTTPS 与基础 SSRF 防护。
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

    /// <summary>校验在线端点：仅允许公网 HTTPS，禁止凭据内嵌、回环、私网与常见云元数据地址。</summary>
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

        var host = uri.Host;
        if (string.Equals(host, "localhost", StringComparison.OrdinalIgnoreCase)
            || host.EndsWith(".local", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"在线端点禁止指向本地主机: {host}");
        }

        if (IPAddress.TryParse(host, out var ip) && IsDisallowedAddress(ip))
        {
            throw new InvalidOperationException($"在线端点禁止指向回环、私网或链路本地地址: {ip}");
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

    public static bool IsDisallowedAddress(IPAddress ip)
    {
        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip))
        {
            return true;
        }

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 10
                || b[0] == 127
                || b[0] == 0
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168);
        }

        return ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6UniqueLocal;
    }
}

/// <summary>
/// 按供应商键在进程内记忆两类运行态事实：已拒绝的可选参数，以及必须原样回传的签名推理内容（V10）。
/// </summary>
public sealed class ProviderRuntimeMemory
{
    private readonly ConcurrentDictionary<string, HashSet<string>> _rejectedParams = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, string> _signedReasoningTokens = new(StringComparer.Ordinal);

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

    public void SaveSignedReasoning(string callId, string signature) => _signedReasoningTokens[callId] = signature;
    public bool TryGetSignedReasoning(string callId, out string? signature) => _signedReasoningTokens.TryGetValue(callId, out signature);
}
