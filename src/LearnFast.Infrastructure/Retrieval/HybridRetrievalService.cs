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
    private readonly Func<EmbeddingRequestOptions> _embeddingOptionsProvider;
    private readonly IRerankService _rerankService;
    private readonly bool _forceManagedInvertedIndex;

    public HybridRetrievalService(
        ICourseRepository repository,
        IEmbeddingClient embeddingClient,
        EmbeddingRequestOptions embeddingOptions,
        IRerankService rerankService,
        bool forceManagedInvertedIndex = false)
        : this(
            repository,
            embeddingClient,
            () => embeddingOptions ?? throw new ArgumentNullException(nameof(embeddingOptions)),
            rerankService,
            forceManagedInvertedIndex)
    {
        ArgumentNullException.ThrowIfNull(embeddingOptions);
    }

    public HybridRetrievalService(
        ICourseRepository repository,
        IEmbeddingClient embeddingClient,
        Func<EmbeddingRequestOptions> embeddingOptionsProvider,
        IRerankService rerankService,
        bool forceManagedInvertedIndex = false)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(embeddingClient);
        ArgumentNullException.ThrowIfNull(embeddingOptionsProvider);
        ArgumentNullException.ThrowIfNull(rerankService);

        _repository = repository;
        _embeddingClient = embeddingClient;
        _embeddingOptionsProvider = embeddingOptionsProvider;
        _rerankService = rerankService;
        _forceManagedInvertedIndex = forceManagedInvertedIndex;
    }

    /// <summary>同维度的不同模型不共享向量空间。只存非密钥配置的指纹，避免将端点和本地路径写进索引。</summary>
    private static string Profile(EmbeddingRequestOptions options)
    {
        var settings = new[] { options.ProviderType, options.Model, options.Normalize.ToString(),
            options.ProviderType == "local" ? options.LocalModelDir : options.Endpoint?.TrimEnd('/'),
            options.MaxSequenceLength.ToString(System.Globalization.CultureInfo.InvariantCulture), options.QueryPrefix };
        var key = System.Text.Encoding.UTF8.GetBytes(string.Join("\0", settings));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(key));
    }

    public async Task<int> RebuildCourseIndexAsync(
        string courseId,
        IReadOnlyList<SourceManifestPayload> sources,
        Action<int, int>? onProgress = null,
        CancellationToken cancellationToken = default)
    {
        var embeddingOptions = _embeddingOptionsProvider();
        var embeddingEnabled = _embeddingClient.IsAvailable(embeddingOptions);
        var maxChunkChars = string.Equals(embeddingOptions.ProviderType, "online", StringComparison.OrdinalIgnoreCase) && embeddingEnabled
            ? DocumentChunker.OnlineMaxChunkChars
            : DocumentChunker.LocalMaxChunkChars;

        var (chunks, fingerprint) = DocumentChunker.BuildConfirmedChunks(sources, maxChunkChars);
        var records = new List<IndexChunkRecord>(chunks.Count);
        var embeddingDim = 0;
        var embeddingModel = "none";

        if (embeddingEnabled && chunks.Count > 0)
        {
            var docOptions = embeddingOptions with { InputKind = EmbeddingInputKind.Document };
            const int batchSize = 16;
            var slice = new List<string>(batchSize);
            for (var offset = 0; offset < chunks.Count; offset += batchSize)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var count = Math.Min(batchSize, chunks.Count - offset);
                slice.Clear();
                for (var i = 0; i < count; i++)
                {
                    slice.Add(chunks[offset + i].Text);
                }

                var batch = await _embeddingClient.EmbedAsync(slice, docOptions, cancellationToken).ConfigureAwait(false);
                if (batch is null || !batch.IsComplete(count) ||
                    (offset > 0 && (embeddingDim != batch.Dimensions || embeddingModel != batch.Model)))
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
            for (var i = 0; i < chunks.Count; i++)
            {
                var ch = chunks[i];
                records.Add(new IndexChunkRecord(ch.ChunkId, ch.SourceId, ch.PageOrSegment, ch.LocatorJson, ch.HeadingPath, ch.Text));
            }

            onProgress?.Invoke(chunks.Count, chunks.Count);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var dbPath = Path.Combine(_repository.GetCourseDirectory(courseId), "index.sqlite");
        using var index = CourseSearchIndex.Open(dbPath, embeddingDim, _forceManagedInvertedIndex);
        index.RebuildAtomically(records, DocumentChunker.CurrentChunkerVersion, fingerprint, embeddingModel,
            embeddingProfile: embeddingDim > 0 ? Profile(embeddingOptions) : null);
        return records.Count;
    }

    public async Task<IReadOnlyList<RetrievalHit>> SearchAsync(
        string courseId,
        string query,
        int topK = int.MaxValue,
        int candidates = int.MaxValue,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var (clampedCandidates, clampedTopK, _) = _rerankService.Window.Limit(candidates, topK);

        var dbPath = Path.Combine(_repository.GetCourseDirectory(courseId), "index.sqlite");
        if (!File.Exists(dbPath))
        {
            return [];
        }

        var embeddingOptions = _embeddingOptionsProvider();
        float[]? queryEmbedding = null;
        var usedVector = false;
        var embeddingDim = 0;

        // 词法索引和尚未重建的旧配置无需向在线服务发送查询。
        var profile = Profile(embeddingOptions);
        string? embeddingModel = null;
        if (_embeddingClient.IsAvailable(embeddingOptions) && HasProfile())
        {
            var qOptions = embeddingOptions with { InputKind = EmbeddingInputKind.Query };
            var emb = await _embeddingClient.EmbedAsync([query], qOptions, cancellationToken).ConfigureAwait(false);
            if (emb?.IsComplete(1) == true)
            {
                queryEmbedding = emb.Vectors[0];
                embeddingModel = emb.Model;
                embeddingDim = emb.Dimensions;
            }
        }

        bool HasProfile()
        {
            using var db = CourseSearchIndex.Open(dbPath, readOnly: true);
            return db.GetMeta("embedding_profile") == profile;
        }

        IReadOnlyList<SearchHit> rawHits;
        using (var index = CourseSearchIndex.Open(dbPath, embeddingDim, _forceManagedInvertedIndex, readOnly: true))
        {
            // 查询嵌入等待期间可发生重建，须在真正使用向量时重新核对批次模型和配置。
            usedVector = queryEmbedding is not null && index.HasSqliteVec &&
                index.GetMeta("embedding_model") == embeddingModel && index.GetMeta("embedding_profile") == profile;
            rawHits = index.Search(query, usedVector ? queryEmbedding : null, topK: clampedCandidates, candidates: clampedCandidates);
        }

        var current = await VerifyHitsAsync(courseId, rawHits, usedVector, cancellationToken).ConfigureAwait(false);
        if (current.Count == 0) return [];

        if (_rerankService.IsAvailable)
        {
            var docs = current.Select(h => h.Text).ToArray();
            var reranked = await _rerankService.ScoreAsync(query, docs, cancellationToken).ConfigureAwait(false);
            if (reranked is { Count: > 0 })
            {
                var ordered = reranked.Where(item => item.Index >= 0 && item.Index < current.Count && double.IsFinite(item.Score))
                    .OrderByDescending(item => item.Score).DistinctBy(item => item.Index)
                    .Select(item => current[item.Index] with { Score = item.Score, UsedRerank = true })
                    .Take(clampedTopK).ToList();
                if (ordered.Count > 0) return ordered;
            }
        }
        return current.Take(clampedTopK).ToList();
    }

    /// <summary>索引只是候选缓存。在任何重排服务读到正文之前，用本次查询的资料清单核实定位、确认态和摘录。</summary>
    private async Task<List<RetrievalHit>> VerifyHitsAsync(string courseId, IReadOnlyList<SearchHit> hits,
        bool usedVector, CancellationToken cancellationToken)
    {
        var sources = new Dictionary<string, SourceManifestPayload?>(StringComparer.Ordinal);
        var result = new List<RetrievalHit>(hits.Count);
        foreach (var hit in hits)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!sources.TryGetValue(hit.SourceId, out var source))
            {
                try
                {
                    source = await _repository.LoadSourceAsync(courseId, hit.SourceId, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException
                    or ArgumentException or InvalidOperationException or JsonException)
                {
                    // 删除、迁移或损坏一份资料，只让它自己的旧候选失效。
                    source = null;
                }
                sources[hit.SourceId] = source;
            }
            if (source is null || SourceEvidence.Resolve(source, ParseLocator(hit.LocatorJson), hit.PageOrSegment,
                hit.Text, cancellationToken) is not { } page) continue;
            result.Add(new(hit.ChunkId, hit.SourceId, page.PageOrSegment, page.Locator, page.HeadingPath, hit.Text,
                hit.Score, usedVector, false) { CourseId = courseId });
        }
        return result;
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
