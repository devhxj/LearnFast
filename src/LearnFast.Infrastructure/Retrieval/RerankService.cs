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
/// 重排服务：支持 <c>disabled</c>、在线 Cohere/百炼兼容接口（需显式同意）与本地模型完整性校验接口。
/// </summary>
/// <remarks>
/// 重排分数仅在当前查询返回前重排，绝不写回 <c>index.sqlite</c>；失败或超时时返回 <c>null</c> 由上层保留 RRF 原序。
/// </remarks>
public sealed class RerankService : IRerankService, IDisposable
{
    private readonly RerankConfigPayload _config;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public RerankService(RerankConfigPayload config, HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        _config = config;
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

    public bool IsAvailable => _config.Mode.ToLowerInvariant() switch
    {
        "online" => _config.OnlineConsent
            && !string.IsNullOrWhiteSpace(_config.Endpoint)
            && !string.IsNullOrWhiteSpace(_config.ApiKey)
            && !string.IsNullOrWhiteSpace(_config.Model)
            && LlmEndpoint.TryValidatePublicHttpsUri(_config.Endpoint, out _),
        // 本地 BGE Reranker Base ONNX 会话按需下载与推理入口留待在线权重就绪后启用。
        _ => false
    };

    public async Task<IReadOnlyList<RerankScoreItem>?> ScoreAsync(
        string query,
        IReadOnlyList<string> documents,
        CancellationToken cancellationToken = default)
    {
        if (!IsAvailable || string.IsNullOrWhiteSpace(query) || documents.Count == 0)
        {
            return null;
        }

        if (!string.Equals(_config.Mode, "online", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_config.TimeoutSeconds, 1, 60)));

        try
        {
            var url = _config.Endpoint!.TrimEnd('/');
            using var req = new HttpRequestMessage(HttpMethod.Post, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _config.ApiKey);

            var topN = Math.Clamp(_config.TopK, 1, Math.Min(20, documents.Count));
            var body = JsonSerializer.Serialize(
                new CohereRerankRequest(_config.Model!, query, documents, topN),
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
                .Where(r => r.Index >= 0 && r.Index < documents.Count)
                .OrderByDescending(r => r.RelevanceScore)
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
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }
}

public sealed record CohereRerankRequest(string Model, string Query, IReadOnlyList<string> Documents, int TopN);
public sealed record CohereRerankResultItem(int Index, double RelevanceScore);
public sealed record CohereRerankResponse(IReadOnlyList<CohereRerankResultItem>? Results);
