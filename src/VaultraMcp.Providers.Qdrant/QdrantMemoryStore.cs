using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;

namespace VaultraMcp.Providers.Qdrant;

/// <summary>
/// Qdrant REST <see cref="IMemoryStore"/> supporting both <c>standard</c> and
/// <c>legacy-qdrant-flat</c> (100% backward compatible with <c>central-memory-mcp</c> / <c>agent_hub_memory</c>:
/// unnamed 384d Cosine vector, flat payload + legacy nested <c>metadata</c> read fallback,
/// keyword payload indexes on <c>category</c> &amp; <c>repo_name</c>, secondary collections marked <c>browse_only</c>).
/// </summary>
public sealed class QdrantMemoryStore : IMemoryStore
{
    private const int MaxBrowseScanPoints = 500;
    private const int ScrollBatchSize = 100;
    private const string SliceOffsetPrefix = "slice:";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly VaultraOptions _rootOptions;
    private readonly QdrantStorageOptions _qdrantOptions;
    private readonly ILogger<QdrantMemoryStore> _logger;
    private readonly bool _isLegacyFlat;

    public QdrantMemoryStore(
        HttpClient httpClient,
        IOptions<VaultraOptions> options,
        ILogger<QdrantMemoryStore> logger)
    {
        _httpClient = httpClient;
        _rootOptions = options.Value;
        _qdrantOptions = _rootOptions.Storage.Qdrant;
        _logger = logger;
        _isLegacyFlat = _qdrantOptions.IsLegacyFlatProfile();

        Capabilities = new MemoryStoreCapabilities(
            SupportsVectorSearch: true,
            SupportsFullTextSearch: false,
            SupportsHybridSearch: false,
            SupportsMultipleNamespaces: true,
            SupportsMarkdownSource: false,
            SupportsLinks: !_isLegacyFlat,
            RequiresUuidIds: true,
            LegacyQdrantFlatCompatible: _isLegacyFlat);
    }

    public string ProviderId => VaultraConstants.StorageProviders.Qdrant;

    public MemoryStoreCapabilities Capabilities { get; }

    public async Task<StoreHealthDto> CheckHealthAsync(CancellationToken ct = default)
    {
        try
        {
            using var resp = await _httpClient.GetAsync("/collections", ct).ConfigureAwait(false);
            if (resp.IsSuccessStatusCode)
            {
                return new StoreHealthDto(true, "Connected", _qdrantOptions.GetNormalizedProfile());
            }

            return new StoreHealthDto(false, $"Qdrant returned HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Qdrant health check failed.");
            return new StoreHealthDto(false, "Qdrant connection unavailable.");
        }
    }

    public async Task<IReadOnlyList<MemoryNamespaceInfo>> ListNamespacesAsync(CancellationToken ct = default)
    {
        using var resp = await _httpClient.GetAsync("/collections", ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        using var doc = await JsonDocument.ParseAsync(
            await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
            cancellationToken: ct).ConfigureAwait(false);

        var names = new List<string>();
        if (doc.RootElement.TryGetProperty("result", out var resultEl) &&
            resultEl.TryGetProperty("collections", out var colsEl) &&
            colsEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in colsEl.EnumerateArray())
            {
                if (item.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                {
                    var name = nameEl.GetString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        names.Add(name);
                    }
                }
            }
        }

        var primary = _rootOptions.Storage.GetEffectiveDefaultNamespace();
        var list = new List<MemoryNamespaceInfo>(names.Count);
        foreach (var name in names
                     .OrderBy(n => !string.Equals(n, primary, StringComparison.Ordinal))
                     .ThenBy(n => n, StringComparer.Ordinal))
        {
            var info = await GetNamespaceInfoAsync(name, ct).ConfigureAwait(false);
            if (info is not null)
            {
                list.Add(info);
            }
        }

        return list;
    }

    public async Task<MemoryNamespaceInfo?> GetNamespaceInfoAsync(string namespaceName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(namespaceName))
        {
            return null;
        }

        using var resp = await _httpClient.GetAsync($"/collections/{Uri.EscapeDataString(namespaceName)}", ct).ConfigureAwait(false);
        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        resp.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(
            await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
            cancellationToken: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("result", out var result))
        {
            return null;
        }

        var status = result.TryGetProperty("status", out var statusEl) ? statusEl.GetString() ?? "unknown" : "unknown";
        var pointsCount = result.TryGetProperty("points_count", out var ptsEl) && ptsEl.ValueKind == JsonValueKind.Number
            ? ptsEl.GetInt64()
            : 0L;

        int? vectorSize = null;
        string? vectorDistance = null;
        string? vectorName = null;
        var isUnnamed = false;

        if (result.TryGetProperty("config", out var cfgEl) &&
            cfgEl.TryGetProperty("params", out var paramsEl) &&
            paramsEl.TryGetProperty("vectors", out var vectorsEl) &&
            vectorsEl.ValueKind == JsonValueKind.Object)
        {
            if (vectorsEl.TryGetProperty("size", out var sizeEl) && sizeEl.ValueKind == JsonValueKind.Number)
            {
                vectorSize = sizeEl.GetInt32();
                vectorDistance = vectorsEl.TryGetProperty("distance", out var distEl) ? distEl.GetString() : null;
                isUnnamed = true;
            }
            else
            {
                foreach (var prop in vectorsEl.EnumerateObject())
                {
                    vectorName = prop.Name;
                    if (prop.Value.ValueKind == JsonValueKind.Object)
                    {
                        if (prop.Value.TryGetProperty("size", out var namedSize) && namedSize.ValueKind == JsonValueKind.Number)
                        {
                            vectorSize = namedSize.GetInt32();
                        }

                        if (prop.Value.TryGetProperty("distance", out var namedDist))
                        {
                            vectorDistance = namedDist.GetString();
                        }
                    }

                    break;
                }
            }
        }

        var primary = _rootOptions.Storage.GetEffectiveDefaultNamespace();
        var isPrimary = string.Equals(namespaceName, primary, StringComparison.Ordinal);

        string mode;
        string badge;
        if (_isLegacyFlat)
        {
            var isLegacyCompatible = isUnnamed &&
                                     vectorSize == VaultraConstants.DefaultEmbeddingDimensions &&
                                     string.Equals(vectorDistance, VaultraConstants.DefaultVectorDistance, StringComparison.OrdinalIgnoreCase);

            if (isPrimary && isLegacyCompatible)
            {
                mode = VaultraConstants.NamespaceModeFull;
                badge = "Legacy Compat";
            }
            else
            {
                mode = VaultraConstants.NamespaceModeBrowseOnly;
                badge = "Browse Only";
            }
        }
        else
        {
            var expectedDist = string.IsNullOrWhiteSpace(_qdrantOptions.VectorDistance)
                ? VaultraConstants.DefaultVectorDistance
                : _qdrantOptions.VectorDistance;
            var isStandardCompatible = isUnnamed &&
                                       vectorSize is > 0 &&
                                       string.Equals(vectorDistance, expectedDist, StringComparison.OrdinalIgnoreCase);

            if (isStandardCompatible)
            {
                mode = VaultraConstants.NamespaceModeFull;
                badge = "Qdrant";
            }
            else
            {
                mode = VaultraConstants.NamespaceModeBrowseOnly;
                badge = "Browse Only";
            }
        }

        return new MemoryNamespaceInfo(
            Name: namespaceName,
            Mode: mode,
            Count: pointsCount,
            VectorSize: vectorSize,
            VectorDistance: vectorDistance,
            VectorName: vectorName,
            Status: status,
            ProviderId: ProviderId,
            Badge: badge);
    }

    public async Task EnsureNamespaceAsync(string namespaceName, int? vectorDimensions, CancellationToken ct = default)
    {
        var collection = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();

        var existing = await GetNamespaceInfoAsync(collection, ct).ConfigureAwait(false);
        if (existing is not null)
        {
            return;
        }

        var size = _isLegacyFlat
            ? VaultraConstants.DefaultEmbeddingDimensions
            : vectorDimensions is > 0
                ? vectorDimensions.Value
                : Math.Max(1, _qdrantOptions.VectorDimensions);

        var distance = _isLegacyFlat
            ? VaultraConstants.DefaultVectorDistance
            : string.IsNullOrWhiteSpace(_qdrantOptions.VectorDistance)
                ? VaultraConstants.DefaultVectorDistance
                : _qdrantOptions.VectorDistance.Trim();

        var createBody = new
        {
            vectors = new
            {
                size,
                distance
            }
        };

        using var createResp = await _httpClient.PutAsJsonAsync(
            $"/collections/{Uri.EscapeDataString(collection)}",
            createBody,
            JsonOptions,
            ct).ConfigureAwait(false);
        createResp.EnsureSuccessStatusCode();

        foreach (var field in new[] { "category", "repo_name" })
        {
            using var idxResp = await _httpClient.PutAsJsonAsync(
                $"/collections/{Uri.EscapeDataString(collection)}/index?wait=true",
                new { field_name = field, field_schema = "keyword" },
                JsonOptions,
                ct).ConfigureAwait(false);
            idxResp.EnsureSuccessStatusCode();
        }
    }

    public async Task<IReadOnlyList<MemoryRecord>> SearchAsync(MemorySearchRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.QueryVector is null || request.QueryVector.Length == 0)
        {
            return [];
        }

        var collection = string.IsNullOrWhiteSpace(request.Namespace)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();

        var filter = BuildFilter(request.Category, request.RepoName, request.IncludeGlobal);
        var body = new Dictionary<string, object?>
        {
            ["query"] = request.QueryVector,
            ["limit"] = Math.Clamp(request.Limit, 1, 100),
            ["score_threshold"] = request.MinScore,
            ["with_payload"] = true
        };

        if (filter is not null)
        {
            body["filter"] = filter;
        }

        using var resp = await _httpClient.PostAsJsonAsync(
            $"/collections/{Uri.EscapeDataString(collection)}/points/query",
            body,
            JsonOptions,
            ct).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return [];
        }

        resp.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(
            await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
            cancellationToken: ct).ConfigureAwait(false);

        var hits = new List<MemoryRecord>();
        if (doc.RootElement.TryGetProperty("result", out var resultEl))
        {
            var pointsEl = resultEl.ValueKind == JsonValueKind.Object && resultEl.TryGetProperty("points", out var p)
                ? p
                : resultEl;

            if (pointsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pointsEl.EnumerateArray())
                {
                    hits.Add(ParsePoint(collection, item));
                }
            }
        }

        return hits;
    }

    public async Task<MemoryBrowseResult> BrowseAsync(MemoryBrowseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var collection = string.IsNullOrWhiteSpace(request.Namespace)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();
        var limit = Math.Clamp(request.Limit, 1, 100);

        var collected = await ScrollBoundedAsync(collection, request.Category, request.RepoName, request.IncludeGlobal, ct).ConfigureAwait(false);

        IEnumerable<MemoryRecord> items = collected;
        var searchText = request.QueryText?.Trim();
        if (!string.IsNullOrWhiteSpace(searchText))
        {
            items = items.Where(p =>
                p.Document.Contains(searchText, StringComparison.OrdinalIgnoreCase) ||
                (p.RepoName?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.Category?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false) ||
                (p.TopicKey?.Contains(searchText, StringComparison.OrdinalIgnoreCase) ?? false) ||
                p.Tags.Any(t => t.Contains(searchText, StringComparison.OrdinalIgnoreCase)));
        }

        var sortMode = string.IsNullOrWhiteSpace(request.Sort)
            ? VaultraConstants.MemorySortModes.Newest
            : request.Sort.Trim().ToLowerInvariant();

        var sorted = SortRecords(items, sortMode).ToList();
        var startIndex = ParseSliceOffset(request.Offset);
        var pageItems = sorted
            .Skip(startIndex)
            .Take(limit)
            .ToArray();

        var nextOffset = startIndex + pageItems.Length < sorted.Count
            ? $"{SliceOffsetPrefix}{startIndex + pageItems.Length}"
            : null;

        return new MemoryBrowseResult(pageItems, nextOffset);
    }

    public async Task<MemoryRecord?> GetByIdAsync(string namespaceName, string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        var collection = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();

        using var resp = await _httpClient.GetAsync(
            $"/collections/{Uri.EscapeDataString(collection)}/points/{Uri.EscapeDataString(id.Trim())}",
            ct).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        resp.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(
            await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
            cancellationToken: ct).ConfigureAwait(false);

        if (!doc.RootElement.TryGetProperty("result", out var resultEl) || resultEl.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return ParsePoint(collection, resultEl);
    }

    public async Task UpsertAsync(string namespaceName, MemoryRecord record, float[]? vector, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (vector is null || vector.Length == 0)
        {
            throw new InvalidOperationException("Qdrant storage requires a non-empty embedding vector.");
        }

        var collection = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();

        var flatPayload = new Dictionary<string, object?>
        {
            ["document"] = record.Document,
            ["category"] = record.Category ?? VaultraConstants.MemoryCategories.Note,
            ["repo_name"] = record.RepoName ?? VaultraConstants.DefaultRepoName,
            ["subdir"] = record.Subdir ?? VaultraConstants.DefaultSubdir,
            ["git_tree_hash"] = record.GitTreeHash,
            ["blueprint_fingerprint"] = record.BlueprintFingerprint,
            ["tags"] = record.Tags,
            ["topic_key"] = record.TopicKey,
            ["stored_at"] = record.StoredAt ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            ["stored_by"] = record.StoredBy ?? VaultraConstants.DefaultStoredBy
        };

        if (!_isLegacyFlat)
        {
            flatPayload["links"] = record.Links;
        }

        var body = new
        {
            points = new[]
            {
                new
                {
                    id = record.Id,
                    vector,
                    payload = flatPayload
                }
            }
        };

        using var resp = await _httpClient.PutAsJsonAsync(
            $"/collections/{Uri.EscapeDataString(collection)}/points?wait=true",
            body,
            JsonOptions,
            ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
    }

    public async Task<bool> DeleteAsync(string namespaceName, string id, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var collection = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();

        if (!await EnsureWritableOrMissingAsync(collection, ct).ConfigureAwait(false))
        {
            return false;
        }

        var trimmedId = id.Trim();
        object idValue = ulong.TryParse(trimmedId, out var numericId) ? numericId : trimmedId;
        var body = new { points = new[] { idValue } };

        using var resp = await _httpClient.PostAsJsonAsync(
            $"/collections/{Uri.EscapeDataString(collection)}/points/delete?wait=true",
            body,
            JsonOptions,
            ct).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Qdrant delete failed with HTTP {(int)resp.StatusCode}.");
        }

        return true;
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

        var collection = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();

        if (!await EnsureWritableOrMissingAsync(collection, ct).ConfigureAwait(false))
        {
            return 0;
        }

        var idValues = cleanedIds
            .Select(id => ulong.TryParse(id, out var numericId) ? (object)numericId : id)
            .ToArray();
        var body = new { points = idValues };

        using var resp = await _httpClient.PostAsJsonAsync(
            $"/collections/{Uri.EscapeDataString(collection)}/points/delete?wait=true",
            body,
            JsonOptions,
            ct).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return 0;
        }

        if (!resp.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Qdrant batch delete failed with HTTP {(int)resp.StatusCode}.");
        }

        return cleanedIds.Length;
    }

    private async Task<bool> EnsureWritableOrMissingAsync(string collection, CancellationToken ct)
    {
        var primary = _rootOptions.Storage.GetEffectiveDefaultNamespace();
        if (_isLegacyFlat && !string.Equals(collection, primary, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Target Qdrant collection is browse_only and cannot be modified.");
        }

        var nsInfo = await GetNamespaceInfoAsync(collection, ct).ConfigureAwait(false);
        if (nsInfo is null)
        {
            return false;
        }

        if (string.Equals(nsInfo.Mode, VaultraConstants.NamespaceModeBrowseOnly, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Target Qdrant collection is browse_only and cannot be modified.");
        }

        return true;
    }

    private async Task<List<MemoryRecord>> ScrollBoundedAsync(
        string collection,
        string? category,
        string? repoName,
        bool includeGlobal,
        CancellationToken ct)
    {
        var results = new List<MemoryRecord>();
        string? qdrantOffset = null;

        while (results.Count < MaxBrowseScanPoints)
        {
            var batchLimit = Math.Min(ScrollBatchSize, MaxBrowseScanPoints - results.Count);
            var (points, nextOffset) = await ScrollPageAsync(collection, category, repoName, includeGlobal, batchLimit, qdrantOffset, ct)
                .ConfigureAwait(false);

            if (points.Count == 0)
            {
                break;
            }

            results.AddRange(points);
            if (string.IsNullOrWhiteSpace(nextOffset))
            {
                break;
            }

            qdrantOffset = nextOffset;
        }

        return results;
    }

    private async Task<(IReadOnlyList<MemoryRecord> Points, string? NextOffset)> ScrollPageAsync(
        string collection,
        string? category,
        string? repoName,
        bool includeGlobal,
        int limit,
        string? offset,
        CancellationToken ct)
    {
        var filter = BuildFilter(category, repoName, includeGlobal);
        var body = new Dictionary<string, object?>
        {
            ["limit"] = Math.Clamp(limit, 1, 100),
            ["with_payload"] = true,
            ["with_vector"] = false
        };

        if (filter is not null)
        {
            body["filter"] = filter;
        }

        if (!string.IsNullOrWhiteSpace(offset))
        {
            if (ulong.TryParse(offset, out var numericOffset))
            {
                body["offset"] = numericOffset;
            }
            else
            {
                body["offset"] = offset;
            }
        }

        using var resp = await _httpClient.PostAsJsonAsync(
            $"/collections/{Uri.EscapeDataString(collection)}/points/scroll",
            body,
            JsonOptions,
            ct).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return ([], null);
        }

        resp.EnsureSuccessStatusCode();
        using var doc = await JsonDocument.ParseAsync(
            await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false),
            cancellationToken: ct).ConfigureAwait(false);

        var points = new List<MemoryRecord>();
        string? nextOffset = null;

        if (doc.RootElement.TryGetProperty("result", out var resultEl) && resultEl.ValueKind == JsonValueKind.Object)
        {
            if (resultEl.TryGetProperty("points", out var ptsEl) && ptsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in ptsEl.EnumerateArray())
                {
                    points.Add(ParsePoint(collection, item));
                }
            }

            if (resultEl.TryGetProperty("next_page_offset", out var offsetEl) &&
                offsetEl.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                nextOffset = offsetEl.ValueKind == JsonValueKind.String
                    ? offsetEl.GetString()
                    : offsetEl.GetRawText();
            }
        }

        return (points, nextOffset);
    }

    internal static object? BuildFilter(string? category, string? repoName, bool includeGlobal)
    {
        var must = new List<object>();

        var cleanCategory = category?.Trim();
        if (!string.IsNullOrWhiteSpace(cleanCategory) &&
            !string.Equals(cleanCategory, VaultraConstants.MemoryCategories.Any, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(cleanCategory, "All", StringComparison.OrdinalIgnoreCase))
        {
            must.Add(new
            {
                key = "category",
                match = new { value = cleanCategory }
            });
        }

        var cleanRepo = repoName?.Trim();
        if (!string.IsNullOrWhiteSpace(cleanRepo))
        {
            if (includeGlobal && !string.Equals(cleanRepo, VaultraConstants.DefaultRepoName, StringComparison.Ordinal))
            {
                must.Add(new
                {
                    key = "repo_name",
                    match = new { any = new[] { cleanRepo, VaultraConstants.DefaultRepoName } }
                });
            }
            else
            {
                must.Add(new
                {
                    key = "repo_name",
                    match = new { value = cleanRepo }
                });
            }
        }

        return must.Count > 0 ? new { must } : null;
    }

    internal static MemoryRecord ParsePoint(string collectionName, JsonElement item)
    {
        var pointId = item.TryGetProperty("id", out var idEl)
            ? (idEl.ValueKind == JsonValueKind.String ? idEl.GetString() ?? string.Empty : idEl.GetRawText())
            : string.Empty;

        double? score = item.TryGetProperty("score", out var scoreEl) && scoreEl.ValueKind == JsonValueKind.Number
            ? Math.Round(scoreEl.GetDouble(), 4)
            : null;

        var payload = item.TryGetProperty("payload", out var payloadEl) && payloadEl.ValueKind == JsonValueKind.Object
            ? payloadEl.Clone()
            : JsonDocument.Parse("{}").RootElement.Clone();

        // Support both flat payload (agent_hub_memory) and nested metadata payload (legacy mcp-server-qdrant)
        var document = ReadString(payload, "document") ?? string.Empty;
        var metadata = payload.TryGetProperty("metadata", out var metaEl) && metaEl.ValueKind == JsonValueKind.Object
            ? metaEl
            : (JsonElement?)null;

        var category = ReadString(payload, "category") ?? (metadata.HasValue ? ReadString(metadata.Value, "category") : null);
        var repoName = ReadString(payload, "repo_name") ?? (metadata.HasValue ? ReadString(metadata.Value, "repo_name") : null);
        var subdir = ReadString(payload, "subdir") ?? (metadata.HasValue ? ReadString(metadata.Value, "subdir") : null);
        var topicKey = ReadString(payload, "topic_key") ?? (metadata.HasValue ? ReadString(metadata.Value, "topic_key") : null);
        var storedBy = ReadString(payload, "stored_by") ?? (metadata.HasValue ? ReadString(metadata.Value, "stored_by") : null);
        var storedAt = ReadLong(payload, "stored_at") ?? (metadata.HasValue ? ReadLong(metadata.Value, "stored_at") : null);
        var gitTreeHash = ReadString(payload, "git_tree_hash") ?? (metadata.HasValue ? ReadString(metadata.Value, "git_tree_hash") : null);
        var blueprintFp = ReadString(payload, "blueprint_fingerprint") ?? (metadata.HasValue ? ReadString(metadata.Value, "blueprint_fingerprint") : null);

        var tags = ReadStringList(payload, "tags");
        if (tags.Count == 0 && metadata.HasValue)
        {
            tags = ReadStringList(metadata.Value, "tags");
        }

        var links = ReadStringList(payload, "links");
        if (links.Count == 0 && metadata.HasValue)
        {
            links = ReadStringList(metadata.Value, "links");
        }

        return new MemoryRecord(
            Id: pointId,
            Namespace: collectionName,
            Score: score,
            Document: document,
            Category: category,
            RepoName: repoName,
            Subdir: subdir,
            Tags: tags,
            TopicKey: topicKey,
            Links: links,
            GitTreeHash: gitTreeHash,
            BlueprintFingerprint: blueprintFp,
            StoredAt: storedAt,
            StoredBy: storedBy,
            SourcePath: null,
            RawPayload: payload);
    }

    private static string? ReadString(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
        {
            return el.GetString();
        }

        return null;
    }

    private static long? ReadLong(JsonElement obj, string name)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out var val))
        {
            return val;
        }

        return null;
    }

    internal static IReadOnlyList<string> ReadStringList(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var val = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(val) && seen.Add(val))
                {
                    list.Add(val);
                }
            }
        }

        return list;
    }

    private static IEnumerable<MemoryRecord> SortRecords(IEnumerable<MemoryRecord> records, string sortMode)
    {
        return sortMode switch
        {
            VaultraConstants.MemorySortModes.Oldest => records
                .OrderByDescending(p => p.StoredAt.HasValue)
                .ThenBy(p => p.StoredAt ?? long.MaxValue)
                .ThenBy(p => p.Id, StringComparer.Ordinal),

            VaultraConstants.MemorySortModes.ScoreDesc => records
                .OrderByDescending(p => p.Score.HasValue)
                .ThenByDescending(p => p.Score ?? double.MinValue)
                .ThenByDescending(p => p.StoredAt ?? long.MinValue)
                .ThenBy(p => p.Id, StringComparer.Ordinal),

            VaultraConstants.MemorySortModes.RepoAsc => records
                .OrderBy(p => string.IsNullOrWhiteSpace(p.RepoName) ? "\uffff" : p.RepoName, StringComparer.OrdinalIgnoreCase)
                .ThenByDescending(p => p.StoredAt ?? long.MinValue)
                .ThenBy(p => p.Id, StringComparer.Ordinal),

            _ => records
                .OrderByDescending(p => p.StoredAt.HasValue)
                .ThenByDescending(p => p.StoredAt ?? long.MinValue)
                .ThenBy(p => p.Id, StringComparer.Ordinal)
        };
    }

    private static int ParseSliceOffset(string? offset)
    {
        if (string.IsNullOrWhiteSpace(offset) ||
            !offset.StartsWith(SliceOffsetPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        return int.TryParse(offset[SliceOffsetPrefix.Length..], out var parsed) && parsed > 0
            ? parsed
            : 0;
    }
}
