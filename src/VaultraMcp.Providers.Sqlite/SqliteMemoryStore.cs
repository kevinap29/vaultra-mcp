using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Search;
using VaultraMcp.Core.Data;

namespace VaultraMcp.Providers.Sqlite;

/// <summary>
/// Default zero-dependency SQLite <see cref="IMemoryStore"/> supporting Hybrid RRF
/// (FTS5 BM25 lexical + little-endian float32 BLOB vector cosine similarity),
/// multi-namespace isolation, and lightweight directed memory links.
/// </summary>
public sealed class SqliteMemoryStore : IMemoryStore, IDisposable
{
    public const string EmbeddedSqlResourceName = "VaultraMcp.Providers.Sqlite.Sql.002_init_sqlite_store.sql";
    public const string MigrationFileName = "002_init_sqlite_store.sql";
    private const string PragmaSql = "PRAGMA busy_timeout = 5000; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON;";
    private const string SliceOffsetPrefix = "slice:";

    private readonly VaultraOptions _rootOptions;
    private readonly SqliteStorageOptions _sqliteOptions;
    private readonly ILogger<SqliteMemoryStore> _logger;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _ensuredNamespaces = new(StringComparer.Ordinal);
    private volatile bool _initialized;
    private volatile bool _disposed;

    public SqliteMemoryStore(
        IOptions<VaultraOptions> options,
        ILogger<SqliteMemoryStore> logger)
    {
        _rootOptions = options.Value;
        _sqliteOptions = _rootOptions.Storage.Sqlite;
        _logger = logger;
        var dbPath = string.IsNullOrWhiteSpace(_sqliteOptions.DbPath)
            ? "data/vaultra-store.db"
            : _sqliteOptions.DbPath.Trim();
        _connectionString = $"Data Source={dbPath};Mode=ReadWriteCreate";
    }

    public string ProviderId => VaultraConstants.StorageProviders.Sqlite;

    public MemoryStoreCapabilities Capabilities { get; } = new(
        SupportsVectorSearch: true,
        SupportsFullTextSearch: true,
        SupportsHybridSearch: true,
        SupportsMultipleNamespaces: true,
        SupportsMarkdownSource: false,
        SupportsLinks: true,
        RequiresUuidIds: false,
        LegacyQdrantFlatCompatible: false);

    public async Task<StoreHealthDto> CheckHealthAsync(CancellationToken ct = default)
    {
        try
        {
            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode;";
            var mode = (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))?.ToString() ?? "unknown";
            return new StoreHealthDto(true, $"Connected (SQLite {mode.ToUpperInvariant()})", _sqliteOptions.DbPath);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "SQLite memory store health check failed.");
            return new StoreHealthDto(false, "SQLite store unavailable.");
        }
    }

    public async Task<IReadOnlyList<MemoryNamespaceInfo>> ListNamespacesAsync(CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);

        var counts = new Dictionary<string, (long Count, int? VectorSize)>(StringComparer.Ordinal);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT m.namespace,
                       COUNT(*) AS mem_count,
                       MAX(v.dimensions) AS vec_dims
                FROM memories m
                LEFT JOIN memory_vectors v
                       ON v.namespace = m.namespace AND v.memory_id = m.id
                GROUP BY m.namespace
                ORDER BY m.namespace ASC;
                """;
            await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var ns = reader.GetString(0);
                var count = reader.GetInt64(1);
                int? dims = reader.IsDBNull(2) ? null : reader.GetInt32(2);
                counts[ns] = (count, dims);
            }
        }

        var defaultNs = _rootOptions.Storage.GetEffectiveDefaultNamespace();
        if (!counts.ContainsKey(defaultNs))
        {
            counts[defaultNs] = (0, null);
        }

        foreach (var ensuredNs in _ensuredNamespaces.Keys)
        {
            if (!counts.ContainsKey(ensuredNs))
            {
                counts[ensuredNs] = (0, null);
            }
        }

        return counts
            .OrderBy(kv => !string.Equals(kv.Key, defaultNs, StringComparison.Ordinal))
            .ThenBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => new MemoryNamespaceInfo(
                Name: kv.Key,
                Mode: VaultraConstants.NamespaceModeFull,
                Count: kv.Value.Count,
                VectorSize: kv.Value.VectorSize,
                VectorDistance: VaultraConstants.DefaultVectorDistance,
                VectorName: null,
                Status: "green",
                ProviderId: ProviderId,
                Badge: "SQLite Hybrid"))
            .ToArray();
    }

    public async Task<MemoryNamespaceInfo?> GetNamespaceInfoAsync(string namespaceName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(namespaceName))
        {
            return null;
        }

        var trimmed = namespaceName.Trim();
        var list = await ListNamespacesAsync(ct).ConfigureAwait(false);
        return list.FirstOrDefault(n => string.Equals(n.Name, trimmed, StringComparison.Ordinal));
    }

    public async Task EnsureNamespaceAsync(string namespaceName, int? vectorDimensions, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(namespaceName))
        {
            _ensuredNamespaces.TryAdd(namespaceName.Trim(), 0);
        }
    }

    public async Task<IReadOnlyList<MemoryRecord>> SearchAsync(MemorySearchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        var ns = string.IsNullOrWhiteSpace(request.Namespace)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();
        var limit = Math.Clamp(request.Limit, 1, 100);
        var mode = string.IsNullOrWhiteSpace(request.SearchMode)
            ? VaultraConstants.SearchModes.Auto
            : request.SearchMode.Trim().ToLowerInvariant();
        var hasVector = request.QueryVector is { Length: > 0 };

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);

        if (mode == VaultraConstants.SearchModes.Lexical ||
            (mode is VaultraConstants.SearchModes.Auto or VaultraConstants.SearchModes.Hybrid && !hasVector))
        {
            return await SearchLexicalAsync(conn, ns, request.QueryText, request.Category, request.RepoName, request.IncludeGlobal, limit, ct)
                .ConfigureAwait(false);
        }

        if (mode == VaultraConstants.SearchModes.Semantic)
        {
            if (!hasVector)
            {
                return [];
            }

            return await SearchVectorAsync(conn, ns, request.QueryVector!, request.Category, request.RepoName, request.IncludeGlobal, limit, request.MinScore, ct)
                .ConfigureAwait(false);
        }

        // Hybrid RRF: combine vector similarity candidates + FTS5 BM25 lexical candidates
        var candidateLimit = Math.Max(limit * 4, 40);
        var vectorRecords = await SearchVectorAsync(
            conn,
            ns,
            request.QueryVector!,
            request.Category,
            request.RepoName,
            request.IncludeGlobal,
            candidateLimit,
            minScore: 0.0001f,
            ct).ConfigureAwait(false);

        var lexicalRecords = await SearchLexicalAsync(
            conn,
            ns,
            request.QueryText,
            request.Category,
            request.RepoName,
            request.IncludeGlobal,
            candidateLimit,
            ct).ConfigureAwait(false);

        var recordMap = new Dictionary<string, MemoryRecord>(StringComparer.Ordinal);
        foreach (var rec in vectorRecords)
        {
            recordMap[rec.Id] = rec;
        }

        foreach (var rec in lexicalRecords)
        {
            recordMap.TryAdd(rec.Id, rec);
        }

        var vectorRanked = vectorRecords.Select(r => new RankedCandidate(r.Id, r.Score ?? 0.0)).ToArray();
        var lexicalRanked = lexicalRecords.Select(r => new RankedCandidate(r.Id, r.Score ?? 0.0)).ToArray();

        var fused = HybridRrfRanker.Fuse(
            vectorRanked,
            lexicalRanked,
            _sqliteOptions.HybridVectorWeight,
            _sqliteOptions.HybridLexicalWeight,
            HybridRrfRanker.DefaultRrfK,
            limit);

        var results = new List<MemoryRecord>(fused.Count);
        foreach (var candidate in fused)
        {
            if (recordMap.TryGetValue(candidate.Id, out var rec))
            {
                results.Add(rec with { Score = candidate.Score });
            }
        }

        return results;
    }

    public async Task<MemoryBrowseResult> BrowseAsync(MemoryBrowseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        var ns = string.IsNullOrWhiteSpace(request.Namespace)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();
        var limit = Math.Clamp(request.Limit, 1, 100);
        var startIndex = ParseOffset(request.Offset);

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();

        var where = new StringBuilder("WHERE m.namespace = @ns");
        cmd.Parameters.AddWithValue("@ns", ns);
        AppendCategoryAndRepoFilters(where, cmd, request.Category, request.RepoName, request.IncludeGlobal);

        var queryText = request.QueryText?.Trim();
        if (!string.IsNullOrWhiteSpace(queryText))
        {
            var escapedLike = EscapeLikePattern(queryText);
            where.Append("""
                 AND (
                    m.document LIKE @like ESCAPE '\' COLLATE NOCASE
                    OR m.repo_name LIKE @like ESCAPE '\' COLLATE NOCASE
                    OR m.category LIKE @like ESCAPE '\' COLLATE NOCASE
                    OR COALESCE(m.topic_key, '') LIKE @like ESCAPE '\' COLLATE NOCASE
                    OR m.tags_text LIKE @like ESCAPE '\' COLLATE NOCASE
                 )
                """);
            cmd.Parameters.AddWithValue("@like", $"%{escapedLike}%");
        }

        var orderBy = (request.Sort?.Trim().ToLowerInvariant()) switch
        {
            VaultraConstants.MemorySortModes.Oldest => "ORDER BY m.stored_at ASC, m.id ASC",
            VaultraConstants.MemorySortModes.RepoAsc => "ORDER BY LOWER(m.repo_name) ASC, m.stored_at DESC, m.id ASC",
            _ => "ORDER BY m.stored_at DESC, m.id ASC"
        };

        cmd.CommandText = $"""
            SELECT m.id, m.namespace, m.document, m.category, m.repo_name, m.subdir,
                   m.tags_json, m.topic_key, m.links_json, m.git_tree_hash,
                   m.blueprint_fingerprint, m.stored_at, m.stored_by
            FROM memories m
            {where}
            {orderBy}
            LIMIT @limitPlusOne OFFSET @offset;
            """;

        cmd.Parameters.AddWithValue("@limitPlusOne", limit + 1);
        cmd.Parameters.AddWithValue("@offset", startIndex);

        var rows = new List<MemoryRecord>(limit + 1);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            rows.Add(ReadMemoryRecord(reader, score: null));
        }

        var hasMore = rows.Count > limit;
        if (hasMore)
        {
            rows.RemoveAt(rows.Count - 1);
        }

        var nextOffset = hasMore ? $"{SliceOffsetPrefix}{startIndex + rows.Count}" : null;
        return new MemoryBrowseResult(rows, nextOffset);
    }

    public async Task<MemoryRecord?> GetByIdAsync(string namespaceName, string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT m.id, m.namespace, m.document, m.category, m.repo_name, m.subdir,
                   m.tags_json, m.topic_key, m.links_json, m.git_tree_hash,
                   m.blueprint_fingerprint, m.stored_at, m.stored_by
            FROM memories m
            WHERE m.namespace = @ns AND m.id = @id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@ns", ns);
        cmd.Parameters.AddWithValue("@id", id.Trim());

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        if (!await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            return null;
        }

        return ReadMemoryRecord(reader, score: null);
    }

    public async Task UpsertAsync(string namespaceName, MemoryRecord record, float[]? vector, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();
        var nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var storedAt = record.StoredAt ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var category = string.IsNullOrWhiteSpace(record.Category) ? VaultraConstants.MemoryCategories.Note : record.Category.Trim();
        var repoName = string.IsNullOrWhiteSpace(record.RepoName) ? VaultraConstants.DefaultRepoName : record.RepoName.Trim();
        var subdir = string.IsNullOrWhiteSpace(record.Subdir) ? VaultraConstants.DefaultSubdir : record.Subdir.Trim();
        var storedBy = string.IsNullOrWhiteSpace(record.StoredBy) ? VaultraConstants.DefaultStoredBy : record.StoredBy.Trim();

        var tags = (record.Tags ?? [])
            .Select(t => t?.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var links = (record.Links ?? [])
            .Select(l => l?.Trim())
            .Where(l => !string.IsNullOrWhiteSpace(l))
            .Select(l => l!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var tagsJson = JsonSerializer.Serialize(tags);
        var tagsText = string.Join(' ', tags);
        var linksJson = JsonSerializer.Serialize(links);

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false); // BEGIN IMMEDIATE

        try
        {
            // CRITICAL: Always use INSERT ... ON CONFLICT DO UPDATE (NEVER INSERT OR REPLACE!)
            // to preserve memories_fts sync triggers and memory_vectors/memory_links FKs.
            await using (var upsertCmd = conn.CreateCommand())
            {
                upsertCmd.Transaction = tx;
                upsertCmd.CommandText = """
                    INSERT INTO memories (
                        namespace, id, document, category, repo_name, subdir,
                        tags_json, tags_text, topic_key, links_json,
                        git_tree_hash, blueprint_fingerprint, stored_at, stored_by, updated_utc
                    ) VALUES (
                        @ns, @id, @doc, @cat, @repo, @subdir,
                        @tagsJson, @tagsText, @topicKey, @linksJson,
                        @gitHash, @bpFp, @storedAt, @storedBy, @updatedUtc
                    )
                    ON CONFLICT(namespace, id) DO UPDATE SET
                        document = excluded.document,
                        category = excluded.category,
                        repo_name = excluded.repo_name,
                        subdir = excluded.subdir,
                        tags_json = excluded.tags_json,
                        tags_text = excluded.tags_text,
                        topic_key = excluded.topic_key,
                        links_json = excluded.links_json,
                        git_tree_hash = excluded.git_tree_hash,
                        blueprint_fingerprint = excluded.blueprint_fingerprint,
                        stored_at = excluded.stored_at,
                        stored_by = excluded.stored_by,
                        updated_utc = excluded.updated_utc;
                    """;

                upsertCmd.Parameters.AddWithValue("@ns", ns);
                upsertCmd.Parameters.AddWithValue("@id", record.Id);
                upsertCmd.Parameters.AddWithValue("@doc", record.Document);
                upsertCmd.Parameters.AddWithValue("@cat", category);
                upsertCmd.Parameters.AddWithValue("@repo", repoName);
                upsertCmd.Parameters.AddWithValue("@subdir", subdir);
                upsertCmd.Parameters.AddWithValue("@tagsJson", tagsJson);
                upsertCmd.Parameters.AddWithValue("@tagsText", tagsText);
                upsertCmd.Parameters.AddWithValue("@topicKey", (object?)record.TopicKey ?? DBNull.Value);
                upsertCmd.Parameters.AddWithValue("@linksJson", linksJson);
                upsertCmd.Parameters.AddWithValue("@gitHash", (object?)record.GitTreeHash ?? DBNull.Value);
                upsertCmd.Parameters.AddWithValue("@bpFp", (object?)record.BlueprintFingerprint ?? DBNull.Value);
                upsertCmd.Parameters.AddWithValue("@storedAt", storedAt);
                upsertCmd.Parameters.AddWithValue("@storedBy", storedBy);
                upsertCmd.Parameters.AddWithValue("@updatedUtc", nowUtc);

                await upsertCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            if (vector is { Length: > 0 })
            {
                await using var vecCmd = conn.CreateCommand();
                vecCmd.Transaction = tx;
                vecCmd.CommandText = """
                    INSERT INTO memory_vectors (
                        namespace, memory_id, model_name, dimensions, vector_blob, updated_utc
                    ) VALUES (
                        @ns, @id, @model, @dims, @blob, @updatedUtc
                    )
                    ON CONFLICT(namespace, memory_id) DO UPDATE SET
                        model_name = excluded.model_name,
                        dimensions = excluded.dimensions,
                        vector_blob = excluded.vector_blob,
                        updated_utc = excluded.updated_utc;
                    """;

                var modelName = ResolveConfiguredEmbeddingModelName();
                vecCmd.Parameters.AddWithValue("@ns", ns);
                vecCmd.Parameters.AddWithValue("@id", record.Id);
                vecCmd.Parameters.AddWithValue("@model", modelName);
                vecCmd.Parameters.AddWithValue("@dims", vector.Length);
                vecCmd.Parameters.Add("@blob", SqliteType.Blob).Value = HybridRrfRanker.FloatArrayToBytes(vector);
                vecCmd.Parameters.AddWithValue("@updatedUtc", nowUtc);

                await vecCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            else
            {
                await using var delVecCmd = conn.CreateCommand();
                delVecCmd.Transaction = tx;
                delVecCmd.CommandText = "DELETE FROM memory_vectors WHERE namespace = @ns AND memory_id = @id;";
                delVecCmd.Parameters.AddWithValue("@ns", ns);
                delVecCmd.Parameters.AddWithValue("@id", record.Id);
                await delVecCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using (var delLinksCmd = conn.CreateCommand())
            {
                delLinksCmd.Transaction = tx;
                delLinksCmd.CommandText = "DELETE FROM memory_links WHERE namespace = @ns AND source_id = @id;";
                delLinksCmd.Parameters.AddWithValue("@ns", ns);
                delLinksCmd.Parameters.AddWithValue("@id", record.Id);
                await delLinksCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            if (links.Length > 0)
            {
                await using var insLinkCmd = conn.CreateCommand();
                insLinkCmd.Transaction = tx;
                insLinkCmd.CommandText = """
                    INSERT OR IGNORE INTO memory_links (namespace, source_id, target_key, relation_type, created_utc)
                    VALUES (@ns, @sourceId, @targetKey, 'links_to', @createdUtc);
                    """;
                var nsParam = insLinkCmd.Parameters.Add("@ns", SqliteType.Text);
                var srcParam = insLinkCmd.Parameters.Add("@sourceId", SqliteType.Text);
                var targetParam = insLinkCmd.Parameters.Add("@targetKey", SqliteType.Text);
                var createdParam = insLinkCmd.Parameters.Add("@createdUtc", SqliteType.Text);

                nsParam.Value = ns;
                srcParam.Value = record.Id;
                createdParam.Value = nowUtc;

                foreach (var target in links)
                {
                    targetParam.Value = target;
                    await insLinkCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<bool> DeleteAsync(string namespaceName, string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "DELETE FROM memories WHERE namespace = @ns AND id = @id;";
            cmd.Parameters.AddWithValue("@ns", ns);
            cmd.Parameters.AddWithValue("@id", id.Trim());
            var affected = await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return affected > 0;
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<int> DeleteManyAsync(string namespaceName, IReadOnlyList<string> ids, CancellationToken ct = default)
    {
        if (ids is null || ids.Count == 0)
        {
            return 0;
        }

        var cleanedIds = ids
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (cleanedIds.Length == 0)
        {
            return 0;
        }

        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();

        const int chunkSize = 200;
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = conn.BeginTransaction(deferred: false); // BEGIN IMMEDIATE
        try
        {
            var totalDeleted = 0;
            for (var offset = 0; offset < cleanedIds.Length; offset += chunkSize)
            {
                var count = Math.Min(chunkSize, cleanedIds.Length - offset);
                var placeholders = string.Join(", ", Enumerable.Range(0, count).Select(i => $"@p{i}"));

                await using (var delLinksCmd = conn.CreateCommand())
                {
                    delLinksCmd.Transaction = tx;
                    delLinksCmd.CommandText = $"DELETE FROM memory_links WHERE namespace = @ns AND source_id IN ({placeholders});";
                    delLinksCmd.Parameters.AddWithValue("@ns", ns);
                    for (var i = 0; i < count; i++)
                    {
                        delLinksCmd.Parameters.AddWithValue($"@p{i}", cleanedIds[offset + i]);
                    }

                    await delLinksCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }

                await using (var delMemCmd = conn.CreateCommand())
                {
                    delMemCmd.Transaction = tx;
                    delMemCmd.CommandText = $"DELETE FROM memories WHERE namespace = @ns AND id IN ({placeholders});";
                    delMemCmd.Parameters.AddWithValue("@ns", ns);
                    for (var i = 0; i < count; i++)
                    {
                        delMemCmd.Parameters.AddWithValue($"@p{i}", cleanedIds[offset + i]);
                    }

                    totalDeleted += await delMemCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                }
            }

            await tx.CommitAsync(ct).ConfigureAwait(false);
            return totalDeleted;
        }
        catch
        {
            await tx.RollbackAsync(ct).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<IReadOnlyList<MemoryRecord>> SearchLexicalAsync(
        SqliteConnection conn,
        string ns,
        string queryText,
        string? category,
        string? repoName,
        bool includeGlobal,
        int limit,
        CancellationToken ct)
    {
        var sanitizedFts = HybridRrfRanker.SanitizeFts5Query(queryText);
        if (string.IsNullOrEmpty(sanitizedFts))
        {
            return [];
        }

        await using var cmd = conn.CreateCommand();
        var where = new StringBuilder("WHERE memories_fts MATCH @ftsQuery AND m.namespace = @ns");
        cmd.Parameters.AddWithValue("@ftsQuery", sanitizedFts);
        cmd.Parameters.AddWithValue("@ns", ns);
        AppendCategoryAndRepoFilters(where, cmd, category, repoName, includeGlobal);

        cmd.CommandText = $"""
            SELECT m.id, m.namespace, m.document, m.category, m.repo_name, m.subdir,
                   m.tags_json, m.topic_key, m.links_json, m.git_tree_hash,
                   m.blueprint_fingerprint, m.stored_at, m.stored_by,
                   bm25(memories_fts) AS rank_score
            FROM memories_fts f
            INNER JOIN memories m ON m.rowid_key = f.rowid
            {where}
            ORDER BY rank_score ASC, m.stored_at DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@limit", limit);

        var results = new List<MemoryRecord>(limit);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var rawBm25 = reader.IsDBNull(13) ? 0.0 : reader.GetDouble(13);
            var normalizedScore = HybridRrfRanker.NormalizeBm25Score(rawBm25);
            results.Add(ReadMemoryRecord(reader, normalizedScore));
        }

        return results;
    }

    private async Task<IReadOnlyList<MemoryRecord>> SearchVectorAsync(
        SqliteConnection conn,
        string ns,
        float[] queryVector,
        string? category,
        string? repoName,
        bool includeGlobal,
        int limit,
        float minScore,
        CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        var where = new StringBuilder("WHERE m.namespace = @ns AND v.dimensions = @dims");
        cmd.Parameters.AddWithValue("@ns", ns);
        cmd.Parameters.AddWithValue("@dims", queryVector.Length);
        AppendCategoryAndRepoFilters(where, cmd, category, repoName, includeGlobal);

        cmd.CommandText = $"""
            SELECT m.id, m.namespace, m.document, m.category, m.repo_name, m.subdir,
                   m.tags_json, m.topic_key, m.links_json, m.git_tree_hash,
                   m.blueprint_fingerprint, m.stored_at, m.stored_by,
                   v.vector_blob
            FROM memory_vectors v
            INNER JOIN memories m ON m.namespace = v.namespace AND m.id = v.memory_id
            {where};
            """;

        var scored = new List<MemoryRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (reader.IsDBNull(13))
            {
                continue;
            }

            var blob = (byte[])reader.GetValue(13);
            var storedVec = HybridRrfRanker.BytesToFloatArray(blob);
            if (storedVec.Length != queryVector.Length)
            {
                continue;
            }

            var cosine = HybridRrfRanker.ComputeCosineSimilarity(queryVector, storedVec);
            if (cosine >= minScore)
            {
                scored.Add(ReadMemoryRecord(reader, Math.Round(cosine, 4)));
            }
        }

        return scored
            .OrderByDescending(r => r.Score ?? 0.0)
            .ThenByDescending(r => r.StoredAt ?? 0L)
            .Take(limit)
            .ToArray();
    }

    private static void AppendCategoryAndRepoFilters(
        StringBuilder where,
        SqliteCommand cmd,
        string? category,
        string? repoName,
        bool includeGlobal)
    {
        var cleanCat = category?.Trim();
        if (!string.IsNullOrWhiteSpace(cleanCat) &&
            !string.Equals(cleanCat, VaultraConstants.MemoryCategories.Any, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(cleanCat, "All", StringComparison.OrdinalIgnoreCase))
        {
            where.Append(" AND m.category = @category");
            cmd.Parameters.AddWithValue("@category", cleanCat.ToLowerInvariant());
        }

        var cleanRepo = repoName?.Trim();
        if (!string.IsNullOrWhiteSpace(cleanRepo))
        {
            if (includeGlobal && !string.Equals(cleanRepo, VaultraConstants.DefaultRepoName, StringComparison.OrdinalIgnoreCase))
            {
                where.Append(" AND (m.repo_name = @repo OR m.repo_name = @globalRepo)");
                cmd.Parameters.AddWithValue("@repo", cleanRepo);
                cmd.Parameters.AddWithValue("@globalRepo", VaultraConstants.DefaultRepoName);
            }
            else
            {
                where.Append(" AND m.repo_name = @repo");
                cmd.Parameters.AddWithValue("@repo", cleanRepo);
            }
        }
    }

    private static MemoryRecord ReadMemoryRecord(SqliteDataReader reader, double? score)
    {
        var id = reader.GetString(0);
        var ns = reader.GetString(1);
        var document = reader.GetString(2);
        var category = reader.IsDBNull(3) ? null : reader.GetString(3);
        var repoName = reader.IsDBNull(4) ? null : reader.GetString(4);
        var subdir = reader.IsDBNull(5) ? null : reader.GetString(5);
        var tagsJson = reader.IsDBNull(6) ? "[]" : reader.GetString(6);
        var topicKey = reader.IsDBNull(7) ? null : reader.GetString(7);
        var linksJson = reader.IsDBNull(8) ? "[]" : reader.GetString(8);
        var gitTreeHash = reader.IsDBNull(9) ? null : reader.GetString(9);
        var blueprintFp = reader.IsDBNull(10) ? null : reader.GetString(10);
        long? storedAt = reader.IsDBNull(11) ? null : reader.GetInt64(11);
        var storedBy = reader.IsDBNull(12) ? null : reader.GetString(12);

        return new MemoryRecord(
            Id: id,
            Namespace: ns,
            Score: score,
            Document: document,
            Category: category,
            RepoName: repoName,
            Subdir: subdir,
            Tags: ParseStringArrayJson(tagsJson),
            TopicKey: topicKey,
            Links: ParseStringArrayJson(linksJson),
            GitTreeHash: gitTreeHash,
            BlueprintFingerprint: blueprintFp,
            StoredAt: storedAt,
            StoredBy: storedBy);
    }

    private static IReadOnlyList<string> ParseStringArrayJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "[]")
        {
            return [];
        }

        try
        {
            var items = JsonSerializer.Deserialize<string[]>(json);
            return items ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private string ResolveConfiguredEmbeddingModelName()
    {
        var embed = _rootOptions.Embedding;
        return embed.GetNormalizedProvider() switch
        {
            VaultraConstants.EmbeddingProviders.Onnx => embed.Onnx.ModelName,
            VaultraConstants.EmbeddingProviders.Ollama => embed.Ollama.Model,
            VaultraConstants.EmbeddingProviders.OpenAi => embed.OpenAi.Model,
            VaultraConstants.EmbeddingProviders.Gemini => embed.Gemini.Model,
            _ => "none"
        };
    }

    private static int ParseOffset(string? offset)
    {
        if (string.IsNullOrWhiteSpace(offset))
        {
            return 0;
        }

        var trimmed = offset.Trim();
        if (trimmed.StartsWith(SliceOffsetPrefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[SliceOffsetPrefix.Length..];
        }

        return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : 0;
    }

    private static string EscapeLikePattern(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_initialized)
        {
            return;
        }

        await _initLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            SqlScriptRunner.EnsureSqliteDirectoryExists(_sqliteOptions.DbPath);
            await SqlScriptRunner.ExecuteSchemaScriptAsync(
                typeof(SqliteMemoryStore).Assembly,
                EmbeddedSqlResourceName,
                MigrationFileName,
                _connectionString,
                ct).ConfigureAwait(false);

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        try
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = PragmaSql;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            return conn;
        }
        catch
        {
            await conn.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _initLock.Dispose();
    }
}
