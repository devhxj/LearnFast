using System.Text.Json;
using LearnFast.Contracts.App;
using LearnFast.Contracts.Course;
using LearnFast.Contracts.Ingest;
using LearnFast.Contracts.Serialization;
using LearnFast.Core.Abstractions;
using LearnFast.Core.Chunking;
using LearnFast.Infrastructure.Sqlite;

namespace LearnFast.Infrastructure.Retrieval;

/// <summary>
/// 课程级混合检索服务：切片（仅已确认页）→ 词法（FTS5/倒排）+ 可选向量（<c>sqlite-vec</c>）→ RRF → 可选重排。
/// </summary>
/// <remarks>
/// 降级路径（G7 基线）：嵌入不可用时自动走纯词法检索；重排不可用、超时或失败时按 RRF 融合原序返回，
/// 且重排分数绝不写入 <c>index.sqlite</c>。建索引期间始终在单个写事务内提交，异常即回滚保留旧索引。
/// </remarks>
public sealed class HybridRetrievalService : IRetrievalService
{
    private readonly ICourseRepository _repository;
    private readonly IEmbeddingClient _embeddingClient;
    private readonly EmbeddingRequestOptions _embeddingOptions;
    private readonly IRerankService _rerankService;
    private readonly bool _forceManagedInvertedIndex;

    public HybridRetrievalService(
        ICourseRepository repository,
        IEmbeddingClient embeddingClient,
        EmbeddingRequestOptions embeddingOptions,
        IRerankService rerankService,
        bool forceManagedInvertedIndex = false)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(embeddingClient);
        ArgumentNullException.ThrowIfNull(embeddingOptions);
        ArgumentNullException.ThrowIfNull(rerankService);

        _repository = repository;
        _embeddingClient = embeddingClient;
        _embeddingOptions = embeddingOptions;
        _rerankService = rerankService;
        _forceManagedInvertedIndex = forceManagedInvertedIndex;
    }

    public async Task<int> RebuildCourseIndexAsync(
        string courseId,
        IReadOnlyList<SourceManifestPayload> sources,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var embeddingEnabled = _embeddingClient.IsAvailable(_embeddingOptions);
        var maxChunkChars = string.Equals(_embeddingOptions.ProviderType, "online", StringComparison.OrdinalIgnoreCase) && embeddingEnabled
            ? DocumentChunker.OnlineMaxChunkChars
            : DocumentChunker.LocalMaxChunkChars;

        var (chunks, fingerprint) = DocumentChunker.BuildConfirmedChunks(sources, maxChunkChars);
        var records = new List<IndexChunkRecord>(chunks.Count);
        var embeddingDim = 0;
        var embeddingModel = "none";

        if (embeddingEnabled && chunks.Count > 0)
        {
            var docOptions = _embeddingOptions with { InputKind = EmbeddingInputKind.Document };
            const int batchSize = 16;
            for (var offset = 0; offset < chunks.Count; offset += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = Math.Min(batchSize, chunks.Count - offset);
                var slice = chunks.Skip(offset).Take(count).Select(c => c.Text).ToList();
                var batch = await _embeddingClient.EmbedAsync(slice, docOptions, cancellationToken).ConfigureAwait(false);
                if (batch is null || batch.Vectors.Count != count)
                {
                    // 嵌入批次中途失败时整体回退纯词法索引，避免索引内出现半残向量。
                    records.Clear();
                    embeddingDim = 0;
                    embeddingModel = "none";
                    embeddingEnabled = false;
                    break;
                }

                embeddingDim = batch.Dimensions;
                embeddingModel = batch.Model;
                for (var i = 0; i < count; i++)
                {
                    var ch = chunks[offset + i];
                    records.Add(new IndexChunkRecord(ch.ChunkId, ch.SourceId, ch.PageOrSegment, ch.LocatorJson, ch.HeadingPath, ch.Text, batch.Vectors[i]));
                }

                onProgress?.Invoke(Math.Min(offset + count, chunks.Count), chunks.Count);
            }
        }

        if (!embeddingEnabled)
        {
            records.Clear();
            foreach (var ch in chunks)
            {
                records.Add(new IndexChunkRecord(ch.ChunkId, ch.SourceId, ch.PageOrSegment, ch.LocatorJson, ch.HeadingPath, ch.Text));
            }

            onProgress?.Invoke(chunks.Count, chunks.Count);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var dbPath = Path.Combine(_repository.GetCourseDirectory(courseId), "index.sqlite");
        using var index = CourseSearchIndex.Open(dbPath, embeddingDim, _forceManagedInvertedIndex);
        index.RebuildAtomically(records, DocumentChunker.CurrentChunkerVersion, fingerprint, embeddingModel);
        return records.Count;
    }

    public async Task<IReadOnlyList<RetrievalHit>> SearchAsync(
        string courseId,
        string query,
        int topK = 8,
        int candidates = 30,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var clampedCandidates = Math.Clamp(candidates, 2, 40);
        var clampedTopK = Math.Clamp(topK, 1, Math.Min(20, clampedCandidates));

        var dbPath = Path.Combine(_repository.GetCourseDirectory(courseId), "index.sqlite");
        if (!File.Exists(dbPath))
        {
            return [];
        }

        float[]? queryEmbedding = null;
        var usedVector = false;
        var embeddingDim = 0;

        if (_embeddingClient.IsAvailable(_embeddingOptions))
        {
            var qOptions = _embeddingOptions with { InputKind = EmbeddingInputKind.Query };
            var emb = await _embeddingClient.EmbedAsync([query], qOptions, cancellationToken).ConfigureAwait(false);
            if (emb is { Vectors.Count: 1 } && emb.Dimensions > 0)
            {
                queryEmbedding = emb.Vectors[0];
                embeddingDim = emb.Dimensions;
            }
        }

        IReadOnlyList<SearchHit> rawHits;
        using (var index = CourseSearchIndex.Open(dbPath, embeddingDim, _forceManagedInvertedIndex, readOnly: true))
        {
            usedVector = queryEmbedding is not null && index.HasSqliteVec;
            rawHits = index.Search(query, usedVector ? queryEmbedding : null, topK: clampedCandidates, candidates: clampedCandidates);
        }

        if (rawHits.Count == 0)
        {
            return [];
        }

        var ordered = rawHits;
        var usedRerank = false;
        if (_rerankService.IsAvailable)
        {
            var docs = rawHits.Select(h => h.Text).ToList();
            var reranked = await _rerankService.ScoreAsync(query, docs, cancellationToken).ConfigureAwait(false);
            if (reranked is { Count: > 0 })
            {
                ordered = reranked
                    .Where(r => r.Index >= 0 && r.Index < rawHits.Count)
                    .OrderByDescending(r => r.Score)
                    .Select(r => rawHits[r.Index] with { Score = r.Score })
                    .ToList();
                usedRerank = true;
            }
        }

        return ordered
            .Take(clampedTopK)
            .Select(h => new RetrievalHit(
                h.ChunkId,
                h.SourceId,
                h.PageOrSegment,
                ParseLocator(h.LocatorJson),
                h.HeadingPath,
                h.Text,
                h.Score,
                usedVector,
                usedRerank))
            .ToList();
    }

    private static SourceLocatorPayload ParseLocator(string json)
    {
        try
        {
            return JsonSerializer.Deserialize(json, ContractsJsonContext.Default.SourceLocatorPayload)
                ?? new SourceLocatorPayload { Kind = "page" };
        }
        catch (JsonException)
        {
            return new SourceLocatorPayload { Kind = "page" };
        }
    }
}
