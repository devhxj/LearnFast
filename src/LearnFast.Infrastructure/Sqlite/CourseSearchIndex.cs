using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using LearnFast.Core.Chunking;
using Microsoft.Data.Sqlite;

namespace LearnFast.Infrastructure.Sqlite;

/// <summary>写入检索索引的单条资料片段。</summary>
public sealed record IndexChunkRecord(
    string ChunkId,
    string SourceId,
    string PageOrSegment,
    string LocatorJson,
    string HeadingPath,
    string Text,
    float[]? Embedding = null);

/// <summary>检索命中的片段与得分。</summary>
public sealed record SearchHit(
    string ChunkId,
    string SourceId,
    string PageOrSegment,
    string LocatorJson,
    string HeadingPath,
    string Text,
    double Score);

/// <summary>
/// 每门课独立的 <c>index.sqlite</c> 混合检索引擎（V9）。
/// </summary>
/// <remarks>
/// 优先使用 SQLite <c>FTS5</c>；若运行环境未启用 FTS5，则自动切换至纯托管分词写入的 <c>inverted_postings</c> 表。
/// 向量列使用 <c>sqlite-vec</c>；嵌入不可用时自动降级为纯词法检索。
/// 重建索引始终在单个事务内提交，异常或取消时整事务回滚以保留旧索引。
/// </remarks>
public sealed class CourseSearchIndex : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly bool _hasFts5;
    private readonly bool _hasSqliteVec;
    private readonly int _embeddingDim;

    private CourseSearchIndex(SqliteConnection connection, bool hasFts5, bool hasSqliteVec, int embeddingDim)
    {
        _connection = connection;
        _hasFts5 = hasFts5;
        _hasSqliteVec = hasSqliteVec;
        _embeddingDim = embeddingDim;
    }

    public bool HasFts5 => _hasFts5;
    public bool HasSqliteVec => _hasSqliteVec;

    private static readonly Lock NativeProbeLock = new();
    private static bool _vecPathProbed;
    private static string? _cachedVecExtensionPath;

    public static CourseSearchIndex Open(string dbPath, int embeddingDim = 0, bool forceManagedInvertedIndex = false, bool readOnly = false)
    {
        var dir = Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = dbPath,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            Pooling = false
        }.ToString());

        try
        {
            conn.Open();
            using (var pragma = conn.CreateCommand())
            {
                pragma.CommandText = readOnly
                    ? "PRAGMA busy_timeout=5000;"
                    : "PRAGMA busy_timeout=5000; PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
                pragma.ExecuteNonQuery();
            }

            var hasFts5 = !forceManagedInvertedIndex && (readOnly ? HasExistingTable(conn, "chunks_fts") : ProbeFts5(conn));
            var hasVec = embeddingDim > 0 && TryLoadSqliteVec(conn);
            if (readOnly && hasVec)
            {
                // 只读查询时：仅当既有索引实际包含 chunk_vectors 且维度一致时才启用向量分支，避免先词法建库、后开嵌入触发缺表异常。
                var storedDim = TryReadMeta(conn, "embedding_dim");
                hasVec = HasExistingTable(conn, "chunk_vectors")
                    && string.Equals(storedDim, embeddingDim.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal);
            }

            var index = new CourseSearchIndex(conn, hasFts5, hasVec, embeddingDim);
            if (!readOnly)
            {
                index.EnsureSchema();
            }

            return index;
        }
        catch
        {
            conn.Dispose();
            throw;
        }
    }

    public string? GetMeta(string key)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT value FROM index_meta WHERE key = $k;";
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void RebuildAtomically(
        IReadOnlyList<IndexChunkRecord> chunks,
        string chunkerVersion,
        string sourcesFingerprint,
        string embeddingModel = "none",
        bool simulateFailureBeforeCommit = false,
        string? embeddingProfile = null)
    {
        using var tx = _connection.BeginTransaction();
        try
        {
            Exec("DELETE FROM chunks;", tx);
            Exec("DELETE FROM inverted_postings;", tx);
            if (_hasFts5)
            {
                Exec("DELETE FROM chunks_fts;", tx);
            }

            if (_hasSqliteVec)
            {
                // 若向量维度变化（如切换嵌入模型），先重建 vec0 虚拟表避免维度不匹配报错。
                var prevDim = GetMeta("embedding_dim");
                if (!string.Equals(prevDim, _embeddingDim.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.Ordinal))
                {
                    Exec("DROP TABLE IF EXISTS chunk_vectors;", tx);
                    Exec($"CREATE VIRTUAL TABLE chunk_vectors USING vec0(chunk_id TEXT PRIMARY KEY, embedding float[{_embeddingDim}]);", tx);
                }
                else
                {
                    Exec("DELETE FROM chunk_vectors;", tx);
                }
            }

            using var insertChunk = _connection.CreateCommand();
            insertChunk.Transaction = tx;
            insertChunk.CommandText = """
                INSERT INTO chunks (chunk_id, source_id, page_or_segment, locator_json, heading_path, normalized_text, token_count)
                VALUES ($id, $src, $page, $loc, $head, $txt, $cnt);
                """;
            var pId = insertChunk.Parameters.Add("$id", SqliteType.Text);
            var pSrc = insertChunk.Parameters.Add("$src", SqliteType.Text);
            var pPage = insertChunk.Parameters.Add("$page", SqliteType.Text);
            var pLoc = insertChunk.Parameters.Add("$loc", SqliteType.Text);
            var pHead = insertChunk.Parameters.Add("$head", SqliteType.Text);
            var pTxt = insertChunk.Parameters.Add("$txt", SqliteType.Text);
            var pCnt = insertChunk.Parameters.Add("$cnt", SqliteType.Integer);

            using var insertPosting = _connection.CreateCommand();
            insertPosting.Transaction = tx;
            insertPosting.CommandText = "INSERT INTO inverted_postings (term, chunk_id, tf) VALUES ($term, $cid, $tf);";
            var tTerm = insertPosting.Parameters.Add("$term", SqliteType.Text);
            var tCid = insertPosting.Parameters.Add("$cid", SqliteType.Text);
            var tTf = insertPosting.Parameters.Add("$tf", SqliteType.Integer);

            using var insertFts = _hasFts5 ? _connection.CreateCommand() : null;
            SqliteParameter? fId = null;
            SqliteParameter? fBody = null;
            if (insertFts is not null)
            {
                insertFts.Transaction = tx;
                insertFts.CommandText = "INSERT INTO chunks_fts (chunk_id, tokenized_text) VALUES ($id, $body);";
                fId = insertFts.Parameters.Add("$id", SqliteType.Text);
                fBody = insertFts.Parameters.Add("$body", SqliteType.Text);
            }

            using var insertVec = _hasSqliteVec ? _connection.CreateCommand() : null;
            SqliteParameter? vId = null;
            SqliteParameter? vBlob = null;
            if (insertVec is not null)
            {
                insertVec.Transaction = tx;
                insertVec.CommandText = "INSERT INTO chunk_vectors (chunk_id, embedding) VALUES ($id, $emb);";
                vId = insertVec.Parameters.Add("$id", SqliteType.Text);
                vBlob = insertVec.Parameters.Add("$emb", SqliteType.Blob);
            }

            var termFreqs = new Dictionary<string, int>(StringComparer.Ordinal);
            var vecBuffer = _hasSqliteVec && _embeddingDim > 0 ? new byte[_embeddingDim * sizeof(float)] : null;

            foreach (var chunk in chunks)
            {
                var tokens = LexicalTokenizer.Tokenize(chunk.Text);

                pId.Value = chunk.ChunkId;
                pSrc.Value = chunk.SourceId;
                pPage.Value = chunk.PageOrSegment;
                pLoc.Value = chunk.LocatorJson;
                pHead.Value = chunk.HeadingPath;
                pTxt.Value = chunk.Text;
                pCnt.Value = tokens.Count;
                insertChunk.ExecuteNonQuery();

                if (tokens.Count > 0)
                {
                    if (_hasFts5 && insertFts is not null && fId is not null && fBody is not null)
                    {
                        fId.Value = chunk.ChunkId;
                        fBody.Value = string.Join(' ', tokens);
                        insertFts.ExecuteNonQuery();
                    }

                    termFreqs.Clear();
                    for (var i = 0; i < tokens.Count; i++)
                    {
                        ref var tf = ref CollectionsMarshal.GetValueRefOrAddDefault(termFreqs, tokens[i], out _);
                        tf++;
                    }

                    foreach (var (term, tf) in termFreqs)
                    {
                        tTerm.Value = term;
                        tCid.Value = chunk.ChunkId;
                        tTf.Value = tf;
                        insertPosting.ExecuteNonQuery();
                    }
                }

                if (_hasSqliteVec && chunk.Embedding is { Length: > 0 } emb && emb.Length == _embeddingDim
                    && insertVec is not null && vId is not null && vBlob is not null && vecBuffer is not null)
                {
                    MemoryMarshal.AsBytes(emb.AsSpan()).CopyTo(vecBuffer);
                    vId.Value = chunk.ChunkId;
                    vBlob.Value = vecBuffer;
                    insertVec.ExecuteNonQuery();
                }
            }

            UpsertMeta("chunker_version", chunkerVersion, tx);
            UpsertMeta("sources_fingerprint", sourcesFingerprint, tx);
            UpsertMeta("embedding_model", embeddingModel, tx);
            UpsertMeta("embedding_profile", embeddingProfile ?? "", tx);
            UpsertMeta("embedding_dim", _embeddingDim.ToString(System.Globalization.CultureInfo.InvariantCulture), tx);
            UpsertMeta("built_at_utc", DateTimeOffset.UtcNow.ToString("O"), tx);

            if (simulateFailureBeforeCommit)
            {
                throw new InvalidOperationException("模拟事务提交前故障，验证旧索引回滚。");
            }

            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    public IReadOnlyList<SearchHit> Search(string query, float[]? queryEmbedding = null, int topK = 8, int candidates = 30)
    {
        var queryTokens = LexicalTokenizer.Tokenize(query);
        var lexicalRank = SearchLexical(queryTokens, candidates);

        var rankedLists = new List<IReadOnlyList<string>> { lexicalRank };
        if (_hasSqliteVec && queryEmbedding is { Length: > 0 } qEmb && qEmb.Length == _embeddingDim)
        {
            var vecRank = SearchVector(qEmb, candidates);
            if (vecRank.Count > 0)
            {
                rankedLists.Add(vecRank);
            }
        }

        var fused = LexicalTokenizer.ReciprocalRankFusion(rankedLists, topN: topK);
        if (fused.Count == 0)
        {
            return [];
        }

        // 单次批量 IN 查询取回全部命中片段，消除 N+1 SQLite 往返开销，随后按 RRF 融合序回填。
        using var cmd = _connection.CreateCommand();
        var inClause = new StringBuilder(fused.Count * 6);
        for (var i = 0; i < fused.Count; i++)
        {
            if (i > 0) inClause.Append(',');
            var pName = $"$id{i}";
            inClause.Append(pName);
            cmd.Parameters.AddWithValue(pName, fused[i].Id);
        }

        cmd.CommandText = $"SELECT chunk_id, source_id, page_or_segment, locator_json, heading_path, normalized_text FROM chunks WHERE chunk_id IN ({inClause});";

        var fetched = new Dictionary<string, (string SourceId, string PageOrSegment, string LocatorJson, string HeadingPath, string Text)>(fused.Count, StringComparer.Ordinal);
        using (var reader = cmd.ExecuteReader())
        {
            while (reader.Read())
            {
                fetched[reader.GetString(0)] = (
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5));
            }
        }

        var hits = new List<SearchHit>(fetched.Count);
        for (var i = 0; i < fused.Count; i++)
        {
            var (id, score) = fused[i];
            if (fetched.TryGetValue(id, out var row))
            {
                hits.Add(new SearchHit(id, row.SourceId, row.PageOrSegment, row.LocatorJson, row.HeadingPath, row.Text, score));
            }
        }

        return hits;
    }

    public int CountChunks()
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM chunks;";
        return Convert.ToInt32(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
    }

    public void Dispose() => _connection.Dispose();

    private IReadOnlyList<string> SearchLexical(IReadOnlyList<string> queryTokens, int limit)
    {
        if (queryTokens.Count == 0)
        {
            return [];
        }

        var seenTerms = new HashSet<string>(16, StringComparer.Ordinal);
        var distinct = new List<string>(Math.Min(16, queryTokens.Count));
        for (var i = 0; i < queryTokens.Count && distinct.Count < 16; i++)
        {
            var tok = queryTokens[i];
            if (seenTerms.Add(tok))
            {
                distinct.Add(tok);
            }
        }

        if (_hasFts5)
        {
            // 优先使用 FTS5 BM25；所有词元经双引号转义，避免 LaTeX 反斜杠或用户输入符号触发 FTS5 语法错误。
            var ftsQueryBuilder = new StringBuilder(distinct.Count * 12);
            for (var i = 0; i < distinct.Count; i++)
            {
                if (i > 0) ftsQueryBuilder.Append(" OR ");
                ftsQueryBuilder.Append('"');
                var term = distinct[i];
                if (term.Contains('"'))
                {
                    ftsQueryBuilder.Append(term.Replace("\"", "\"\"", StringComparison.Ordinal));
                }
                else
                {
                    ftsQueryBuilder.Append(term);
                }

                ftsQueryBuilder.Append('"');
            }

            var ftsQuery = ftsQueryBuilder.ToString();
            try
            {
                using var ftsCmd = _connection.CreateCommand();
                ftsCmd.CommandText = """
                    SELECT chunk_id
                    FROM chunks_fts
                    WHERE chunks_fts MATCH $q
                    ORDER BY bm25(chunks_fts), chunk_id ASC
                    LIMIT $lim;
                    """;
                ftsCmd.Parameters.AddWithValue("$q", ftsQuery);
                ftsCmd.Parameters.AddWithValue("$lim", limit);

                var ftsIds = new List<string>();
                using var ftsReader = ftsCmd.ExecuteReader();
                while (ftsReader.Read())
                {
                    ftsIds.Add(ftsReader.GetString(0));
                }

                return ftsIds;
            }
            catch (SqliteException)
            {
                // 若 FTS5 虚拟表缺失（如历史库切换），自动退回纯托管倒排表。
            }
        }

        using var cmd = _connection.CreateCommand();
        var paramNames = new List<string>(distinct.Count);
        for (var i = 0; i < distinct.Count; i++)
        {
            var pname = $"$t{i}";
            paramNames.Add(pname);
            cmd.Parameters.AddWithValue(pname, distinct[i]);
        }

        cmd.Parameters.AddWithValue("$lim", limit);
        cmd.CommandText = $"""
            SELECT chunk_id, SUM(tf) AS score
            FROM inverted_postings
            WHERE term IN ({string.Join(',', paramNames)})
            GROUP BY chunk_id
            ORDER BY score DESC, chunk_id ASC
            LIMIT $lim;
            """;

        var ids = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private IReadOnlyList<string> SearchVector(float[] queryEmbedding, int limit)
    {
        using var cmd = _connection.CreateCommand();
        cmd.CommandText = """
            SELECT chunk_id
            FROM chunk_vectors
            WHERE embedding MATCH $q AND k = $k
            ORDER BY distance ASC;
            """;
        cmd.Parameters.Add("$q", SqliteType.Blob).Value = MemoryMarshal.AsBytes(queryEmbedding.AsSpan()).ToArray();
        cmd.Parameters.AddWithValue("$k", limit);

        var ids = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    private void EnsureSchema()
    {
        Exec("""
            CREATE TABLE IF NOT EXISTS index_meta (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS chunks (
                chunk_id TEXT PRIMARY KEY,
                source_id TEXT NOT NULL,
                page_or_segment TEXT NOT NULL,
                locator_json TEXT NOT NULL,
                heading_path TEXT NOT NULL,
                normalized_text TEXT NOT NULL,
                token_count INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS inverted_postings (
                term TEXT NOT NULL,
                chunk_id TEXT NOT NULL,
                tf INTEGER NOT NULL,
                PRIMARY KEY (term, chunk_id)
            );
            CREATE INDEX IF NOT EXISTS idx_postings_term ON inverted_postings(term);
            """);

        if (_hasFts5)
        {
            Exec("CREATE VIRTUAL TABLE IF NOT EXISTS chunks_fts USING fts5(chunk_id UNINDEXED, tokenized_text);");
        }

        if (_hasSqliteVec)
        {
            Exec($"CREATE VIRTUAL TABLE IF NOT EXISTS chunk_vectors USING vec0(chunk_id TEXT PRIMARY KEY, embedding float[{_embeddingDim}]);");
        }
    }

    private void UpsertMeta(string key, string value, SqliteTransaction tx)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            INSERT INTO index_meta (key, value) VALUES ($k, $v)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    private void Exec(string sql, SqliteTransaction? tx = null)
    {
        using var cmd = _connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static bool ProbeFts5(SqliteConnection conn)
    {
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "CREATE VIRTUAL TABLE temp._fts5_probe USING fts5(x); DROP TABLE temp._fts5_probe;";
            cmd.ExecuteNonQuery();
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static string? TryReadMeta(SqliteConnection conn, string key)
    {
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT value FROM index_meta WHERE key = $k LIMIT 1;";
            cmd.Parameters.AddWithValue("$k", key);
            return cmd.ExecuteScalar() as string;
        }
        catch (SqliteException)
        {
            return null;
        }
    }

    private static bool HasExistingTable(SqliteConnection conn, string tableName)
    {
        try
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT 1 FROM sqlite_master WHERE name = $name LIMIT 1;";
            cmd.Parameters.AddWithValue("$name", tableName);
            return cmd.ExecuteScalar() is not null;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    private static bool TryLoadSqliteVec(SqliteConnection conn)
    {
        try
        {
            conn.EnableExtensions(true);
            var resolved = ResolveCachedVecExtensionPath();
            if (resolved is not null)
            {
                conn.LoadExtension(resolved);
                return true;
            }

            foreach (var name in new[] { "vec0", "sqlite_vec", "vec0.dll" })
            {
                try
                {
                    conn.LoadExtension(name);
                    return true;
                }
                catch
                {
                    // 忽略加载失败，自动降级为纯词法检索。
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>仅探测程序集根目录与当前平台 <c>runtimes/&lt;rid&gt;/native</c> 固定路径并缓存，避免每次检索递归扫描目录与 DLL 劫持风险。</summary>
    private static string? ResolveCachedVecExtensionPath()
    {
        if (Volatile.Read(ref _vecPathProbed))
        {
            return _cachedVecExtensionPath;
        }

        lock (NativeProbeLock)
        {
            if (_vecPathProbed)
            {
                return _cachedVecExtensionPath;
            }

            var baseDir = AppContext.BaseDirectory;
            var rid = RuntimeInformation.RuntimeIdentifier;
            var fileNames = OperatingSystem.IsWindows()
                ? new[] { "vec0.dll" }
                : OperatingSystem.IsMacOS()
                    ? new[] { "vec0.dylib", "libvec0.dylib" }
                    : new[] { "vec0.so", "libvec0.so" };

            var candidateDirs = new[]
            {
                baseDir,
                Path.Combine(baseDir, "runtimes", rid, "native"),
                Path.Combine(baseDir, "runtimes", OperatingSystem.IsWindows() ? "win-x64" : "linux-x64", "native")
            };

            foreach (var dir in candidateDirs.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                foreach (var file in fileNames)
                {
                    var full = Path.Combine(dir, file);
                    if (File.Exists(full))
                    {
                        _cachedVecExtensionPath = full;
                        Volatile.Write(ref _vecPathProbed, true);
                        return full;
                    }
                }
            }

            Volatile.Write(ref _vecPathProbed, true);
            return null;
        }
    }
}
