using System.Buffers;
using LearnFast.Contracts.App;
using LearnFast.Core.Abstractions;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace LearnFast.Infrastructure.Retrieval;

/// <summary>
/// 本地 BGE Reranker Base（INT8 ONNX + XLM-RoBERTa SentencePiece）交叉编码器重排客户端。
/// </summary>
/// <remarks>
/// 约定：
/// 1) 词表映射遵循 XLM-RoBERTa fairseq 偏移：<c>0(&lt;unk&gt;)→3</c>、<c>1(&lt;s&gt;)→0</c>、<c>2(&lt;/s&gt;)→2</c>、其余 <c>id→id+1</c>，
///    序列对格式为 <c>[0, ...queryIds, 2, 2, ...docIds, 2]</c>，填充 token 为 <c>1(&lt;pad&gt;)</c>；
/// 2) 对候选按长度排序后以小批次（最多 8 对）送入 ONNX 推理，避免短段落被长段落填充浪费算力；
/// 3) 输出 <c>sigmoid(logit)</c> 仅用于按分数降序排序，绝不施加固定相关度阈值，且结果永不写回 <c>index.sqlite</c>；
/// 4) 若配置了 <c>expected_model_sha256</c>，加载权重前仅核验一次 SHA-256，校验失败拒绝加载。
/// </remarks>
public sealed class LocalBgeRerankClient : IDisposable
{
    private const int MaxSequenceLength = 512;
    private const int MicroBatchSize = 8;
    private const long BosTokenId = 0;
    private const long PadTokenId = 1;
    private const long EosTokenId = 2;
    private const long UnkTokenId = 3;

    private readonly Lock _sync = new();
    private string? _loadedModelDir;
    private string? _verifiedSha256;
    private InferenceSession? _session;
    private SentencePieceTokenizer? _tokenizer;

    public bool IsAvailable(RerankConfigPayload config)
    {
        if (config is null || string.IsNullOrWhiteSpace(config.LocalModelDir))
        {
            return false;
        }

        return File.Exists(Path.Combine(config.LocalModelDir, "model.onnx"))
            && File.Exists(Path.Combine(config.LocalModelDir, "sentencepiece.bpe.model"));
    }

    public Task<IReadOnlyList<RerankScoreItem>?> ScoreAsync(
        string query,
        IReadOnlyList<string> documents,
        RerankConfigPayload config,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query) || documents.Count == 0 || !IsAvailable(config))
        {
            return Task.FromResult<IReadOnlyList<RerankScoreItem>?>(null);
        }

        var scores = new RerankScoreItem[documents.Count];

        lock (_sync)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryEnsureLoadedLocked(config.LocalModelDir!, config.ExpectedModelSha256))
            {
                return Task.FromResult<IReadOnlyList<RerankScoreItem>?>(null);
            }

            var session = _session!;
            var tokenizer = _tokenizer!;
            var queryRawIds = tokenizer.EncodeToIds(query, addBeginningOfSentence: false, addEndOfSentence: false);

            // 预编码全部候选并按序列长度排序，使同微批内各条序列长度接近，显著减少 Transformer padding 计算量。
            var encodedPairs = new (int OriginalIndex, long[] TokenIds)[documents.Count];
            for (var i = 0; i < documents.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var docRawIds = tokenizer.EncodeToIds(documents[i] ?? string.Empty, addBeginningOfSentence: false, addEndOfSentence: false);
                encodedPairs[i] = (i, BuildPairTokenIds(queryRawIds, docRawIds, MaxSequenceLength));
            }

            Array.Sort(encodedPairs, static (a, b) => a.TokenIds.Length.CompareTo(b.TokenIds.Length));

            for (var offset = 0; offset < encodedPairs.Length; offset += MicroBatchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var batchCount = Math.Min(MicroBatchSize, encodedPairs.Length - offset);
                var maxSeqLen = encodedPairs[offset + batchCount - 1].TokenIds.Length;
                var totalElements = batchCount * maxSeqLen;

                var inputIdsArr = ArrayPool<long>.Shared.Rent(totalElements);
                var maskArr = ArrayPool<long>.Shared.Rent(totalElements);
                try
                {
                    inputIdsArr.AsSpan(0, totalElements).Fill(PadTokenId);
                    maskArr.AsSpan(0, totalElements).Clear();

                    for (var b = 0; b < batchCount; b++)
                    {
                        var seq = encodedPairs[offset + b].TokenIds;
                        var rowStart = b * maxSeqLen;
                        seq.AsSpan().CopyTo(inputIdsArr.AsSpan(rowStart, seq.Length));
                        maskArr.AsSpan(rowStart, seq.Length).Fill(1L);
                    }

                    var inputIdsTensor = new DenseTensor<long>(inputIdsArr.AsMemory(0, totalElements), [batchCount, maxSeqLen]);
                    var maskTensor = new DenseTensor<long>(maskArr.AsMemory(0, totalElements), [batchCount, maxSeqLen]);

                    NamedOnnxValue[] modelInputs =
                    [
                        NamedOnnxValue.CreateFromTensor("input_ids", inputIdsTensor),
                        NamedOnnxValue.CreateFromTensor("attention_mask", maskTensor)
                    ];

                    using var results = session.Run(modelInputs);
                    var logits = results[0].AsTensor<float>();
                    for (var b = 0; b < batchCount; b++)
                    {
                        var logit = logits.Dimensions.Length >= 2 ? logits[b, 0] : logits[b];
                        var prob = Sigmoid(logit);
                        var origIdx = encodedPairs[offset + b].OriginalIndex;
                        scores[origIdx] = new RerankScoreItem(origIdx, prob);
                    }
                }
                finally
                {
                    ArrayPool<long>.Shared.Return(inputIdsArr);
                    ArrayPool<long>.Shared.Return(maskArr);
                }
            }
        }

        // 按相关度降序排列（同分时按原索引稳定保序），绝不使用固定阈值过滤。
        Array.Sort(scores, static (a, b) =>
        {
            var cmp = b.Score.CompareTo(a.Score);
            return cmp != 0 ? cmp : a.Index.CompareTo(b.Index);
        });

        var topK = Math.Clamp(config.TopK, 1, scores.Length);
        if (topK < scores.Length)
        {
            var trimmed = new RerankScoreItem[topK];
            Array.Copy(scores, trimmed, topK);
            return Task.FromResult<IReadOnlyList<RerankScoreItem>?>(trimmed);
        }

        return Task.FromResult<IReadOnlyList<RerankScoreItem>?>(scores);
    }

    /// <summary>释放 ONNX 会话与词表以响应低内存回调，下次检索时按需延迟重建。</summary>
    public void ReleaseSession()
    {
        lock (_sync)
        {
            _session?.Dispose();
            _session = null;
            _tokenizer = null;
            _loadedModelDir = null;
            _verifiedSha256 = null;
        }
    }

    public void Dispose() => ReleaseSession();

    private bool TryEnsureLoadedLocked(string modelDir, string? expectedSha256)
    {
        var normalizedExpected = string.IsNullOrWhiteSpace(expectedSha256) ? null : expectedSha256.Trim();
        if (_session is not null
            && string.Equals(_loadedModelDir, modelDir, StringComparison.OrdinalIgnoreCase)
            && string.Equals(_verifiedSha256, normalizedExpected, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var onnxPath = Path.Combine(modelDir, "model.onnx");
        var spPath = Path.Combine(modelDir, "sentencepiece.bpe.model");
        if (!File.Exists(onnxPath) || !File.Exists(spPath))
        {
            return false;
        }

        if (normalizedExpected is not null && !RerankService.VerifyModelFileSha256(onnxPath, normalizedExpected))
        {
            return false;
        }

        _session?.Dispose();
        _session = null;
        _tokenizer = null;
        _loadedModelDir = null;
        _verifiedSha256 = null;

        using var sessionOptions = new SessionOptions();
        if (Environment.ProcessorCount > 12)
        {
            sessionOptions.IntraOpNumThreads = 6;
        }

        var newSession = new InferenceSession(onnxPath, sessionOptions);
        try
        {
            using var spStream = File.OpenRead(spPath);
            _tokenizer = SentencePieceTokenizer.Create(spStream, addBeginningOfSentence: false, addEndOfSentence: false);
            _session = newSession;
            _loadedModelDir = modelDir;
            _verifiedSha256 = normalizedExpected;
            return true;
        }
        catch
        {
            newSession.Dispose();
            throw;
        }
    }

    private static long[] BuildPairTokenIds(IReadOnlyList<int> queryRawIds, IReadOnlyList<int> docRawIds, int maxLen)
    {
        var qLen = queryRawIds.Count;
        var dLen = docRawIds.Count;
        var maxContent = Math.Max(2, maxLen - 4);

        // longest_first 截断，确保查询与长文档均衡保留核心语义。
        while (qLen + dLen > maxContent)
        {
            if (qLen > dLen)
            {
                qLen--;
            }
            else
            {
                dLen--;
            }
        }

        var ids = new long[qLen + dLen + 4];
        var pos = 0;
        ids[pos++] = BosTokenId;
        for (var i = 0; i < qLen; i++)
        {
            ids[pos++] = MapXlmRobertaTokenId(queryRawIds[i]);
        }

        ids[pos++] = EosTokenId;
        ids[pos++] = EosTokenId;
        for (var i = 0; i < dLen; i++)
        {
            ids[pos++] = MapXlmRobertaTokenId(docRawIds[i]);
        }

        ids[pos] = EosTokenId;
        return ids;
    }

    private static long MapXlmRobertaTokenId(int sentencePieceId) => sentencePieceId switch
    {
        0 => UnkTokenId,
        1 => BosTokenId,
        2 => EosTokenId,
        _ => sentencePieceId + 1L
    };

    private static double Sigmoid(float logit)
    {
        if (logit >= 0f)
        {
            var z = Math.Exp(-logit);
            return 1.0 / (1.0 + z);
        }
        else
        {
            var z = Math.Exp(logit);
            return z / (1.0 + z);
        }
    }
}
