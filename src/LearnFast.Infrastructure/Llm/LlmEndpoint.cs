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
    /// <summary>模型地址统一从版本根路径构造。GenerateContent 的流式与普通请求是两个独立方法。</summary>
    public static Uri BuildUri(string baseUrl, LlmApiProtocol protocol, string? model = null, bool stream = true)
    {
        var root = ApiRoot(baseUrl, protocol);
        var suffix = protocol == LlmApiProtocol.GoogleGenerateContent
            ? "/models/" + ModelSegment(model, protocol) + (stream ? ":streamGenerateContent" : ":generateContent")
            : MethodSuffix(protocol);
        root.Path = root.Path.TrimEnd('/') + suffix;
        return root.Uri;
    }

    /// <summary>读取同一服务公开的单个模型信息，保留网关自定义路径前缀。</summary>
    public static Uri BuildModelUri(string baseUrl, LlmApiProtocol protocol, string model)
    {
        var root = ApiRoot(baseUrl, protocol);
        root.Path = root.Path.TrimEnd('/') + "/models/" + ModelSegment(model, protocol);
        return root.Uri;
    }

    /// <summary>预览草稿的普通请求地址。输入错误时不回显地址、凭据或异常信息。</summary>
    public static string? Preview(string endpoint, string protocol, string model)
    {
        if (string.IsNullOrWhiteSpace(model) || model.Any(char.IsControl)) return null;
        try { return BuildUri(endpoint, StandardChatCompletionClient.ParseProtocol(protocol), model, stream: false).AbsoluteUri; }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or UriFormatException) { return null; }
    }

    private static string ModelSegment(string? model, LlmApiProtocol protocol)
    {
        var name = model?.Trim();
        if (protocol is LlmApiProtocol.GoogleInteractions or LlmApiProtocol.GoogleGenerateContent
            && name?.StartsWith("models/", StringComparison.Ordinal) == true)
            name = name["models/".Length..];
        if (string.IsNullOrWhiteSpace(name) || name is "." or "..")
            throw new ArgumentException("必须提供有效的模型名。", nameof(model));
        return Uri.EscapeDataString(name);
    }

    private static string MethodSuffix(LlmApiProtocol protocol) => protocol switch
    {
        LlmApiProtocol.ChatCompletions => "/chat/completions",
        LlmApiProtocol.Responses => "/responses",
        LlmApiProtocol.AnthropicMessages => "/messages",
        LlmApiProtocol.GoogleInteractions => "/interactions",
        LlmApiProtocol.GoogleGenerateContent => string.Empty,
        _ => throw new ArgumentOutOfRangeException(nameof(protocol))
    };

    private static UriBuilder ApiRoot(string baseUrl, LlmApiProtocol protocol)
    {
        var root = ValidatePublicHttpsUri(baseUrl);
        if (root.Query.Length != 0 || root.Fragment.Length != 0)
            throw new InvalidOperationException("模型服务地址不能包含查询参数或片段。");
        var path = root.AbsolutePath.TrimEnd('/');
        var google = protocol is LlmApiProtocol.GoogleInteractions or LlmApiProtocol.GoogleGenerateContent;
        var suffix = MethodSuffix(protocol);
        // 已经完整的请求路径可能使用网关自定义前缀，例如 /proxy/messages。不得再插入 /v1。
        if (suffix.Length > 0 && path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            return new UriBuilder(root) { Path = path[..^suffix.Length] };
        var index = path.LastIndexOf("/models/", StringComparison.Ordinal);
        if (protocol == LlmApiProtocol.GoogleGenerateContent && index >= 0 &&
            (path.EndsWith(":generateContent", StringComparison.Ordinal) || path.EndsWith(":streamGenerateContent", StringComparison.Ordinal)))
            return new UriBuilder(root) { Path = path[..index] };
        var version = google ? "/v1beta" : "/v1";
        if (!path.EndsWith(version, StringComparison.OrdinalIgnoreCase) && !path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            path += version;
        return new UriBuilder(root) { Path = path };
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
            throw new InvalidOperationException("端点地址无效。");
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

    // 部分 GenerateContent 模型没有 id。为本地工具分配的编号不回传，避免改变原始调用的协议语义。
    private readonly ConcurrentDictionary<string, byte> _localIds = new(StringComparer.Ordinal);
    internal string NewLocalCallId()
    {
        var id = Guid.NewGuid().ToString("N");
        _localIds.TryAdd(id, 0);
        return id;
    }

    internal bool HasLocalCallId(string id) => _localIds.ContainsKey(id);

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
