using System.Buffers;
using System.Net.Http.Headers;
using System.Numerics;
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
/// 批量输入按序列长度分组以小批次（最多 8 条）推理并使用 <see cref="ArrayPool{T}"/> 复用张量缓冲，单条查询走零填充直通路径；
/// 缺少 <c>model.onnx</c> 或 <c>vocab.txt</c> 时报告不可用，由上层检索自动退回纯词法。
/// </remarks>
public sealed class LocalBgeEmbeddingClient : IEmbeddingClient, IDisposable
{
    private const int MicroBatchSize = 8;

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
        var vectors = new float[inputs.Count][];

        lock (_sync)
        {
            EnsureLoadedLocked(options.LocalModelDir!);
            var session = _session!;
            var tokenizer = _tokenizer!;
            var hasTokenTypeIds = session.InputMetadata.ContainsKey("token_type_ids");
            var prependQuery = options.InputKind == EmbeddingInputKind.Query && !string.IsNullOrEmpty(options.QueryPrefix);

            if (inputs.Count == 1)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var text = prependQuery ? options.QueryPrefix + inputs[0] : inputs[0];
                var encoded = tokenizer.EncodeToIds(text, maxTokenCount: maxLen, out _, out _);
                vectors[0] = RunSingleLocked(session, hasTokenTypeIds, encoded, options.Normalize);
            }
            else
            {
                var encodedItems = new (int OriginalIndex, IReadOnlyList<int> Ids)[inputs.Count];
                for (var i = 0; i < inputs.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var text = prependQuery ? options.QueryPrefix + inputs[i] : inputs[i];
                    encodedItems[i] = (i, tokenizer.EncodeToIds(text, maxTokenCount: maxLen, out _, out _));
                }

                // 按序列长度排序分微批，减少短句填充至长句长度的无效注意力计算。
                Array.Sort(encodedItems, static (a, b) => a.Ids.Count.CompareTo(b.Ids.Count));

                for (var offset = 0; offset < encodedItems.Length; offset += MicroBatchSize)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var batchCount = Math.Min(MicroBatchSize, encodedItems.Length - offset);
                    var maxSeqLen = Math.Max(1, encodedItems[offset + batchCount - 1].Ids.Count);
                    var totalElements = batchCount * maxSeqLen;

                    var inputIdsBuf = ArrayPool<long>.Shared.Rent(totalElements);
                    var maskBuf = ArrayPool<long>.Shared.Rent(totalElements);
                    long[]? typeBuf = hasTokenTypeIds ? ArrayPool<long>.Shared.Rent(totalElements) : null;
                    try
                    {
                        inputIdsBuf.AsSpan(0, totalElements).Clear();
                        maskBuf.AsSpan(0, totalElements).Clear();
                        typeBuf?.AsSpan(0, totalElements).Clear();

                        for (var b = 0; b < batchCount; b++)
                        {
                            var ids = encodedItems[offset + b].Ids;
                            var rowStart = b * maxSeqLen;
                            for (var j = 0; j < ids.Count; j++)
                            {
                                inputIdsBuf[rowStart + j] = ids[j];
                                maskBuf[rowStart + j] = 1L;
                            }
                        }

                        var inputIdsTensor = new DenseTensor<long>(inputIdsBuf.AsMemory(0, totalElements), [batchCount, maxSeqLen]);
                        var maskTensor = new DenseTensor<long>(maskBuf.AsMemory(0, totalElements), [batchCount, maxSeqLen]);

                        var modelInputs = hasTokenTypeIds
                            ? new[]
                            {
                                NamedOnnxValue.CreateFromTensor("input_ids", inputIdsTensor),
                                NamedOnnxValue.CreateFromTensor("attention_mask", maskTensor),
                                NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(typeBuf.AsMemory(0, totalElements), [batchCount, maxSeqLen]))
                            }
                            : new[]
                            {
                                NamedOnnxValue.CreateFromTensor("input_ids", inputIdsTensor),
                                NamedOnnxValue.CreateFromTensor("attention_mask", maskTensor)
                            };

                        using var results = session.Run(modelInputs);
                        var output = results[0].AsTensor<float>();
                        var isRank3 = output.Dimensions.Length == 3;
                        var dim = isRank3 ? output.Dimensions[2] : output.Dimensions[^1];

                        for (var b = 0; b < batchCount; b++)
                        {
                            var vec = new float[dim];
                            if (isRank3)
                            {
                                for (var d = 0; d < dim; d++)
                                {
                                    vec[d] = output[b, 0, d];
                                }
                            }
                            else
                            {
                                for (var d = 0; d < dim; d++)
                                {
                                    vec[d] = output[b, d];
                                }
                            }

                            if (options.Normalize)
                            {
                                NormalizeL2(vec);
                            }

                            vectors[encodedItems[offset + b].OriginalIndex] = vec;
                        }
                    }
                    finally
                    {
                        ArrayPool<long>.Shared.Return(inputIdsBuf);
                        ArrayPool<long>.Shared.Return(maskBuf);
                        if (typeBuf is not null)
                        {
                            ArrayPool<long>.Shared.Return(typeBuf);
                        }
                    }
                }
            }
        }

        var dimOut = vectors.Length > 0 ? vectors[0].Length : options.Dimensions;
        return Task.FromResult<EmbeddingBatchResult?>(new EmbeddingBatchResult(options.Model, dimOut, vectors));
    }

    /// <summary>释放 ONNX 会话与词表以响应低内存回调，下次嵌入时按需重建。</summary>
    public void ReleaseSession()
    {
        lock (_sync)
        {
            _session?.Dispose();
            _session = null;
            _tokenizer = null;
            _loadedModelDir = null;
        }
    }

    public void Dispose() => ReleaseSession();

    private static float[] RunSingleLocked(InferenceSession session, bool hasTokenTypeIds, IReadOnlyList<int> encoded, bool normalize)
    {
        var seqLen = Math.Max(1, encoded.Count);
        var inputIdsBuf = ArrayPool<long>.Shared.Rent(seqLen);
        var maskBuf = ArrayPool<long>.Shared.Rent(seqLen);
        long[]? typeBuf = hasTokenTypeIds ? ArrayPool<long>.Shared.Rent(seqLen) : null;
        try
        {
            inputIdsBuf.AsSpan(0, seqLen).Clear();
            maskBuf.AsSpan(0, seqLen).Clear();
            typeBuf?.AsSpan(0, seqLen).Clear();

            for (var i = 0; i < encoded.Count; i++)
            {
                inputIdsBuf[i] = encoded[i];
                maskBuf[i] = 1L;
            }

            var inputIds = new DenseTensor<long>(inputIdsBuf.AsMemory(0, seqLen), [1, seqLen]);
            var attentionMask = new DenseTensor<long>(maskBuf.AsMemory(0, seqLen), [1, seqLen]);
            var modelInputs = hasTokenTypeIds
                ? new[]
                {
                    NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
                    NamedOnnxValue.CreateFromTensor("attention_mask", attentionMask),
                    NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>(typeBuf.AsMemory(0, seqLen), [1, seqLen]))
                }
                : new[]
                {
                    NamedOnnxValue.CreateFromTensor("input_ids", inputIds),
                    NamedOnnxValue.CreateFromTensor("attention_mask", attentionMask)
                };

            using var results = session.Run(modelInputs);
            var first = results[0].AsTensor<float>();
            var isRank3 = first.Dimensions.Length == 3;
            var dim = isRank3 ? first.Dimensions[2] : first.Dimensions[^1];
            var vec = new float[dim];
            if (isRank3)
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

            if (normalize)
            {
                NormalizeL2(vec);
            }

            return vec;
        }
        finally
        {
            ArrayPool<long>.Shared.Return(inputIdsBuf);
            ArrayPool<long>.Shared.Return(maskBuf);
            if (typeBuf is not null)
            {
                ArrayPool<long>.Shared.Return(typeBuf);
            }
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

    /// <summary>SIMD 加速的原地 L2 向量归一化（零外部依赖，兼容全部平台与标量尾段）。</summary>
    internal static void NormalizeL2(float[] vector)
    {
        double sumSq = 0;
        var i = 0;
        if (Vector.IsHardwareAccelerated && vector.Length >= Vector<float>.Count)
        {
            var acc = Vector<float>.Zero;
            var step = Vector<float>.Count;
            for (; i <= vector.Length - step; i += step)
            {
                var v = new Vector<float>(vector, i);
                acc += v * v;
            }

            sumSq = Vector.Sum(acc);
        }

        for (; i < vector.Length; i++)
        {
            sumSq += (double)vector[i] * vector[i];
        }

        var norm = Math.Sqrt(sumSq);
        if (norm > 1e-12)
        {
            var inv = (float)(1.0 / norm);
            i = 0;
            if (Vector.IsHardwareAccelerated && vector.Length >= Vector<float>.Count)
            {
                var invVec = new Vector<float>(inv);
                var step = Vector<float>.Count;
                for (; i <= vector.Length - step; i += step)
                {
                    (new Vector<float>(vector, i) * invVec).CopyTo(vector, i);
                }
            }

            for (; i < vector.Length; i++)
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

    public bool IsAvailable(EmbeddingRequestOptions options)
    {
        if (string.Equals(options.ProviderType, "local", StringComparison.OrdinalIgnoreCase))
        {
            return _local.IsAvailable(options);
        }

        if (string.Equals(options.ProviderType, "online", StringComparison.OrdinalIgnoreCase))
        {
            return options.OnlineConsent
                && !string.IsNullOrWhiteSpace(options.Model)
                && !string.IsNullOrWhiteSpace(options.Endpoint)
                && !string.IsNullOrWhiteSpace(options.ApiKey)
                && LlmEndpoint.TryValidatePublicHttpsUri(options.Endpoint, out _);
        }

        return false;
    }

    public void ReleaseSession() => _local.ReleaseSession();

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
            try { return await _local.EmbedAsync(inputs, options, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OnnxRuntimeException
                or InvalidOperationException or ArgumentException or InvalidDataException or DllNotFoundException)
            {
                // 目录存在不代表权重完整或本机支持该推理后端。保留词法检索，显式模型测试报告失败。
                return null;
            }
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

            if (parsed.Data.Count != inputs.Count) return null;
            var sorted = parsed.Data.OrderBy(d => d.Index).ToArray();
            // 不能把重复或缺失编号的向量配给相邻的原文。
            if (sorted.Where((item, index) => item.Index != index).Any()) return null;
            var ordered = sorted.Select(d => d.Embedding).ToList();
            var dim = ordered[0].Length;
            if (dim == 0 || ordered.Any(v => v.Length != dim || !v.All(float.IsFinite)))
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
