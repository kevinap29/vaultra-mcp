using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Markdown;
using VaultraMcp.Core.Common.Search;
using VaultraMcp.Core.Data;

namespace VaultraMcp.Providers.Obsidian;

/// <summary>
/// Mode A — Obsidian / Markdown Vault Primary <see cref="IMemoryStore"/>.
/// Markdown files with YAML frontmatter + <c>[[wikilinks]]</c> are the source of truth on disk;
/// a SQLite sidecar index (<c>003_init_obsidian_sidecar.sql</c>) provides fast FTS5 + Vector Hybrid RRF
/// with incremental SHA-256 reconciliation and optional <see cref="FileSystemWatcher"/> invalidation.
/// </summary>
public sealed class ObsidianMemoryStore : IMemoryStore, IDisposable
{
    private const string PragmaSql = "PRAGMA busy_timeout = 5000; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON;";
    private const string SliceOffsetPrefix = "slice:";

    private readonly VaultraOptions _rootOptions;
    private readonly ObsidianStorageOptions _obsidianOptions;
    private readonly IEmbeddingProvider _embeddingProvider;
    private readonly ILogger<ObsidianMemoryStore> _logger;
    private readonly string _sidecarConnectionString;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private readonly SemaphoreSlim _syncLock = new(1, 1);

    private FileSystemWatcher? _watcher;
    private volatile bool _initialized;
    private volatile bool _disposed;
    private volatile bool _dirty = true;

    public ObsidianMemoryStore(
        IOptions<VaultraOptions> options,
        IEmbeddingProvider embeddingProvider,
        ILogger<ObsidianMemoryStore> logger)
    {
        _rootOptions = options.Value;
        _obsidianOptions = _rootOptions.Storage.Obsidian;
        _embeddingProvider = embeddingProvider;
        _logger = logger;

        var sidecarPath = string.IsNullOrWhiteSpace(_obsidianOptions.SidecarIndexPath)
            ? "data/obsidian-sidecar.db"
            : _obsidianOptions.SidecarIndexPath.Trim();
        _sidecarConnectionString = $"Data Source={sidecarPath};Mode=ReadWriteCreate";
    }

    public string ProviderId => VaultraConstants.StorageProviders.Obsidian;

    public MemoryStoreCapabilities Capabilities { get; } = new(
        SupportsVectorSearch: true,
        SupportsFullTextSearch: true,
        SupportsHybridSearch: true,
        SupportsMultipleNamespaces: true,
        SupportsMarkdownSource: true,
        SupportsLinks: true,
        RequiresUuidIds: false,
        LegacyQdrantFlatCompatible: false);

    public async Task<StoreHealthDto> CheckHealthAsync(CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_obsidianOptions.VaultPath))
            {
                return new StoreHealthDto(false, "Obsidian VaultPath is not configured.");
            }

            var vaultRoot = VaultPathGuard.CanonicalizeRoot(_obsidianOptions.VaultPath);
            if (!Directory.Exists(vaultRoot))
            {
                return new StoreHealthDto(false, "Configured Obsidian vault directory does not exist.");
            }

            await EnsureInitializedAsync(ct).ConfigureAwait(false);
            await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "PRAGMA journal_mode;";
            var mode = (await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))?.ToString() ?? "unknown";

            return new StoreHealthDto(
                true,
                $"Connected (Obsidian Vault + SQLite {mode.ToUpperInvariant()} sidecar)",
                vaultRoot);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Obsidian vault health check failed.");
            return new StoreHealthDto(false, "Obsidian vault store unavailable.");
        }
    }

    public async Task<IReadOnlyList<MemoryNamespaceInfo>> ListNamespacesAsync(CancellationToken ct = default)
    {
        await SyncVaultAsync(ct).ConfigureAwait(false);
        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);

        var counts = new Dictionary<string, (long Count, int? VectorSize)>(StringComparer.Ordinal);
        await using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT o.namespace,
                       COUNT(*) AS mem_count,
                       MAX(v.dimensions) AS vec_dims
                FROM obsidian_files o
                LEFT JOIN obsidian_vectors v ON v.relative_path = o.relative_path
                GROUP BY o.namespace
                ORDER BY o.namespace ASC;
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

        var (vaultRoot, memoryRoot) = ResolveVaultPaths();
        if (Directory.Exists(memoryRoot))
        {
            var dirEnumOpts = new EnumerationOptions
            {
                RecurseSubdirectories = false,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
            };

            foreach (var subDir in Directory.EnumerateDirectories(memoryRoot, "*", dirEnumOpts))
            {
                try
                {
                    VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, subDir);
                    var relPath = VaultPathGuard.ToRelativeForwardSlashPath(vaultRoot, subDir);
                    if (VaultPathGuard.IsInsideHiddenDirectory(relPath))
                    {
                        continue;
                    }

                    var dirName = Path.GetFileName(subDir);
                    if (!string.IsNullOrWhiteSpace(dirName) &&
                        !dirName.StartsWith('.') &&
                        !counts.ContainsKey(dirName))
                    {
                        counts[dirName] = (0, null);
                    }
                }
                catch (InvalidOperationException)
                {
                    // Skip symlinked or unsafe subdirectories
                }
                catch (UnauthorizedAccessException)
                {
                    // Skip out-of-vault subdirectories
                }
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
                Badge: "Markdown SoT"))
            .ToArray();
    }

    public async Task<MemoryNamespaceInfo?> GetNamespaceInfoAsync(string namespaceName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(namespaceName))
        {
            return null;
        }

        var trimmed = VaultPathGuard.SanitizeNamespaceSegment(namespaceName);
        var all = await ListNamespacesAsync(ct).ConfigureAwait(false);
        return all.FirstOrDefault(n => string.Equals(n.Name, trimmed, StringComparison.Ordinal));
    }

    public async Task EnsureNamespaceAsync(string namespaceName, int? vectorDimensions, CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var (vaultRoot, memoryRoot) = ResolveVaultPaths();
        VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, memoryRoot, allowExactRoot: true);
        Directory.CreateDirectory(memoryRoot);

        var defaultNs = _rootOptions.Storage.GetEffectiveDefaultNamespace();
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? defaultNs
            : VaultPathGuard.SanitizeNamespaceSegment(namespaceName);

        if (!string.Equals(ns, defaultNs, StringComparison.Ordinal))
        {
            var nsDir = VaultPathGuard.ResolveSafeChildPath(memoryRoot, ns);
            VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, nsDir);
            Directory.CreateDirectory(nsDir);
        }
    }

    public async Task<IReadOnlyList<MemoryRecord>> SearchAsync(MemorySearchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await SyncVaultAsync(ct).ConfigureAwait(false);

        var ns = string.IsNullOrWhiteSpace(request.Namespace)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : VaultPathGuard.SanitizeNamespaceSegment(request.Namespace);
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
            return hasVector
                ? await SearchVectorAsync(conn, ns, request.QueryVector!, request.Category, request.RepoName, request.IncludeGlobal, limit, request.MinScore, ct).ConfigureAwait(false)
                : [];
        }

        var candidateLimit = Math.Max(limit * 4, 40);
        var vectorRecords = await SearchVectorAsync(
            conn, ns, request.QueryVector!, request.Category, request.RepoName, request.IncludeGlobal, candidateLimit, 0.0001f, ct).ConfigureAwait(false);
        var lexicalRecords = await SearchLexicalAsync(
            conn, ns, request.QueryText, request.Category, request.RepoName, request.IncludeGlobal, candidateLimit, ct).ConfigureAwait(false);

        var recordMap = new Dictionary<string, MemoryRecord>(StringComparer.Ordinal);
        foreach (var rec in vectorRecords)
        {
            recordMap[rec.Id] = rec;
        }

        foreach (var rec in lexicalRecords)
        {
            recordMap.TryAdd(rec.Id, rec);
        }

        var fused = HybridRrfRanker.Fuse(
            vectorRecords.Select(r => new RankedCandidate(r.Id, r.Score ?? 0.0)).ToArray(),
            lexicalRecords.Select(r => new RankedCandidate(r.Id, r.Score ?? 0.0)).ToArray(),
            vectorWeight: 0.65,
            lexicalWeight: 0.35,
            k: HybridRrfRanker.DefaultRrfK,
            limit: limit);

        var results = new List<MemoryRecord>(fused.Count);
        foreach (var c in fused)
        {
            if (recordMap.TryGetValue(c.Id, out var rec))
            {
                results.Add(rec with { Score = c.Score });
            }
        }

        return results;
    }

    public async Task<MemoryBrowseResult> BrowseAsync(MemoryBrowseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        await SyncVaultAsync(ct).ConfigureAwait(false);

        var ns = string.IsNullOrWhiteSpace(request.Namespace)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : VaultPathGuard.SanitizeNamespaceSegment(request.Namespace);
        var limit = Math.Clamp(request.Limit, 1, 100);
        var startIndex = ParseOffset(request.Offset);

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();

        var where = new StringBuilder("WHERE o.namespace = @ns");
        cmd.Parameters.AddWithValue("@ns", ns);
        AppendCategoryAndRepoFilters(where, cmd, request.Category, request.RepoName, request.IncludeGlobal);

        var queryText = request.QueryText?.Trim();
        if (!string.IsNullOrWhiteSpace(queryText))
        {
            var escapedLike = EscapeLikePattern(queryText);
            where.Append("""
                 AND (
                    o.document LIKE @like ESCAPE '\' COLLATE NOCASE
                    OR o.repo_name LIKE @like ESCAPE '\' COLLATE NOCASE
                    OR o.category LIKE @like ESCAPE '\' COLLATE NOCASE
                    OR COALESCE(o.topic_key, '') LIKE @like ESCAPE '\' COLLATE NOCASE
                    OR o.tags_text LIKE @like ESCAPE '\' COLLATE NOCASE
                    OR o.relative_path LIKE @like ESCAPE '\' COLLATE NOCASE
                 )
                """);
            cmd.Parameters.AddWithValue("@like", $"%{escapedLike}%");
        }

        var orderBy = (request.Sort?.Trim().ToLowerInvariant()) switch
        {
            VaultraConstants.MemorySortModes.Oldest => "ORDER BY o.stored_at ASC, o.memory_id ASC",
            VaultraConstants.MemorySortModes.RepoAsc => "ORDER BY LOWER(o.repo_name) ASC, o.stored_at DESC, o.memory_id ASC",
            _ => "ORDER BY o.stored_at DESC, o.memory_id ASC"
        };

        cmd.CommandText = $"""
            SELECT o.memory_id, o.namespace, o.document, o.category, o.repo_name, o.subdir,
                   o.tags_json, o.topic_key, o.links_json, o.stored_at, o.stored_by, o.relative_path
            FROM obsidian_files o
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
            rows.Add(ReadRecord(reader, score: null));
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

        await SyncVaultAsync(ct).ConfigureAwait(false);
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : VaultPathGuard.SanitizeNamespaceSegment(namespaceName);

        await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT o.memory_id, o.namespace, o.document, o.category, o.repo_name, o.subdir,
                   o.tags_json, o.topic_key, o.links_json, o.stored_at, o.stored_by, o.relative_path
            FROM obsidian_files o
            WHERE o.namespace = @ns AND o.memory_id = @id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("@ns", ns);
        cmd.Parameters.AddWithValue("@id", id.Trim());

        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        return await reader.ReadAsync(ct).ConfigureAwait(false) ? ReadRecord(reader, score: null) : null;
    }

    public async Task UpsertAsync(string namespaceName, MemoryRecord record, float[]? vector, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await EnsureInitializedAsync(ct).ConfigureAwait(false);

        var (vaultRoot, memoryRoot) = ResolveVaultPaths();
        var defaultNs = _rootOptions.Storage.GetEffectiveDefaultNamespace();
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? defaultNs
            : VaultPathGuard.SanitizeNamespaceSegment(namespaceName);

        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            string? existingRelativePath = null;
            await using (var lookupConn = await OpenConnectionAsync(ct).ConfigureAwait(false))
            await using (var lookupCmd = lookupConn.CreateCommand())
            {
                lookupCmd.CommandText = "SELECT relative_path FROM obsidian_files WHERE namespace = @ns AND memory_id = @id LIMIT 1;";
                lookupCmd.Parameters.AddWithValue("@ns", ns);
                lookupCmd.Parameters.AddWithValue("@id", record.Id);
                existingRelativePath = (await lookupCmd.ExecuteScalarAsync(ct).ConfigureAwait(false))?.ToString();
            }

            string targetFullPath;
            if (!string.IsNullOrWhiteSpace(existingRelativePath))
            {
                targetFullPath = VaultPathGuard.ResolveSafeChildPath(vaultRoot, existingRelativePath);
            }
            else
            {
                var targetDir = string.Equals(ns, defaultNs, StringComparison.Ordinal)
                    ? memoryRoot
                    : VaultPathGuard.ResolveSafeChildPath(memoryRoot, ns);
                VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, targetDir, allowExactRoot: true);
                Directory.CreateDirectory(targetDir);

                var fileName = MarkdownMemoryCodec.BuildSafeFileName(record);
                targetFullPath = VaultPathGuard.ResolveSafeChildPath(targetDir, fileName);
            }

            var targetParentDir = Path.GetDirectoryName(targetFullPath)!;
            VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, targetParentDir, allowExactRoot: true);
            VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, targetFullPath);
            Directory.CreateDirectory(targetParentDir);

            var normalizedRecord = record with { Namespace = ns };
            var markdown = MarkdownMemoryCodec.Serialize(
                normalizedRecord,
                includeWikilinks: _obsidianOptions.IncludeWikilinks,
                preset: _obsidianOptions.Preset);

            await WriteFileAtomicallyAsync(vaultRoot, targetFullPath, markdown, ct).ConfigureAwait(false);

            var relativePath = VaultPathGuard.ToRelativeForwardSlashPath(vaultRoot, targetFullPath);
            var contentSha = ComputeSha256Hex(markdown);
            var mtimeUnix = new DateTimeOffset(File.GetLastWriteTimeUtc(targetFullPath)).ToUnixTimeSeconds();
            var parsed = MarkdownMemoryCodec.Parse(markdown, defaultNamespace: ns, relativeSourcePath: relativePath, fallbackStoredAt: mtimeUnix);

            await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using var tx = conn.BeginTransaction(deferred: false);
            try
            {
                await UpsertSidecarRowLockedAsync(conn, tx, relativePath, parsed, contentSha, mtimeUnix, vector, ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    public async Task<bool> DeleteAsync(string namespaceName, string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var (vaultRoot, _) = ResolveVaultPaths();
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : VaultPathGuard.SanitizeNamespaceSegment(namespaceName);

        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            string? relativePath;
            await using (var findCmd = conn.CreateCommand())
            {
                findCmd.CommandText = "SELECT relative_path FROM obsidian_files WHERE namespace = @ns AND memory_id = @id LIMIT 1;";
                findCmd.Parameters.AddWithValue("@ns", ns);
                findCmd.Parameters.AddWithValue("@id", id.Trim());
                relativePath = (await findCmd.ExecuteScalarAsync(ct).ConfigureAwait(false))?.ToString();
            }

            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return false;
            }

            var fullPath = VaultPathGuard.ResolveSafeChildPath(vaultRoot, relativePath);
            VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, fullPath);
            if (File.Exists(fullPath))
            {
                File.Delete(fullPath);
            }

            await using var tx = conn.BeginTransaction(deferred: false);
            try
            {
                await using var delCmd = conn.CreateCommand();
                delCmd.Transaction = tx;
                delCmd.CommandText = "DELETE FROM obsidian_files WHERE relative_path = @rel;";
                delCmd.Parameters.AddWithValue("@rel", relativePath);
                var affected = await delCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                await tx.CommitAsync(ct).ConfigureAwait(false);
                return affected > 0;
            }
            catch
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _syncLock.Release();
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
        var (vaultRoot, _) = ResolveVaultPaths();
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : VaultPathGuard.SanitizeNamespaceSegment(namespaceName);

        const int chunkSize = 200;
        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            var matchedRelativePaths = new List<string>();
            var seenRel = new HashSet<string>(StringComparer.Ordinal);

            for (var offset = 0; offset < cleanedIds.Length; offset += chunkSize)
            {
                var count = Math.Min(chunkSize, cleanedIds.Length - offset);
                var placeholders = string.Join(", ", Enumerable.Range(0, count).Select(i => $"@p{i}"));

                await using var findCmd = conn.CreateCommand();
                findCmd.CommandText = $"SELECT relative_path FROM obsidian_files WHERE namespace = @ns AND memory_id IN ({placeholders});";
                findCmd.Parameters.AddWithValue("@ns", ns);
                for (var i = 0; i < count; i++)
                {
                    findCmd.Parameters.AddWithValue($"@p{i}", cleanedIds[offset + i]);
                }

                await using var reader = await findCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    var rel = reader.GetString(0);
                    if (!string.IsNullOrWhiteSpace(rel) && seenRel.Add(rel))
                    {
                        matchedRelativePaths.Add(rel);
                    }
                }
            }

            if (matchedRelativePaths.Count == 0)
            {
                return 0;
            }

            // Validate every path inside vault root before mutating disk or sidecar
            var resolvedPaths = new List<(string RelativePath, string FullPath)>(matchedRelativePaths.Count);
            foreach (var rel in matchedRelativePaths)
            {
                var fullPath = VaultPathGuard.ResolveSafeChildPath(vaultRoot, rel);
                VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, fullPath);
                resolvedPaths.Add((rel, fullPath));
            }

            foreach (var (_, fullPath) in resolvedPaths)
            {
                if (File.Exists(fullPath))
                {
                    File.Delete(fullPath);
                }
            }

            await using var tx = conn.BeginTransaction(deferred: false);
            try
            {
                var totalDeleted = 0;
                for (var offset = 0; offset < resolvedPaths.Count; offset += chunkSize)
                {
                    var count = Math.Min(chunkSize, resolvedPaths.Count - offset);
                    var placeholders = string.Join(", ", Enumerable.Range(0, count).Select(i => $"@r{i}"));

                    await using var delCmd = conn.CreateCommand();
                    delCmd.Transaction = tx;
                    delCmd.CommandText = $"DELETE FROM obsidian_files WHERE relative_path IN ({placeholders});";
                    for (var i = 0; i < count; i++)
                    {
                        delCmd.Parameters.AddWithValue($"@r{i}", resolvedPaths[offset + i].RelativePath);
                    }

                    totalDeleted += await delCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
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
        finally
        {
            _syncLock.Release();
        }
    }

    /// <summary>
    /// Incrementally reconciles the on-disk Markdown vault with the SQLite sidecar index.
    /// Removes deleted/renamed rows FIRST to prevent <c>(namespace, memory_id)</c> unique collisions,
    /// then upserts only new/modified files via <c>ON CONFLICT(relative_path) DO UPDATE</c>.
    /// </summary>
    public async Task SyncVaultAsync(CancellationToken ct = default)
    {
        await EnsureInitializedAsync(ct).ConfigureAwait(false);
        var (vaultRoot, memoryRoot) = ResolveVaultPaths();
        VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, memoryRoot, allowExactRoot: true);
        if (!Directory.Exists(memoryRoot))
        {
            Directory.CreateDirectory(memoryRoot);
        }

        await _syncLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _dirty = false;
            var defaultNs = _rootOptions.Storage.GetEffectiveDefaultNamespace();

            // 1. Enumerate all *.md files under memoryRoot, skipping reparse points and hidden/system entries
            var enumOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
            };

            var diskFiles = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var fullPath in Directory.EnumerateFiles(memoryRoot, "*.md", enumOptions))
            {
                VaultPathGuard.EnsurePathWithinRoot(vaultRoot, fullPath);
                var relPath = VaultPathGuard.ToRelativeForwardSlashPath(vaultRoot, fullPath);
                if (VaultPathGuard.IsInsideHiddenDirectory(relPath))
                {
                    continue;
                }

                try
                {
                    VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, fullPath);
                }
                catch (InvalidOperationException)
                {
                    _logger.LogWarning("Skipping symlink or reparse-point vault file {RelativePath} during sync.", relPath);
                    continue;
                }

                diskFiles[relPath] = fullPath;
            }

            // 2. Load existing sidecar index snapshot
            var existingByPath = new Dictionary<string, (string Sha256, string Namespace, string MemoryId)>(StringComparer.Ordinal);
            await using var conn = await OpenConnectionAsync(ct).ConfigureAwait(false);
            await using (var selectCmd = conn.CreateCommand())
            {
                selectCmd.CommandText = "SELECT relative_path, content_sha256, namespace, memory_id FROM obsidian_files;";
                await using var reader = await selectCmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await reader.ReadAsync(ct).ConfigureAwait(false))
                {
                    existingByPath[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2), reader.GetString(3));
                }
            }

            // 3. Determine removed paths and changed/new files (compute hashes + optional embeddings OUTSIDE DB write lock)
            var removedPaths = existingByPath.Keys.Where(p => !diskFiles.ContainsKey(p)).ToList();
            var toUpsert = new List<(string RelPath, MemoryRecord Record, string Sha256, long MtimeUnix, float[]? Vector)>();

            var embedStatus = _embeddingProvider.GetStatus();
            var canEmbed = embedStatus.IsReady &&
                           !string.Equals(embedStatus.ProviderId, VaultraConstants.EmbeddingProviders.None, StringComparison.OrdinalIgnoreCase);

            foreach (var (relPath, fullPath) in diskFiles)
            {
                ct.ThrowIfCancellationRequested();
                string rawContent;
                long mtimeUnix;
                try
                {
                    VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, fullPath);

                    var fileInfo = new FileInfo(fullPath);
                    if (!fileInfo.Exists)
                    {
                        continue;
                    }

                    if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0 || fileInfo.LinkTarget is not null)
                    {
                        _logger.LogWarning("Skipping symlink or reparse-point vault file {RelativePath} during sync.", relPath);
                        continue;
                    }

                    if (fileInfo.Length > VaultPathGuard.MaxMarkdownFileBytes)
                    {
                        _logger.LogWarning(
                            "Skipping oversized vault file {RelativePath} ({FileBytes} bytes exceeds {MaxBytes} bytes limit).",
                            relPath,
                            fileInfo.Length,
                            VaultPathGuard.MaxMarkdownFileBytes);
                        continue;
                    }

                    rawContent = await File.ReadAllTextAsync(fullPath, Encoding.UTF8, ct).ConfigureAwait(false);
                    mtimeUnix = new DateTimeOffset(File.GetLastWriteTimeUtc(fullPath)).ToUnixTimeSeconds();
                }
                catch (InvalidOperationException)
                {
                    _logger.LogWarning("Skipping symlink or reparse-point vault file {RelativePath} during sync.", relPath);
                    continue;
                }
                catch (IOException ex)
                {
                    _logger.LogWarning(ex, "Skipping unreadable vault file {RelativePath} during sync.", relPath);
                    continue;
                }

                var sha256 = ComputeSha256Hex(rawContent);
                if (existingByPath.TryGetValue(relPath, out var existing) &&
                    string.Equals(existing.Sha256, sha256, StringComparison.Ordinal))
                {
                    continue;
                }

                var inferredNs = InferNamespaceFromRelativePath(vaultRoot, memoryRoot, fullPath, defaultNs);
                var parsed = MarkdownMemoryCodec.Parse(rawContent, defaultNamespace: inferredNs, relativeSourcePath: relPath, fallbackStoredAt: mtimeUnix);

                float[]? vector = null;
                if (canEmbed && !string.IsNullOrWhiteSpace(parsed.Document))
                {
                    try
                    {
                        vector = await _embeddingProvider.EmbedAsync(parsed.Document, EmbeddingPurpose.Document, ct).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        _logger.LogWarning(ex, "Failed to embed vault file {RelativePath}; continuing with lexical FTS5 index.", relPath);
                    }
                }

                toUpsert.Add((relPath, parsed, sha256, mtimeUnix, vector));
            }

            if (removedPaths.Count == 0 && toUpsert.Count == 0)
            {
                return;
            }

            // 4. Atomic BEGIN IMMEDIATE write transaction: DELETE removed paths FIRST, then ON CONFLICT DO UPDATE
            await using var tx = conn.BeginTransaction(deferred: false);
            try
            {
                if (removedPaths.Count > 0)
                {
                    await using var delCmd = conn.CreateCommand();
                    delCmd.Transaction = tx;
                    delCmd.CommandText = "DELETE FROM obsidian_files WHERE relative_path = @rel;";
                    var relParam = delCmd.Parameters.Add("@rel", SqliteType.Text);
                    foreach (var removed in removedPaths)
                    {
                        relParam.Value = removed;
                        await delCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }
                }

                foreach (var item in toUpsert)
                {
                    // Guard against duplicate (namespace, memory_id) if user copied/moved a file with same frontmatter id
                    await using (var dedupCmd = conn.CreateCommand())
                    {
                        dedupCmd.Transaction = tx;
                        dedupCmd.CommandText = """
                            DELETE FROM obsidian_files
                            WHERE namespace = @ns AND memory_id = @id AND relative_path <> @rel;
                            """;
                        dedupCmd.Parameters.AddWithValue("@ns", item.Record.Namespace);
                        dedupCmd.Parameters.AddWithValue("@id", item.Record.Id);
                        dedupCmd.Parameters.AddWithValue("@rel", item.RelPath);
                        await dedupCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                    }

                    await UpsertSidecarRowLockedAsync(conn, tx, item.RelPath, item.Record, item.Sha256, item.MtimeUnix, item.Vector, ct)
                        .ConfigureAwait(false);
                }

                await tx.CommitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _syncLock.Release();
        }
    }

    private async Task UpsertSidecarRowLockedAsync(
        SqliteConnection conn,
        SqliteTransaction tx,
        string relativePath,
        MemoryRecord record,
        string contentSha256,
        long fileMtimeUnix,
        float[]? vector,
        CancellationToken ct)
    {
        var nowUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var tags = (record.Tags ?? [])
            .Select(t => t?.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var links = MarkdownMemoryCodec.NormalizeLinks(record.Links);

        var tagsJson = JsonSerializer.Serialize(tags);
        var tagsText = string.Join(' ', tags);
        var linksJson = JsonSerializer.Serialize(links);

        // CRITICAL: Always use INSERT ... ON CONFLICT(relative_path) DO UPDATE (NEVER INSERT OR REPLACE!)
        await using (var cmd = conn.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO obsidian_files (
                    relative_path, namespace, memory_id, content_sha256, file_mtime_unix,
                    document, category, repo_name, subdir, tags_json, tags_text,
                    topic_key, links_json, stored_at, stored_by, indexed_utc
                ) VALUES (
                    @rel, @ns, @id, @sha, @mtime,
                    @doc, @cat, @repo, @subdir, @tagsJson, @tagsText,
                    @topicKey, @linksJson, @storedAt, @storedBy, @indexedUtc
                )
                ON CONFLICT(relative_path) DO UPDATE SET
                    namespace = excluded.namespace,
                    memory_id = excluded.memory_id,
                    content_sha256 = excluded.content_sha256,
                    file_mtime_unix = excluded.file_mtime_unix,
                    document = excluded.document,
                    category = excluded.category,
                    repo_name = excluded.repo_name,
                    subdir = excluded.subdir,
                    tags_json = excluded.tags_json,
                    tags_text = excluded.tags_text,
                    topic_key = excluded.topic_key,
                    links_json = excluded.links_json,
                    stored_at = excluded.stored_at,
                    stored_by = excluded.stored_by,
                    indexed_utc = excluded.indexed_utc;
                """;

            cmd.Parameters.AddWithValue("@rel", relativePath);
            cmd.Parameters.AddWithValue("@ns", record.Namespace);
            cmd.Parameters.AddWithValue("@id", record.Id);
            cmd.Parameters.AddWithValue("@sha", contentSha256);
            cmd.Parameters.AddWithValue("@mtime", fileMtimeUnix);
            cmd.Parameters.AddWithValue("@doc", record.Document);
            cmd.Parameters.AddWithValue("@cat", string.IsNullOrWhiteSpace(record.Category) ? VaultraConstants.MemoryCategories.Note : record.Category.Trim());
            cmd.Parameters.AddWithValue("@repo", string.IsNullOrWhiteSpace(record.RepoName) ? VaultraConstants.DefaultRepoName : record.RepoName.Trim());
            cmd.Parameters.AddWithValue("@subdir", string.IsNullOrWhiteSpace(record.Subdir) ? VaultraConstants.DefaultSubdir : record.Subdir.Trim());
            cmd.Parameters.AddWithValue("@tagsJson", tagsJson);
            cmd.Parameters.AddWithValue("@tagsText", tagsText);
            cmd.Parameters.AddWithValue("@topicKey", (object?)record.TopicKey ?? DBNull.Value);
            cmd.Parameters.AddWithValue("@linksJson", linksJson);
            cmd.Parameters.AddWithValue("@storedAt", record.StoredAt ?? fileMtimeUnix);
            cmd.Parameters.AddWithValue("@storedBy", string.IsNullOrWhiteSpace(record.StoredBy) ? "obsidian" : record.StoredBy.Trim());
            cmd.Parameters.AddWithValue("@indexedUtc", nowUtc);

            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        if (vector is { Length: > 0 })
        {
            await using var vecCmd = conn.CreateCommand();
            vecCmd.Transaction = tx;
            vecCmd.CommandText = """
                INSERT INTO obsidian_vectors (relative_path, model_name, dimensions, vector_blob, updated_utc)
                VALUES (@rel, @model, @dims, @blob, @updatedUtc)
                ON CONFLICT(relative_path) DO UPDATE SET
                    model_name = excluded.model_name,
                    dimensions = excluded.dimensions,
                    vector_blob = excluded.vector_blob,
                    updated_utc = excluded.updated_utc;
                """;
            vecCmd.Parameters.AddWithValue("@rel", relativePath);
            vecCmd.Parameters.AddWithValue("@model", _embeddingProvider.GetStatus().ModelName);
            vecCmd.Parameters.AddWithValue("@dims", vector.Length);
            vecCmd.Parameters.Add("@blob", SqliteType.Blob).Value = HybridRrfRanker.FloatArrayToBytes(vector);
            vecCmd.Parameters.AddWithValue("@updatedUtc", nowUtc);
            await vecCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        else if (string.Equals(_embeddingProvider.ProviderId, VaultraConstants.EmbeddingProviders.None, StringComparison.OrdinalIgnoreCase))
        {
            await using var delVecCmd = conn.CreateCommand();
            delVecCmd.Transaction = tx;
            delVecCmd.CommandText = "DELETE FROM obsidian_vectors WHERE relative_path = @rel;";
            delVecCmd.Parameters.AddWithValue("@rel", relativePath);
            await delVecCmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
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
        var sanitized = HybridRrfRanker.SanitizeFts5Query(queryText);
        if (string.IsNullOrEmpty(sanitized))
        {
            return [];
        }

        await using var cmd = conn.CreateCommand();
        var where = new StringBuilder("WHERE obsidian_fts MATCH @ftsQuery AND o.namespace = @ns");
        cmd.Parameters.AddWithValue("@ftsQuery", sanitized);
        cmd.Parameters.AddWithValue("@ns", ns);
        AppendCategoryAndRepoFilters(where, cmd, category, repoName, includeGlobal);

        cmd.CommandText = $"""
            SELECT o.memory_id, o.namespace, o.document, o.category, o.repo_name, o.subdir,
                   o.tags_json, o.topic_key, o.links_json, o.stored_at, o.stored_by, o.relative_path,
                   bm25(obsidian_fts) AS rank_score
            FROM obsidian_fts f
            INNER JOIN obsidian_files o ON o.rowid_key = f.rowid
            {where}
            ORDER BY rank_score ASC, o.stored_at DESC
            LIMIT @limit;
            """;
        cmd.Parameters.AddWithValue("@limit", limit);

        var results = new List<MemoryRecord>(limit);
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var rawBm25 = reader.IsDBNull(12) ? 0.0 : reader.GetDouble(12);
            results.Add(ReadRecord(reader, HybridRrfRanker.NormalizeBm25Score(rawBm25)));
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
        var where = new StringBuilder("WHERE o.namespace = @ns AND v.dimensions = @dims");
        cmd.Parameters.AddWithValue("@ns", ns);
        cmd.Parameters.AddWithValue("@dims", queryVector.Length);
        AppendCategoryAndRepoFilters(where, cmd, category, repoName, includeGlobal);

        cmd.CommandText = $"""
            SELECT o.memory_id, o.namespace, o.document, o.category, o.repo_name, o.subdir,
                   o.tags_json, o.topic_key, o.links_json, o.stored_at, o.stored_by, o.relative_path,
                   v.vector_blob
            FROM obsidian_vectors v
            INNER JOIN obsidian_files o ON o.relative_path = v.relative_path
            {where};
            """;

        var scored = new List<MemoryRecord>();
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            if (reader.IsDBNull(12))
            {
                continue;
            }

            var blob = (byte[])reader.GetValue(12);
            var storedVec = HybridRrfRanker.BytesToFloatArray(blob);
            if (storedVec.Length != queryVector.Length)
            {
                continue;
            }

            var cosine = HybridRrfRanker.ComputeCosineSimilarity(queryVector, storedVec);
            if (cosine >= minScore)
            {
                scored.Add(ReadRecord(reader, Math.Round(cosine, 4)));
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
            where.Append(" AND o.category = @category");
            cmd.Parameters.AddWithValue("@category", cleanCat.ToLowerInvariant());
        }

        var cleanRepo = repoName?.Trim();
        if (!string.IsNullOrWhiteSpace(cleanRepo))
        {
            if (includeGlobal && !string.Equals(cleanRepo, VaultraConstants.DefaultRepoName, StringComparison.OrdinalIgnoreCase))
            {
                where.Append(" AND (o.repo_name = @repo OR o.repo_name = @globalRepo)");
                cmd.Parameters.AddWithValue("@repo", cleanRepo);
                cmd.Parameters.AddWithValue("@globalRepo", VaultraConstants.DefaultRepoName);
            }
            else
            {
                where.Append(" AND o.repo_name = @repo");
                cmd.Parameters.AddWithValue("@repo", cleanRepo);
            }
        }
    }

    private static MemoryRecord ReadRecord(SqliteDataReader reader, double? score)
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
        long? storedAt = reader.IsDBNull(9) ? null : reader.GetInt64(9);
        var storedBy = reader.IsDBNull(10) ? null : reader.GetString(10);
        var relPath = reader.IsDBNull(11) ? null : reader.GetString(11);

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
            GitTreeHash: null,
            BlueprintFingerprint: null,
            StoredAt: storedAt,
            StoredBy: storedBy,
            SourcePath: relPath);
    }

    private (string VaultRoot, string MemoryRoot) ResolveVaultPaths()
    {
        var vaultRoot = VaultPathGuard.CanonicalizeRoot(_obsidianOptions.VaultPath);
        var memoryRoot = VaultPathGuard.ResolveSafeSubdirectory(vaultRoot, _obsidianOptions.MemorySubfolder);
        return (vaultRoot, memoryRoot);
    }

    private static string InferNamespaceFromRelativePath(string vaultRoot, string memoryRoot, string fullFilePath, string defaultNs)
    {
        VaultPathGuard.EnsurePathWithinRoot(vaultRoot, fullFilePath);
        var relFromMemoryRoot = Path.GetRelativePath(memoryRoot, Path.GetFullPath(fullFilePath)).Replace('\\', '/');
        var slashIdx = relFromMemoryRoot.IndexOf('/');
        if (slashIdx > 0)
        {
            var firstFolder = relFromMemoryRoot[..slashIdx];
            if (!firstFolder.StartsWith('.') && firstFolder != "..")
            {
                return firstFolder;
            }
        }

        return defaultNs;
    }

    private static async Task WriteFileAtomicallyAsync(string canonicalRoot, string destinationPath, string content, CancellationToken ct)
    {
        var parentDir = Path.GetDirectoryName(destinationPath)!;
        VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, parentDir, allowExactRoot: true);
        VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, destinationPath);

        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, tempPath);
        try
        {
            await File.WriteAllTextAsync(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
            VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, parentDir, allowExactRoot: true);
            VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, destinationPath);
            VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, tempPath);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath) && !VaultPathGuard.IsReparsePoint(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                }
            }
        }
    }

    private static string ComputeSha256Hex(string content)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static IReadOnlyList<string> ParseStringArrayJson(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json == "[]")
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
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

    private async Task EnsureInitializedAsync(CancellationToken ct)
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

            var (vaultRoot, memoryRoot) = ResolveVaultPaths();
            VaultPathGuard.EnsureNoSymlinkEscape(vaultRoot, memoryRoot, allowExactRoot: true);
            Directory.CreateDirectory(memoryRoot);

            SqlScriptRunner.EnsureSqliteDirectoryExists(_obsidianOptions.SidecarIndexPath);
            await SqlScriptRunner.ExecuteSchemaScriptAsync(
                typeof(ObsidianSidecarSchema).Assembly,
                ObsidianSidecarSchema.EmbeddedSqlResourceName,
                ObsidianSidecarSchema.MigrationFileName,
                _sidecarConnectionString,
                ct).ConfigureAwait(false);

            if (_obsidianOptions.WatchFileChanges)
            {
                TryStartWatcher(memoryRoot);
            }

            _initialized = true;
        }
        finally
        {
            _initLock.Release();
        }
    }

    private void TryStartWatcher(string memoryRoot)
    {
        try
        {
            var watcher = new FileSystemWatcher(memoryRoot, "*.md")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime | NotifyFilters.Size
            };

            watcher.Changed += (_, _) => _dirty = true;
            watcher.Created += (_, _) => _dirty = true;
            watcher.Deleted += (_, _) => _dirty = true;
            watcher.Renamed += (_, _) => _dirty = true;
            watcher.Error += (_, _) => _dirty = true;
            watcher.EnableRaisingEvents = true;
            _watcher = watcher;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not start FileSystemWatcher on Obsidian vault; incremental sync on demand remains active.");
        }
    }

    private async Task<SqliteConnection> OpenConnectionAsync(CancellationToken ct)
    {
        var conn = new SqliteConnection(_sidecarConnectionString);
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

    public bool HasPendingWatcherChanges => _dirty;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _watcher?.Dispose();
        _watcher = null;
        _initLock.Dispose();
        _syncLock.Dispose();
    }
}
