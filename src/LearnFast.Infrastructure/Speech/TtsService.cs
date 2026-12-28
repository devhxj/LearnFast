using System.Globalization;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Llm;

namespace LearnFast.Infrastructure.Speech;

/// <summary>语音合成不可用异常（携带结构化原因码，供界面提示降级原因）。</summary>
public sealed class TtsUnavailableException(string code, string message) : InvalidOperationException(message)
{
    public string Code { get; } = code;
}

/// <summary>本地 TTS 推理后端接缝（独立分包携带 <c>sherpa-onnx</c> Kokoro/MeloTTS 权重后注入）。</summary>
public interface ILocalTtsBackend
{
    bool IsReady { get; }
    Task<byte[]> SynthesizeWavAsync(string text, string voice, double speed, CancellationToken cancellationToken = default);

    /// <summary>可选的连续朗读会话。仅在当前朗读内复用模型，创建时不加载权重，缓存命中无需启动原生进程。</summary>
    ILocalNarrationSession? OpenNarration() => null;
}

/// <summary>在同一次朗读内依次合成未缓存的语句。调用方保证音色和语速不变，且不会并发提交两句。</summary>
public interface ILocalNarrationSession : IDisposable
{
    Task<byte[]> SynthesizeWavAsync(string text, string voice, double speed, CancellationToken cancellationToken);
}

/// <summary>
/// 按 <c>provider_type</c>（<c>disabled</c> / <c>local</c> / <c>online</c>）分派的语音合成服务（二期 M2.4）。
/// </summary>
/// <remarks>
/// 音频按 <c>SHA-256(provider_type | model | voice | speed | text)</c> 缓存在数据目录 <c>tts-cache/</c>，绝不写入课程包或导出包；
/// 没有 <see cref="ContentBlockPayload.SpokenText"/> 的公式块不会送入朗读。
/// </remarks>
public sealed partial class TtsService : ITtsService, IDisposable
{
    private readonly Func<EnhancerProviderCardPayload> _configProvider;
    private readonly string _cacheDirectory;
    private readonly ILocalTtsBackend? _localBackend;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    private int _cacheHits;
    private int _cacheMisses;

    public TtsService(
        Func<EnhancerProviderCardPayload> configProvider,
        string dataDirectory,
        ILocalTtsBackend? localBackend = null,
        HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(configProvider);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _configProvider = configProvider;
        _cacheDirectory = Path.Combine(Path.GetFullPath(dataDirectory), "tts-cache");
        _localBackend = localBackend;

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
    }

    public string CacheDirectory => _cacheDirectory;
    /// <summary>数据清理只认本服务实际写出的 SHA-256 音频文件名，保留同目录的其他文件。</summary>
    internal static bool IsCacheFile(string name) =>
        name.EndsWith(".audio", StringComparison.Ordinal) && name.Length == 64 + ".audio".Length &&
        name.AsSpan(0, 64).IndexOfAnyExcept("0123456789abcdef") < 0;
    public int CacheHits => Volatile.Read(ref _cacheHits);
    public int CacheMisses => Volatile.Read(ref _cacheMisses);

    public const double MinSpeed = 0.5;
    public const double MaxSpeed = 2.0;

    public string ComputeCacheKey(string text, string voice, double speed) => ComputeCacheKey(_configProvider(), text, voice, speed);

    private static string ComputeCacheKey(EnhancerProviderCardPayload cfg, string text, string voice, double speed)
    {
        var canonical = $"wav|{cfg.Endpoint}|{cfg.LocalModelDir}|{cfg.ProviderType.ToLowerInvariant()}|{cfg.Model ?? "default"}|{voice}|{speed.ToString("F2", CultureInfo.InvariantCulture)}|{text}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    public Task<Stream> SynthesizeAsync(
        string text,
        string voice,
        double speed = 1.0,
        CancellationToken cancellationToken = default) =>
        SynthesizeCoreAsync(_configProvider(), null, text, voice, speed, cancellationToken);

    private async Task<Stream> SynthesizeCoreAsync(EnhancerProviderCardPayload cfg, ILocalNarrationSession? session,
        string text, string voice, double speed, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!cfg.Enabled || string.Equals(cfg.ProviderType, "disabled", StringComparison.OrdinalIgnoreCase))
        {
            throw new TtsUnavailableException("tts_disabled", "朗读功能已在设置中关闭。");
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new TtsUnavailableException("empty_text", "无可朗读文本。");
        }

        if (!double.IsFinite(speed)) throw new ArgumentOutOfRangeException(nameof(speed));
        var clampedSpeed = Math.Round(Math.Clamp(speed, MinSpeed, MaxSpeed), 2);
        var effectiveVoice = string.IsNullOrWhiteSpace(voice) ? (cfg.Voice ?? "zh_default") : voice;
        var key = ComputeCacheKey(cfg, text.Trim(), effectiveVoice, clampedSpeed);
        var cachePath = Path.Combine(_cacheDirectory, $"{key}.audio");

        if (File.Exists(cachePath))
        {
            Interlocked.Increment(ref _cacheHits);
            var cached = await File.ReadAllBytesAsync(cachePath, cancellationToken).ConfigureAwait(false);
            return new MemoryStream(cached, writable: false);
        }

        Interlocked.Increment(ref _cacheMisses);
        byte[] audioBytes;

        if (string.Equals(cfg.ProviderType, "local", StringComparison.OrdinalIgnoreCase))
        {
            if (_localBackend is null || !_localBackend.IsReady)
            {
                throw new TtsUnavailableException(
                    "missing_local_tts_model",
                    "尚未安装本地朗读模型（sherpa-onnx Kokoro/MeloTTS），可在设置中配置或开启在线朗读。");
            }

            audioBytes = session is null
                ? await _localBackend.SynthesizeWavAsync(text.Trim(), effectiveVoice, clampedSpeed, cancellationToken).ConfigureAwait(false)
                : await session.SynthesizeWavAsync(text.Trim(), effectiveVoice, clampedSpeed, cancellationToken).ConfigureAwait(false);
        }
        else if (string.Equals(cfg.ProviderType, "online", StringComparison.OrdinalIgnoreCase))
        {
            if (!cfg.OnlineConsent
                || string.IsNullOrWhiteSpace(cfg.Endpoint)
                || string.IsNullOrWhiteSpace(cfg.ApiKey)
                || !LlmEndpoint.TryValidatePublicHttpsUri(cfg.Endpoint, out _))
            {
                throw new TtsUnavailableException("online_tts_not_configured", "在线朗读未配置公网 HTTPS 地址/密钥或未勾选隐私同意。");
            }

            var url = LlmEndpoint.BuildEnhancerUri(cfg.Endpoint, EnhancerEndpointKind.AudioSpeech);
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);
            var payload = $$$"""{"response_format":"wav","model":"{{{JsonEncodedText.Encode(cfg.Model ?? "tts-1").Value}}}","input":"{{{JsonEncodedText.Encode(text.Trim()).Value}}}","voice":"{{{JsonEncodedText.Encode(effectiveVoice).Value}}}","speed":{{{clampedSpeed.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)}}}}""";
            req.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            audioBytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            throw new TtsUnavailableException("unsupported_tts_provider", $"不支持的语音合成模式：{cfg.ProviderType}");
        }

        Directory.CreateDirectory(_cacheDirectory);
        var tmp = $"{cachePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            await File.WriteAllBytesAsync(tmp, audioBytes, cancellationToken).ConfigureAwait(false);
            File.Move(tmp, cachePath, overwrite: true);
        }
        catch
        {
            if (File.Exists(tmp))
            {
                try { File.Delete(tmp); } catch { }
            }

            throw;
        }

        return new MemoryStream(audioBytes, writable: false);
    }

    /// <summary>按句切分长正文以支持流式逐句合成。</summary>
    public static IReadOnlyList<string> SplitSentences(string text) =>
        string.IsNullOrWhiteSpace(text)
            ? []
            : SentenceSplitRegex().Split(text.Trim())
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToList();

    /// <summary>公式朗读文本规则：仅当写作阶段附带 <c>spoken_text</c> 时朗读，否则跳过。</summary>
    public static string? BuildSpeakableTextForBlock(ContentBlockPayload block) =>
        block.Type == LearnFast.Contracts.LearnFastDomainConstants.BlockTypes.Formula
            ? (string.IsNullOrWhiteSpace(block.SpokenText) ? null : block.SpokenText.Trim())
            : (string.IsNullOrWhiteSpace(block.Markdown ?? block.Text) ? null : (block.Markdown ?? block.Text)!.Trim());

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    [GeneratedRegex(@"(?<=[。！？；.!?;])\s*", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceSplitRegex();
}
