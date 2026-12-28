using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Serialization;

namespace LearnFast.Infrastructure.Retrieval;

/// <summary>
/// 重排服务：支持 <c>disabled</c>、本地 BGE Reranker Base（INT8 ONNX + XLM-RoBERTa）与在线 Cohere/百炼兼容接口（需显式同意）。
/// </summary>
/// <remarks>
/// 重排分数仅在当前查询返回前按分数降序排列，绝不写回 <c>index.sqlite</c>，也不施加固定相关度阈值；
/// 失败或超时时静默返回 <c>null</c> 由上层保留 RRF 原序。配置经委托动态读取，切换设置即刻生效无需重启。
/// </remarks>
public sealed class RerankService : IRerankService, IDisposable
{
    private readonly Func<RerankConfigPayload> _configProvider;
    private readonly LocalBgeRerankClient _local;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public RerankService(RerankConfigPayload config, HttpClient? httpClient = null, LocalBgeRerankClient? local = null)
        : this(() => config ?? throw new ArgumentNullException(nameof(config)), httpClient, local)
    {
        ArgumentNullException.ThrowIfNull(config);
    }

    public RerankService(Func<RerankConfigPayload> configProvider, HttpClient? httpClient = null, LocalBgeRerankClient? local = null)
    {
        ArgumentNullException.ThrowIfNull(configProvider);
        _configProvider = configProvider;
        _local = local ?? new LocalBgeRerankClient();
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

    public RetrievalWindow Window => RetrievalWindow.From(_configProvider());

    public bool IsAvailable
    {
        get
        {
            var cfg = _configProvider();
            if (string.Equals(cfg.Mode, "local", StringComparison.OrdinalIgnoreCase))
            {
                return _local.IsAvailable(cfg);
            }

            if (string.Equals(cfg.Mode, "online", StringComparison.OrdinalIgnoreCase))
            {
                return cfg.OnlineConsent
                    && !string.IsNullOrWhiteSpace(cfg.Endpoint)
                    && !string.IsNullOrWhiteSpace(cfg.ApiKey)
                    && !string.IsNullOrWhiteSpace(cfg.Model)
                    && LlmEndpoint.TryValidatePublicHttpsUri(cfg.Endpoint, out _);
            }

            return false;
        }
    }

    public async Task<IReadOnlyList<RerankScoreItem>?> ScoreAsync(
        string query,
        IReadOnlyList<string> documents,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query) || documents.Count == 0)
        {
            return null;
        }

        var cfg = _configProvider();
        var window = RetrievalWindow.From(cfg);
        if (documents.Count > window.Candidates) documents = documents.Take(window.Candidates).ToArray();
        if (string.Equals(cfg.Mode, "local", StringComparison.OrdinalIgnoreCase))
        {
            if (!_local.IsAvailable(cfg))
            {
                return null;
            }

            using var localTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            localTimeoutCts.CancelAfter(TimeSpan.FromSeconds(window.TimeoutSeconds));
            try
            {
                return await _local.ScoreAsync(query, documents, cfg, localTimeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // 本地重排推理异常或超时同样静默回退到 RRF 原序。
                return null;
            }
        }

        if (!string.Equals(cfg.Mode, "online", StringComparison.OrdinalIgnoreCase)
            || !cfg.OnlineConsent
            || string.IsNullOrWhiteSpace(cfg.Endpoint)
            || string.IsNullOrWhiteSpace(cfg.ApiKey)
            || string.IsNullOrWhiteSpace(cfg.Model)
            || !LlmEndpoint.TryValidatePublicHttpsUri(cfg.Endpoint, out _))
        {
            return null;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(window.TimeoutSeconds));

        try
        {
            var url = cfg.Endpoint!.TrimEnd('/');
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", cfg.ApiKey);

            var topN = Math.Min(window.TopK, documents.Count);
            var body = JsonSerializer.Serialize(
                new CohereRerankRequest(cfg.Model!, query, documents, topN),
                InfrastructureJsonContext.Default.CohereRerankRequest);
            req.Content = new StringContent(body, Encoding.UTF8, "application/json");

            using var resp = await _http.SendAsync(req, timeoutCts.Token).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
            var parsed = await JsonSerializer.DeserializeAsync(
                stream,
                InfrastructureJsonContext.Default.CohereRerankResponse,
                timeoutCts.Token).ConfigureAwait(false);
            if (parsed?.Results is null || parsed.Results.Count == 0)
            {
                return null;
            }

            return parsed.Results
                .Where(r => r.Index >= 0 && r.Index < documents.Count && double.IsFinite(r.RelevanceScore))
                .OrderByDescending(r => r.RelevanceScore).DistinctBy(r => r.Index).Take(topN)
                .Select(r => new RerankScoreItem(r.Index, r.RelevanceScore))
                .ToList();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 重排失败或自身超时必须静默回退到 RRF 原序。
            return null;
        }
    }

    /// <summary>释放本地重排 ONNX 会话以响应低内存回调。</summary>
    public void ReleaseSession() => _local.ReleaseSession();

    /// <summary>校验已下载重排模型的 SHA-256，防止篡改权重被加载。</summary>
    public static bool VerifyModelFileSha256(string filePath, string expectedSha256)
    {
        if (!File.Exists(filePath) || string.IsNullOrWhiteSpace(expectedSha256))
        {
            return false;
        }

        var normalizedExpected = expectedSha256.Trim();
        if (normalizedExpected.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
        {
            normalizedExpected = normalizedExpected[7..];
        }

        using var fs = File.OpenRead(filePath);
        var actual = Convert.ToHexStringLower(SHA256.HashData(fs));
        return string.Equals(actual, normalizedExpected, StringComparison.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        _local.Dispose();
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}

public sealed record CohereRerankRequest(string Model, string Query, IReadOnlyList<string> Documents, int TopN);
public sealed record CohereRerankResultItem(int Index, double RelevanceScore);
public sealed record CohereRerankResponse(IReadOnlyList<CohereRerankResultItem>? Results);
