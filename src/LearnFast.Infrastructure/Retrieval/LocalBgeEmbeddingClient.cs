using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using LearnFast.Core.Abstractions;
using LearnFast.Infrastructure.Llm;
using LearnFast.Infrastructure.Serialization;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace LearnFast.Infrastructure.Retrieval;

/// <summary>
/// 本地 BGE Small（INT8 ONNX + WordPiece）嵌入客户端。
/// </summary>
/// <remarks>
/// 遵守资源约定：逻辑处理器超过 12 个时，将 ONNX <c>IntraOpNumThreads</c> 限制为 6，避免抢占 UI 与 OCR 核；
/// 缺少 <c>model.onnx</c> 或 <c>vocab.txt</c> 时报告不可用，由上层检索自动退回纯词法。
/// </remarks>
public sealed class LocalBgeEmbeddingClient : IEmbeddingClient, IDisposable
{
    private readonly Lock _sync = new();
    private string? _loadedModelDir;
    private InferenceSession? _session;
    private BertTokenizer? _tokenizer;

    public bool IsAvailable(EmbeddingRequestOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.LocalModelDir))
        {
            return false;
        }

        return File.Exists(Path.Combine(options.LocalModelDir, "model.onnx"))
            && File.Exists(Path.Combine(options.LocalModelDir, "vocab.txt"));
    }

    public Task<EmbeddingBatchResult?> EmbedAsync(
        IReadOnlyList<string> inputs,
        EmbeddingRequestOptions options,
        CancellationToken cancellationToken = default)
    {
        if (inputs.Count == 0 || !IsAvailable(options))
        {
            return Task.FromResult<EmbeddingBatchResult?>(null);
        }

        var maxLen = Math.Clamp(options.MaxSequenceLength, 16, 512);
        var vectors = new List<float[]>(inputs.Count);

        lock (_sync)
        {
            EnsureLoadedLocked(options.LocalModelDir!);
            var session = _session!;
            var tokenizer = _tokenizer!;
            var hasTokenTypeIds = session.InputMetadata.ContainsKey("token_type_ids");

            foreach (var raw in inputs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = options.InputKind == EmbeddingInputKind.Query && !string.IsNullOrEmpty(options.QueryPrefix)
                    ? options.QueryPrefix + raw
                    : raw;

                var encoded = tokenizer.EncodeToIds(text, maxTokenCount: maxLen, out _, out _);
                var seqLen = Math.Max(1, encoded.Count);

                var inputIds = new DenseTensor<long>([1, seqLen]);
                var attentionMask = new DenseTensor<long>([1, seqLen]);
                var tokenTypeIds = hasTokenTypeIds ? new DenseTensor<long>([1, seqLen]) : null;

                for (var i = 0; i < encoded.Count; i++)
                {
                    inputIds[0, i] = encoded[i];
                    attentionMask[0, i] = 1;
                }

                var modelInputs = new List<NamedOnnxValue>(hasTokenTypeIds ? 3 : 2)
                {
                    NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
                    NamedOnnxValue.CreateFromTensor("attention_mask", attentionMask)
                };

                if (tokenTypeIds is not null)
                {
                    modelInputs.Add(NamedOnnxValue.CreateFromTensor("token_type_ids", tokenTypeIds));
                }

                using var results = session.Run(modelInputs);
                var first = results.First().AsTensor<float>();
                // BGE 采用 [CLS] 池化：输出形状通常为 [1, seqLen, hidden] 或 [1, hidden]。
                var dim = first.Dimensions.Length == 3 ? first.Dimensions[2] : first.Dimensions[^1];
                var vec = new float[dim];
                if (first.Dimensions.Length == 3)
                {
                    for (var d = 0; d < dim; d++)
                    {
                        vec[d] = first[0, 0, d];
                    }
                }
                else
                {
                    for (var d = 0; d < dim; d++)
                    {
                        vec[d] = first[0, d];
                    }
                }

                if (options.Normalize)
                {
                    NormalizeL2(vec);
                }

                vectors.Add(vec);
            }
        }

        var dimOut = vectors.Count > 0 ? vectors[0].Length : options.Dimensions;
        return Task.FromResult<EmbeddingBatchResult?>(new EmbeddingBatchResult(options.Model, dimOut, vectors));
    }

    public void Dispose()
    {
        lock (_sync)
        {
            _session?.Dispose();
            _session = null;
            _tokenizer = null;
            _loadedModelDir = null;
        }
    }

    private void EnsureLoadedLocked(string modelDir)
    {
        if (_session is not null && string.Equals(_loadedModelDir, modelDir, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _session?.Dispose();
        _session = null;
        _tokenizer = null;
        _loadedModelDir = null;

        using var sessionOptions = new SessionOptions();
        if (Environment.ProcessorCount > 12)
        {
            sessionOptions.IntraOpNumThreads = 6;
        }

        var newSession = new InferenceSession(Path.Combine(modelDir, "model.onnx"), sessionOptions);
        try
        {
            _tokenizer = BertTokenizer.Create(Path.Combine(modelDir, "vocab.txt"));
            _session = newSession;
            _loadedModelDir = modelDir;
        }
        catch
        {
            newSession.Dispose();
            throw;
        }
    }

    internal static void NormalizeL2(float[] vector)
    {
        double sumSq = 0;
        for (var i = 0; i < vector.Length; i++)
        {
            sumSq += (double)vector[i] * vector[i];
        }

        var norm = Math.Sqrt(sumSq);
        if (norm > 1e-12)
        {
            var inv = (float)(1.0 / norm);
            for (var i = 0; i < vector.Length; i++)
            {
                vector[i] *= inv;
            }
        }
    }
}

/// <summary>
/// 按 <c>provider_type</c>（<c>disabled</c> / <c>local</c> / <c>online</c>）分派的混合嵌入客户端。
/// </summary>
public sealed class HybridEmbeddingClient : IEmbeddingClient, IDisposable
{
    private readonly LocalBgeEmbeddingClient _local;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public HybridEmbeddingClient(LocalBgeEmbeddingClient? local = null, HttpClient? httpClient = null)
    {
        _local = local ?? new LocalBgeEmbeddingClient();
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

    public bool IsAvailable(EmbeddingRequestOptions options) => options.ProviderType.ToLowerInvariant() switch
    {
        "local" => _local.IsAvailable(options),
        "online" => options.OnlineConsent
            && !string.IsNullOrWhiteSpace(options.Endpoint)
            && !string.IsNullOrWhiteSpace(options.ApiKey)
            && LlmEndpoint.TryValidatePublicHttpsUri(options.Endpoint, out _),
        _ => false
    };

    public async Task<EmbeddingBatchResult?> EmbedAsync(
        IReadOnlyList<string> inputs,
        EmbeddingRequestOptions options,
        CancellationToken cancellationToken = default)
    {
        if (inputs.Count == 0 || !IsAvailable(options))
        {
            return null;
        }

        if (string.Equals(options.ProviderType, "local", StringComparison.OrdinalIgnoreCase))
        {
            return await _local.EmbedAsync(inputs, options, cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(options.ProviderType, "online", StringComparison.OrdinalIgnoreCase))
        {
            return await EmbedOnlineAsync(inputs, options, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    private async Task<EmbeddingBatchResult?> EmbedOnlineAsync(
        IReadOnlyList<string> inputs,
        EmbeddingRequestOptions options,
        CancellationToken cancellationToken)
    {
        if (!LlmEndpoint.TryValidatePublicHttpsUri(options.Endpoint!, out _))
        {
            return null;
        }

        var url = options.Endpoint!.TrimEnd('/');
        if (!url.EndsWith("/embeddings", StringComparison.OrdinalIgnoreCase))
        {
            url += "/embeddings";
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", options.ApiKey);

        var body = JsonSerializer.Serialize(
            new OpenAiEmbeddingRequest(options.Model, inputs),
            InfrastructureJsonContext.Default.OpenAiEmbeddingRequest);
        req.Content = new StringContent(body, Encoding.UTF8, "application/json");

        try
        {
            using var resp = await _http.SendAsync(req, cancellationToken).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode)
            {
                return null;
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            var parsed = await JsonSerializer.DeserializeAsync(
                stream,
                InfrastructureJsonContext.Default.OpenAiEmbeddingResponse,
                cancellationToken).ConfigureAwait(false);
            if (parsed?.Data is null || parsed.Data.Count == 0)
            {
                return null;
            }

            var ordered = parsed.Data.OrderBy(d => d.Index).Select(d => d.Embedding).ToList();
            var dim = ordered[0].Length;
            if (dim == 0 || ordered.Any(v => v.Length != dim))
            {
                return null;
            }

            if (options.Normalize)
            {
                foreach (var vec in ordered)
                {
                    LocalBgeEmbeddingClient.NormalizeL2(vec);
                }
            }

            return new EmbeddingBatchResult(parsed.Model ?? options.Model, dim, ordered);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // 在线嵌入不可用或报文异常时返回 null，由上层无缝降级为纯词法检索。
            return null;
        }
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

public sealed record OpenAiEmbeddingRequest(string Model, IReadOnlyList<string> Input);
public sealed record OpenAiEmbeddingItem(int Index, float[] Embedding);
public sealed record OpenAiEmbeddingResponse(string? Model, IReadOnlyList<OpenAiEmbeddingItem>? Data);
