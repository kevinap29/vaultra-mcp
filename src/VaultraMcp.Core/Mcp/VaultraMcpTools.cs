using System.ComponentModel;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Mediator;
using VaultraMcp.Core.Features.Memories;
using VaultraMcp.Core.Infrastructure.Auth;

namespace VaultraMcp.Core.Mcp;

[McpServerToolType]
public sealed class VaultraMcpTools(
    IMediator mediator,
    IOptions<VaultraOptions> options,
    IHttpContextAccessor? httpContextAccessor = null)
{
    public const string ServerInstructions =
        "Vaultra MCP provides pluggable local-first and self-hosted AI agent memory across SQLite Hybrid (FTS5 + Vector RRF), Qdrant, or Obsidian Markdown vaults. " +
        "Workflow: call memory_status to inspect active providers, search modes, allowed categories, and delete_enabled; " +
        "use memory_namespaces to list/inspect namespaces and memory_namespace_create to ensure isolated namespaces; " +
        "use memory_search before scanning files to retrieve relevant blueprints, decisions, patterns, notes, or references, " +
        "memory_list to paginate/browse stored records without a semantic query, and memory_get to fetch a full record by point_id; " +
        "use memory_store to upsert decisions, patterns, blueprints, notes, or references (never store raw secrets or credentials); " +
        "use memory_forget (single) or memory_forget_batch (1..50 IDs) only when removing obsolete records via the two-step gate (confirm=false preview first, then confirm=true; requires AllowRemoteDelete or AllowStdioDelete).";

    internal static readonly JsonSerializerOptions JsonOptions = CreateReadOnlyJsonOptions();

    internal static JsonSerializerOptions CreateMutableJsonOptions() =>
        new(JsonSerializerDefaults.Web)
        {
            TypeInfoResolver = new DefaultJsonTypeInfoResolver()
        };

    private static JsonSerializerOptions CreateReadOnlyJsonOptions()
    {
        var opts = CreateMutableJsonOptions();
        opts.MakeReadOnly();
        return opts;
    }

    [McpServerTool(
        Name = "memory_search",
        Title = "Search Memories",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(MemorySearchToolOutput))]
    [Description(
        "Read-only memory search with no state changes or side effects. Use before scanning files to retrieve stored blueprints, architectural decisions, patterns, notes, or references (HTTP /mcp requires Bearer auth; local --stdio requires no auth). " +
        "Search modes ('search_mode'): 'auto' (default; runs 'hybrid' RRF when embeddings are active and falls back to 'lexical' FTS5 when embedding provider is 'none'), " +
        "'hybrid' (best for mixed conceptual + exact code/symbol queries), 'semantic' (abstract conceptual queries; requires an active embedding provider), " +
        "and 'lexical' (exact keywords, identifiers, or error codes without embeddings). " +
        "Filters: 'repo_name' narrows to one repository ('include_global=true' also includes 'global' memories; set false for repo-only), 'min_score' (0.0..1.0) drops low-relevance hits, " +
        "and empty 'namespace' searches the configured default namespace. " +
        "Returns JSON { collection, namespace, provider, search_mode, hits: [{ point_id, score, document, category, repo_name, tags, topic_key, links, stored_at, stored_by }] } " +
        "sorted descending by 'score', or hits: [] when nothing exceeds 'min_score' (errors return { errorCode, message, validationErrors } with IsError=true: 'VALIDATION_FAILED', 'EMBEDDING_UNAVAILABLE', 'STORAGE_ERROR').")]
    public async Task<CallToolResult> MemorySearchAsync(
        [Description("Search query text (1..4000 characters).")]
        [MinLength(1), MaxLength(4000)]
        string query,
        [Description("Filter category (e.g., 'blueprint', 'decision', 'pattern', 'note', 'reference', or 'any'; default 'any'). Call memory_status to list allowed categories.")]
        [MaxLength(64)]
        string category = "any",
        [Description("Optional repository name filter (empty string searches all repositories; max 128 characters).")]
        [MaxLength(128)]
        string repo_name = "",
        [Description("When repo_name is set, also include 'global' memories (default true; set false for repo-only matches).")]
        bool include_global = true,
        [Description("Maximum hits to return (1..20, default 5).")]
        [Range(1, 20)]
        int limit = 5,
        [Description("Minimum similarity/relevance threshold (0.0..1.0, default 0.72); hits below this score are omitted.")]
        [Range(0.0, 1.0)]
        float min_score = 0.72f,
        [Description("Optional target namespace/collection (empty searches the configured default namespace; max 64 characters).")]
        [MaxLength(64)]
        string @namespace = "",
        [Description("Search mode: 'auto' (hybrid when embeddings active, else lexical), 'hybrid', 'semantic' (requires embeddings), or 'lexical' (FTS5 only). Default 'auto'.")]
        [AllowedValues("auto", "hybrid", "semantic", "lexical")]
        string search_mode = "auto",
        CancellationToken ct = default)
    {
        var (clientLabel, _, sourceIp, _) = ResolveCallerContext();
        var result = await mediator.SendAsync(
            new SearchMemoryQuery(
                Query: query,
                Category: category,
                RepoName: repo_name,
                IncludeGlobal: include_global,
                Limit: limit,
                MinScore: min_score,
                Namespace: @namespace,
                SearchMode: search_mode,
                ClientLabel: clientLabel,
                SourceIp: sourceIp),
            ct).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ErrorResult(result.Error!);
        }

        var v = result.Value!;
        var payload = new MemorySearchToolOutput(
            Collection: v.Collection,
            Namespace: v.Namespace,
            Provider: v.Provider,
            SearchMode: v.SearchMode,
            Hits: v.Hits.Select(h => new MemorySearchHitToolDto(
                PointId: h.PointId,
                Score: h.Score,
                Document: h.Document,
                Category: h.Category,
                RepoName: h.RepoName,
                Tags: h.Tags,
                TopicKey: h.TopicKey,
                Links: h.Links,
                StoredAt: h.StoredAt,
                StoredBy: h.StoredBy)).ToArray());

        return OkResult(payload);
    }

    [McpServerTool(
        Name = "memory_store",
        Title = "Store Memory",
        ReadOnly = false,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(MemoryStoreToolOutput))]
    [Description(
        "Persist or upsert an architectural decision, blueprint, pattern, note, or reference across sessions using deterministic UUIDv5. " +
        "Secret-Guard: scans content, topic_key, tags, links, repo_name, subdir, and namespace before embedding or writing; if a secret or credential pattern is detected, aborts with IsError=true (errorCode='SECRET_BLOCKED') and performs no embedding and no write. " +
        "UUIDv5 deduplication & overwrite: supplying an existing topic_key within the same category, repo_name, subdir, and namespace produces the same deterministic UUIDv5 and fully overwrites/replaces (does not merge) the existing record; omitting topic_key deduplicates by content hash (or repo_name/subdir for 'blueprint'). " +
        "Namespace, auth & side effects: empty namespace targets the configured default namespace (auto-created on SQLite/Obsidian; browse_only namespaces reject writes with 'NAMESPACE_BROWSE_ONLY'); if optional Obsidian Mode B one-way mirror is enabled, also writes/updates a managed .md projection; HTTP /mcp requires Bearer auth (OAuth 2.1 or PAT), while local --stdio requires no auth. " +
        "Returns JSON { status, point_id, collection, namespace, provider, metadata: { category, repo_name, subdir, tags, topic_key, links, stored_at, stored_by } } on success, or { errorCode, message, validationErrors } with IsError=true on failure ('VALIDATION_FAILED', 'SECRET_BLOCKED', 'NAMESPACE_BROWSE_ONLY', 'EMBEDDING_UNAVAILABLE', 'STORAGE_ERROR').")]
    public async Task<CallToolResult> MemoryStoreAsync(
        [Description("Memory text content to store (1..32000 characters; scanned by Secret-Guard, must not contain raw secrets or credentials).")]
        [MinLength(1), MaxLength(32000)]
        string content,
        [Description("Memory category (e.g., 'blueprint', 'decision', 'pattern', 'note', 'reference'; 1..64 characters). Call memory_status to list allowed categories.")]
        [MinLength(1), MaxLength(64)]
        string category,
        [Description("Repository name scope (default 'global'; max 128 characters).")]
        [MaxLength(128)]
        string repo_name = "global",
        [Description("Optional relative subdirectory within repo_name (default '.'; max 256 characters).")]
        [MaxLength(256)]
        string subdir = ".",
        [Description("Optional keyword tags (up to 50 items, max 64 characters each; scanned by Secret-Guard).")]
        [MaxLength(50)]
        string[]? tags = null,
        [Description("Optional stable topic key for deterministic UUIDv5 upsert (max 128 characters). Reusing a topic_key within the same category/repo_name/subdir/namespace fully overwrites the existing record.")]
        [MaxLength(128)]
        string topic_key = "",
        [Description("Optional related memory links or note titles for [[wikilinks]] and graph links (up to 100 items, max 256 characters each; scanned by Secret-Guard).")]
        [MaxLength(100)]
        string[]? links = null,
        [Description("Optional target namespace/collection (empty targets the configured default namespace; auto-created on SQLite/Obsidian; browse_only namespaces reject writes; max 64 characters).")]
        [MaxLength(64)]
        string @namespace = "",
        CancellationToken ct = default)
    {
        var (clientLabel, storedBy, sourceIp, _) = ResolveCallerContext();
        var result = await mediator.SendAsync(
            new StoreMemoryCommand(
                Namespace: @namespace,
                Content: content,
                Category: category,
                RepoName: repo_name,
                Subdir: subdir,
                Tags: tags,
                TopicKey: topic_key,
                Links: links,
                StoredBy: storedBy,
                ClientLabel: clientLabel,
                AuditCategory: VaultraConstants.AuditCategories.McpTools,
                SourceIp: sourceIp),
            ct).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ErrorResult(result.Error!);
        }

        var v = result.Value!;
        var payload = new MemoryStoreToolOutput(
            Status: v.Status,
            PointId: v.PointId,
            Collection: v.Collection,
            Namespace: v.Namespace,
            Provider: v.Provider,
            Metadata: new MemoryStoreMetadataToolDto(
                Category: v.Category,
                RepoName: v.RepoName,
                Subdir: v.Subdir,
                Tags: v.Tags,
                TopicKey: v.TopicKey,
                Links: v.Links,
                StoredAt: v.StoredAt,
                StoredBy: v.StoredBy));

        return OkResult(payload);
    }

    [McpServerTool(
        Name = "memory_forget",
        Title = "Forget Memory",
        ReadOnly = false,
        Destructive = true,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(MemoryForgetToolOutput))]
    [Description(
        "Destructive two-step guarded deletion of a single memory record by ID. " +
        "Requires server-side AllowRemoteDelete=true (disabled by default; local --stdio may alternatively enable AllowStdioDelete=true; HTTP /mcp requires Bearer auth). " +
        "Always call first with confirm=false (default, read-only preview with no deletion) to inspect { status: 'confirmation_required', point_id, document_preview, category, repo_name, stored_at, message }; " +
        "then call with confirm=true to permanently delete the record (status='deleted'; also prunes its mirrored .md file if Obsidian Mode B mirror with DeleteRemovedFiles is enabled). " +
        "Errors abort with IsError=true ({ errorCode, message, validationErrors }): 'REMOTE_DELETE_DISABLED', 'NAMESPACE_BROWSE_ONLY', 'VALIDATION_FAILED', 'NOT_FOUND', 'STORAGE_ERROR'.")]
    public async Task<CallToolResult> MemoryForgetAsync(
        [Description("Target memory ID returned by memory_search, memory_list, memory_get, or memory_store (1..128 characters; must be a valid UUID on Qdrant).")]
        [MinLength(1), MaxLength(128)]
        string point_id,
        [Description("Two-step safety gate: false (default) performs a read-only preview ('confirmation_required') without deleting; true permanently deletes the record ('deleted').")]
        bool confirm = false,
        [Description("Optional target namespace/collection (empty targets the configured default namespace; max 64 characters).")]
        [MaxLength(64)]
        string @namespace = "",
        CancellationToken ct = default)
    {
        var (clientLabel, _, sourceIp, isStdio) = ResolveCallerContext();
        var result = await mediator.SendAsync(
            new ForgetMemoryCommand(
                PointId: point_id,
                Confirm: confirm,
                Namespace: @namespace,
                IsStdioCaller: isStdio,
                ClientLabel: clientLabel,
                SourceIp: sourceIp),
            ct).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ErrorResult(result.Error!);
        }

        var v = result.Value!;
        var payload = new MemoryForgetToolOutput(
            Status: v.Status,
            PointId: v.PointId,
            DocumentPreview: v.DocumentPreview,
            Category: v.Category,
            RepoName: v.RepoName,
            StoredAt: v.StoredAt,
            Message: v.Message);

        return OkResult(payload);
    }

    [McpServerTool(
        Name = "memory_status",
        Title = "Memory Server Status",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(MemoryStatusToolOutput))]
    [Description(
        "Strictly read-only server capability discovery with zero side effects. Call before memory_search, memory_store, or deletion tools when unsure of active storage/embedding providers, supported search modes, default namespace, allowed categories, or whether delete is enabled for the active caller (HTTP /mcp requires Bearer auth; local --stdio requires no auth). " +
        "Returns JSON { version, provider, embedding_provider, embedding_model, search_modes, default_namespace, allowed_categories, mirror_enabled, delete_enabled, capabilities }.")]
    public async Task<CallToolResult> MemoryStatusAsync(CancellationToken ct = default)
    {
        var (_, _, _, isStdio) = ResolveCallerContext();
        var result = await mediator.SendAsync(new GetMemoryStatusQuery(IsStdioCaller: isStdio), ct).ConfigureAwait(false);
        if (!result.IsSuccess)
        {
            return ErrorResult(result.Error!);
        }

        var v = result.Value!;
        var payload = new MemoryStatusToolOutput(
            Version: v.Version,
            Provider: v.Provider,
            EmbeddingProvider: v.EmbeddingProvider,
            EmbeddingModel: v.EmbeddingModel,
            SearchModes: v.SearchModes,
            DefaultNamespace: v.DefaultNamespace,
            AllowedCategories: v.AllowedCategories,
            MirrorEnabled: v.MirrorEnabled,
            DeleteEnabled: v.DeleteEnabled,
            Capabilities: v.Capabilities);

        return OkResult(payload);
    }

    [McpServerTool(
        Name = "memory_list",
        Title = "List Memories",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(MemoryListToolOutput))]
    [Description(
        "Read-only paginated enumeration and browsing of stored memories without requiring a semantic query or embedding call (HTTP /mcp requires Bearer auth; local --stdio requires no auth). " +
        "Supports filtering by 'namespace' (empty uses default namespace), 'category', 'repo_name' (with 'include_global=false' default for exact repo listing), optional case-insensitive substring 'query', sorting ('newest' | 'oldest' | 'repo_asc'), and cursor pagination via 'limit' (1..100) and 'offset' (pass previous 'next_offset'). " +
        "Returns JSON { collection, namespace, provider, total_returned, next_offset, records: [{ point_id, document, category, repo_name, subdir, tags, topic_key, links, stored_at, stored_by, source_path }] }. " +
        "Errors abort with IsError=true ({ errorCode, message, validationErrors }): 'VALIDATION_FAILED', 'NOT_FOUND', 'STORAGE_ERROR'.")]
    public async Task<CallToolResult> MemoryListAsync(
        [Description("Optional target namespace/collection (empty lists the configured default namespace; max 64 characters).")]
        [MaxLength(64)]
        string @namespace = "",
        [Description("Filter category (e.g., 'blueprint', 'decision', 'pattern', 'note', 'reference', or 'any'; default 'any').")]
        [MaxLength(64)]
        string category = "any",
        [Description("Optional repository name filter (empty string lists all repositories; max 128 characters).")]
        [MaxLength(128)]
        string repo_name = "",
        [Description("When repo_name is set, also include 'global' memories (default false for exact repository enumeration).")]
        bool include_global = false,
        [Description("Optional case-insensitive substring filter applied across document, category, repo_name, topic_key, and tags (max 256 characters).")]
        [MaxLength(256)]
        string query = "",
        [Description("Sort order: 'newest' (default, stored_at DESC), 'oldest' (stored_at ASC), or 'repo_asc' (repo_name ASC, stored_at DESC).")]
        [AllowedValues("newest", "oldest", "repo_asc")]
        string sort = "newest",
        [Description("Maximum records to return per page (1..100, default 20).")]
        [Range(1, 100)]
        int limit = 20,
        [Description("Optional opaque pagination cursor returned as 'next_offset' by a previous memory_list call (max 64 characters).")]
        [MaxLength(64)]
        string offset = "",
        CancellationToken ct = default)
    {
        var (clientLabel, _, sourceIp, _) = ResolveCallerContext();
        var result = await mediator.SendAsync(
            new ListMcpMemoriesQuery(
                Namespace: @namespace,
                Category: category,
                RepoName: repo_name,
                IncludeGlobal: include_global,
                Query: query,
                Sort: sort,
                Limit: limit,
                Offset: offset,
                ClientLabel: clientLabel,
                SourceIp: sourceIp),
            ct).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ErrorResult(result.Error!);
        }

        var v = result.Value!;
        var payload = new MemoryListToolOutput(
            Collection: v.Collection,
            Namespace: v.Namespace,
            Provider: v.Provider,
            TotalReturned: v.TotalReturned,
            NextOffset: v.NextOffset,
            Records: v.Records.Select(ToRecordDto).ToArray());

        return OkResult(payload);
    }

    [McpServerTool(
        Name = "memory_get",
        Title = "Get Memory By ID",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(MemoryGetToolOutput))]
    [Description(
        "Read-only exact lookup of a single memory record by 'point_id' with full document text and metadata (zero side effects; HTTP /mcp requires Bearer auth; local --stdio requires no auth). " +
        "Returns JSON { collection, namespace, provider, record: { point_id, document, category, repo_name, subdir, tags, topic_key, links, stored_at, stored_by, source_path } }. " +
        "Errors abort with IsError=true ({ errorCode, message, validationErrors }): 'VALIDATION_FAILED', 'NOT_FOUND', 'STORAGE_ERROR'.")]
    public async Task<CallToolResult> MemoryGetAsync(
        [Description("Target memory ID returned by memory_search, memory_list, or memory_store (1..128 characters; must be a valid UUID on Qdrant).")]
        [MinLength(1), MaxLength(128)]
        string point_id,
        [Description("Optional target namespace/collection (empty targets the configured default namespace; max 64 characters).")]
        [MaxLength(64)]
        string @namespace = "",
        CancellationToken ct = default)
    {
        var (clientLabel, _, sourceIp, _) = ResolveCallerContext();
        var result = await mediator.SendAsync(
            new GetMemoryByIdQuery(
                PointId: point_id,
                Namespace: @namespace,
                ClientLabel: clientLabel,
                SourceIp: sourceIp),
            ct).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ErrorResult(result.Error!);
        }

        var v = result.Value!;
        var payload = new MemoryGetToolOutput(
            Collection: v.Collection,
            Namespace: v.Namespace,
            Provider: v.Provider,
            Record: ToRecordDto(v.Record));

        return OkResult(payload);
    }

    [McpServerTool(
        Name = "memory_forget_batch",
        Title = "Forget Memories (Batch)",
        ReadOnly = false,
        Destructive = true,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(MemoryForgetBatchToolOutput))]
    [Description(
        "Destructive two-step guarded bulk deletion of 1..50 memory records by explicit 'point_ids'. " +
        "Enforces the same 4-layer safety guard as memory_forget: requires AllowRemoteDelete=true (or AllowStdioDelete=true on local --stdio; HTTP /mcp requires Bearer auth) and rejects browse_only namespaces ('NAMESPACE_BROWSE_ONLY'). " +
        "Always call first with confirm=false (default, read-only preview with zero side effects) to inspect { status: 'confirmation_required', namespace, requested_count, matched_count, deleted_count: 0, not_found_ids, items, message }; " +
        "then call with confirm=true to permanently delete all matched records in a single batch (status='deleted'; also prunes managed Obsidian Mode B mirror notes when DeleteRemovedFiles is enabled without touching human notes). " +
        "Errors abort with IsError=true ({ errorCode, message, validationErrors }): 'REMOTE_DELETE_DISABLED', 'NAMESPACE_BROWSE_ONLY', 'VALIDATION_FAILED', 'NOT_FOUND' (if zero requested IDs exist), 'STORAGE_ERROR'.")]
    public async Task<CallToolResult> MemoryForgetBatchAsync(
        [Description("List of 1..50 target memory IDs to preview or delete (duplicates are deduplicated preserving order; must be valid UUIDs on Qdrant).")]
        [MinLength(1), MaxLength(50)]
        string[] point_ids,
        [Description("Two-step safety gate: false (default) returns a read-only preview ('confirmation_required') with deleted_count=0; true permanently deletes all matched records ('deleted').")]
        bool confirm = false,
        [Description("Optional target namespace/collection (empty targets the configured default namespace; max 64 characters).")]
        [MaxLength(64)]
        string @namespace = "",
        CancellationToken ct = default)
    {
        var (clientLabel, _, sourceIp, isStdio) = ResolveCallerContext();
        var result = await mediator.SendAsync(
            new ForgetMemoryBatchCommand(
                PointIds: point_ids,
                Confirm: confirm,
                Namespace: @namespace,
                IsStdioCaller: isStdio,
                ClientLabel: clientLabel,
                SourceIp: sourceIp),
            ct).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ErrorResult(result.Error!);
        }

        var v = result.Value!;
        var payload = new MemoryForgetBatchToolOutput(
            Status: v.Status,
            Namespace: v.Namespace,
            RequestedCount: v.RequestedCount,
            MatchedCount: v.MatchedCount,
            DeletedCount: v.DeletedCount,
            NotFoundIds: v.NotFoundIds,
            Items: v.Items.Select(i => new MemoryForgetBatchItemToolDto(
                PointId: i.PointId,
                DocumentPreview: i.DocumentPreview,
                Category: i.Category,
                RepoName: i.RepoName,
                StoredAt: i.StoredAt)).ToArray(),
            Message: v.Message);

        return OkResult(payload);
    }

    [McpServerTool(
        Name = "memory_namespaces",
        Title = "List Namespaces",
        ReadOnly = true,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(MemoryNamespacesToolOutput))]
    [Description(
        "Read-only discovery and inspection of configured/existing namespaces or Qdrant collections across the active storage provider (zero side effects; HTTP /mcp requires Bearer auth; local --stdio requires no auth). " +
        "Leave 'namespace' empty to list all namespaces, or specify 'namespace' to inspect a single namespace ('NOT_FOUND' if absent). " +
        "Returns JSON { provider, default_namespace, supports_multiple_namespaces, total, namespaces: [{ name, mode, writable, count, vector_size, vector_distance, vector_name, status, provider_id, badge }] }. " +
        "Errors abort with IsError=true ({ errorCode, message, validationErrors }): 'VALIDATION_FAILED', 'NOT_FOUND', 'STORAGE_ERROR'.")]
    public async Task<CallToolResult> MemoryNamespacesAsync(
        [Description("Optional namespace name to inspect (empty lists all namespaces; max 64 characters).")]
        [MaxLength(64)]
        string @namespace = "",
        CancellationToken ct = default)
    {
        var (clientLabel, _, sourceIp, _) = ResolveCallerContext();
        var result = await mediator.SendAsync(
            new ListMcpNamespacesQuery(
                Namespace: @namespace,
                ClientLabel: clientLabel,
                SourceIp: sourceIp),
            ct).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ErrorResult(result.Error!);
        }

        var v = result.Value!;
        var payload = new MemoryNamespacesToolOutput(
            Provider: v.Provider,
            DefaultNamespace: v.DefaultNamespace,
            SupportsMultipleNamespaces: v.SupportsMultipleNamespaces,
            Total: v.Total,
            Namespaces: v.Namespaces.Select(ToNamespaceDto).ToArray());

        return OkResult(payload);
    }

    [McpServerTool(
        Name = "memory_namespace_create",
        Title = "Create Namespace",
        ReadOnly = false,
        Destructive = false,
        Idempotent = true,
        OpenWorld = false,
        UseStructuredContent = true,
        OutputSchemaType = typeof(MemoryNamespaceCreateToolOutput))]
    [Description(
        "Idempotently create or ensure a named memory namespace/collection for isolating projects, teams, or environments (HTTP /mcp requires Bearer auth; local --stdio requires no auth). " +
        "Validates name against ^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$ (no '..'), scans with Secret-Guard ('SECRET_BLOCKED'), checks multi-namespace support ('UNSUPPORTED_OPERATION'), and blocks browse_only or legacy-qdrant-flat secondary targets ('NAMESPACE_BROWSE_ONLY'). " +
        "Returns JSON { status ('created' | 'exists'), provider, namespace: { name, mode, writable, count, vector_size, vector_distance, vector_name, status, provider_id, badge } }. " +
        "Errors abort with IsError=true ({ errorCode, message, validationErrors }): 'VALIDATION_FAILED', 'SECRET_BLOCKED', 'NAMESPACE_BROWSE_ONLY', 'UNSUPPORTED_OPERATION', 'STORAGE_ERROR'.")]
    public async Task<CallToolResult> MemoryNamespaceCreateAsync(
        [Description("Target namespace/collection name to create or ensure (1..64 characters, starts with letter/digit, allowed chars: letters, digits, '.', '_', '-', no '..'; scanned by Secret-Guard).")]
        [MinLength(1), MaxLength(64)]
        string @namespace,
        CancellationToken ct = default)
    {
        var (clientLabel, _, sourceIp, _) = ResolveCallerContext();
        var result = await mediator.SendAsync(
            new EnsureNamespaceCommand(
                Namespace: @namespace,
                ClientLabel: clientLabel,
                SourceIp: sourceIp),
            ct).ConfigureAwait(false);

        if (!result.IsSuccess)
        {
            return ErrorResult(result.Error!);
        }

        var v = result.Value!;
        var payload = new MemoryNamespaceCreateToolOutput(
            Status: v.Status,
            Provider: v.Provider,
            Namespace: ToNamespaceDto(v.Namespace));

        return OkResult(payload);
    }

    private static MemoryRecordToolDto ToRecordDto(MemorySearchHitDto hit) =>
        new(
            PointId: hit.PointId,
            Document: hit.Document,
            Category: hit.Category,
            RepoName: hit.RepoName,
            Subdir: hit.Subdir,
            Tags: hit.Tags,
            TopicKey: hit.TopicKey,
            Links: hit.Links,
            StoredAt: hit.StoredAt,
            StoredBy: hit.StoredBy,
            SourcePath: hit.SourcePath);

    private static MemoryNamespaceToolDto ToNamespaceDto(MemoryNamespaceItemDto item) =>
        new(
            Name: item.Name,
            Mode: item.Mode,
            Writable: item.Writable,
            Count: item.Count,
            VectorSize: item.VectorSize,
            VectorDistance: item.VectorDistance,
            VectorName: item.VectorName,
            Status: item.Status,
            ProviderId: item.ProviderId,
            Badge: item.Badge);

    private (string ClientLabel, string StoredBy, string? SourceIp, bool IsStdio) ResolveCallerContext()
    {
        var http = httpContextAccessor?.HttpContext;
        if (http is null)
        {
            return ("Local Stdio Client", "stdio", null, true);
        }

        var label = http.User.FindFirst(McpBearerAuthenticationHandler.ClientLabelClaimType)?.Value
            ?? http.User.Identity?.Name
            ?? "MCP Client";
        var storedBy = http.User.FindFirst(McpBearerAuthenticationHandler.StoredByClaimType)?.Value
            ?? "mcp";
        var ip = HttpRequestContextHelper.ResolveClientIp(http, options.Value);

        return (label, storedBy, ip, false);
    }

    private static CallToolResult OkResult<T>(T payload) =>
        new()
        {
            IsError = false,
            Content =
            [
                new TextContentBlock { Text = JsonSerializer.Serialize(payload, JsonOptions) }
            ],
            StructuredContent = JsonSerializer.SerializeToElement(payload, JsonOptions)
        };

    private static CallToolResult ErrorResult(AppError error) =>
        new()
        {
            IsError = true,
            Content =
            [
                new TextContentBlock
                {
                    Text = JsonSerializer.Serialize(new
                    {
                        errorCode = error.Code,
                        message = error.Message,
                        validationErrors = error.ValidationErrors
                    }, JsonOptions)
                }
            ]
        };
}
