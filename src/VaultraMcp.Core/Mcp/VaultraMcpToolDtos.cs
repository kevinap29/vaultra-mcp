using System.Text.Json.Serialization;
using VaultraMcp.Abstractions;

namespace VaultraMcp.Core.Mcp;

public sealed record MemorySearchHitToolDto(
    [property: JsonPropertyName("point_id")] string PointId,
    [property: JsonPropertyName("score")] double? Score,
    [property: JsonPropertyName("document")] string Document,
    [property: JsonPropertyName("category")] string? Category,
    [property: JsonPropertyName("repo_name")] string? RepoName,
    [property: JsonPropertyName("tags")] IReadOnlyList<string> Tags,
    [property: JsonPropertyName("topic_key")] string? TopicKey,
    [property: JsonPropertyName("links")] IReadOnlyList<string> Links,
    [property: JsonPropertyName("stored_at")] long? StoredAt,
    [property: JsonPropertyName("stored_by")] string? StoredBy);

public sealed record MemorySearchToolOutput(
    [property: JsonPropertyName("collection")] string Collection,
    [property: JsonPropertyName("namespace")] string Namespace,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("search_mode")] string SearchMode,
    [property: JsonPropertyName("hits")] IReadOnlyList<MemorySearchHitToolDto> Hits);

public sealed record MemoryStoreMetadataToolDto(
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("repo_name")] string RepoName,
    [property: JsonPropertyName("subdir")] string Subdir,
    [property: JsonPropertyName("tags")] IReadOnlyList<string> Tags,
    [property: JsonPropertyName("topic_key")] string? TopicKey,
    [property: JsonPropertyName("links")] IReadOnlyList<string> Links,
    [property: JsonPropertyName("stored_at")] long StoredAt,
    [property: JsonPropertyName("stored_by")] string StoredBy);

public sealed record MemoryStoreToolOutput(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("point_id")] string PointId,
    [property: JsonPropertyName("collection")] string Collection,
    [property: JsonPropertyName("namespace")] string Namespace,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("metadata")] MemoryStoreMetadataToolDto Metadata);

public sealed record MemoryForgetToolOutput(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("point_id")] string PointId,
    [property: JsonPropertyName("document_preview")] string? DocumentPreview,
    [property: JsonPropertyName("category")] string? Category,
    [property: JsonPropertyName("repo_name")] string? RepoName,
    [property: JsonPropertyName("stored_at")] long? StoredAt,
    [property: JsonPropertyName("message")] string Message);

public sealed record MemoryStatusToolOutput(
    [property: JsonPropertyName("version")] string Version,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("embedding_provider")] string EmbeddingProvider,
    [property: JsonPropertyName("embedding_model")] string EmbeddingModel,
    [property: JsonPropertyName("search_modes")] IReadOnlyList<string> SearchModes,
    [property: JsonPropertyName("default_namespace")] string DefaultNamespace,
    [property: JsonPropertyName("allowed_categories")] IReadOnlyList<string> AllowedCategories,
    [property: JsonPropertyName("mirror_enabled")] bool MirrorEnabled,
    [property: JsonPropertyName("delete_enabled")] bool DeleteEnabled,
    [property: JsonPropertyName("capabilities")] MemoryStoreCapabilities Capabilities);

public sealed record MemoryRecordToolDto(
    [property: JsonPropertyName("point_id")] string PointId,
    [property: JsonPropertyName("document")] string Document,
    [property: JsonPropertyName("category")] string? Category,
    [property: JsonPropertyName("repo_name")] string? RepoName,
    [property: JsonPropertyName("subdir")] string? Subdir,
    [property: JsonPropertyName("tags")] IReadOnlyList<string> Tags,
    [property: JsonPropertyName("topic_key")] string? TopicKey,
    [property: JsonPropertyName("links")] IReadOnlyList<string> Links,
    [property: JsonPropertyName("stored_at")] long? StoredAt,
    [property: JsonPropertyName("stored_by")] string? StoredBy,
    [property: JsonPropertyName("source_path")] string? SourcePath);

public sealed record MemoryListToolOutput(
    [property: JsonPropertyName("collection")] string Collection,
    [property: JsonPropertyName("namespace")] string Namespace,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("total_returned")] int TotalReturned,
    [property: JsonPropertyName("next_offset")] string? NextOffset,
    [property: JsonPropertyName("records")] IReadOnlyList<MemoryRecordToolDto> Records);

public sealed record MemoryGetToolOutput(
    [property: JsonPropertyName("collection")] string Collection,
    [property: JsonPropertyName("namespace")] string Namespace,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("record")] MemoryRecordToolDto Record);

public sealed record MemoryForgetBatchItemToolDto(
    [property: JsonPropertyName("point_id")] string PointId,
    [property: JsonPropertyName("document_preview")] string? DocumentPreview,
    [property: JsonPropertyName("category")] string? Category,
    [property: JsonPropertyName("repo_name")] string? RepoName,
    [property: JsonPropertyName("stored_at")] long? StoredAt);

public sealed record MemoryForgetBatchToolOutput(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("namespace")] string Namespace,
    [property: JsonPropertyName("requested_count")] int RequestedCount,
    [property: JsonPropertyName("matched_count")] int MatchedCount,
    [property: JsonPropertyName("deleted_count")] int DeletedCount,
    [property: JsonPropertyName("not_found_ids")] IReadOnlyList<string> NotFoundIds,
    [property: JsonPropertyName("items")] IReadOnlyList<MemoryForgetBatchItemToolDto> Items,
    [property: JsonPropertyName("message")] string Message);

public sealed record MemoryNamespaceToolDto(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("writable")] bool Writable,
    [property: JsonPropertyName("count")] long Count,
    [property: JsonPropertyName("vector_size")] int? VectorSize,
    [property: JsonPropertyName("vector_distance")] string? VectorDistance,
    [property: JsonPropertyName("vector_name")] string? VectorName,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("provider_id")] string ProviderId,
    [property: JsonPropertyName("badge")] string? Badge);

public sealed record MemoryNamespacesToolOutput(
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("default_namespace")] string DefaultNamespace,
    [property: JsonPropertyName("supports_multiple_namespaces")] bool SupportsMultipleNamespaces,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("namespaces")] IReadOnlyList<MemoryNamespaceToolDto> Namespaces);

public sealed record MemoryNamespaceCreateToolOutput(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("provider")] string Provider,
    [property: JsonPropertyName("namespace")] MemoryNamespaceToolDto Namespace);
