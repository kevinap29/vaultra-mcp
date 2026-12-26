using System.Text.Json;

namespace VaultraMcp.Abstractions;

public sealed record MemoryStoreCapabilities(
    bool SupportsVectorSearch,
    bool SupportsFullTextSearch,
    bool SupportsHybridSearch,
    bool SupportsMultipleNamespaces,
    bool SupportsMarkdownSource,
    bool SupportsLinks,
    bool RequiresUuidIds,
    bool LegacyQdrantFlatCompatible);

public sealed record StoreHealthDto(
    bool IsHealthy,
    string Message,
    string? Detail = null);

public sealed record MemoryNamespaceInfo(
    string Name,
    string Mode,
    long Count,
    int? VectorSize,
    string? VectorDistance,
    string? VectorName,
    string Status,
    string ProviderId,
    string? Badge = null);

public sealed record MemoryRecord(
    string Id,
    string Namespace,
    double? Score,
    string Document,
    string? Category,
    string? RepoName,
    string? Subdir,
    IReadOnlyList<string> Tags,
    string? TopicKey,
    IReadOnlyList<string> Links,
    string? GitTreeHash,
    string? BlueprintFingerprint,
    long? StoredAt,
    string? StoredBy,
    string? SourcePath = null,
    JsonElement? RawPayload = null);

public sealed record MemorySearchRequest(
    string Namespace,
    string QueryText,
    float[]? QueryVector,
    string? Category = null,
    string? RepoName = null,
    bool IncludeGlobal = true,
    int Limit = 5,
    float MinScore = 0.72f,
    string SearchMode = "auto");

public sealed record MemoryBrowseRequest(
    string Namespace,
    string? QueryText = null,
    string? Category = null,
    string? RepoName = null,
    bool IncludeGlobal = false,
    int Limit = 20,
    string? Offset = null,
    string? Sort = null);

public sealed record MemoryBrowseResult(
    IReadOnlyList<MemoryRecord> Records,
    string? NextOffset = null);

public interface IMemoryStore
{
    string ProviderId { get; }

    MemoryStoreCapabilities Capabilities { get; }

    Task<StoreHealthDto> CheckHealthAsync(CancellationToken ct = default);

    Task<IReadOnlyList<MemoryNamespaceInfo>> ListNamespacesAsync(CancellationToken ct = default);

    Task<MemoryNamespaceInfo?> GetNamespaceInfoAsync(string namespaceName, CancellationToken ct = default);

    Task EnsureNamespaceAsync(string namespaceName, int? vectorDimensions, CancellationToken ct = default);

    Task<IReadOnlyList<MemoryRecord>> SearchAsync(MemorySearchRequest request, CancellationToken ct = default);

    Task<MemoryBrowseResult> BrowseAsync(MemoryBrowseRequest request, CancellationToken ct = default);

    Task<MemoryRecord?> GetByIdAsync(string namespaceName, string id, CancellationToken ct = default);

    Task UpsertAsync(string namespaceName, MemoryRecord record, float[]? vector, CancellationToken ct = default);

    Task<bool> DeleteAsync(string namespaceName, string id, CancellationToken ct = default);

    Task<int> DeleteManyAsync(string namespaceName, IReadOnlyList<string> ids, CancellationToken ct = default);
}
