using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Markdown;
using VaultraMcp.Core.Common.Mediator;
using VaultraMcp.Core.Common.Security;
using VaultraMcp.Core.Data;
using VaultraMcp.Core.Infrastructure.Audit;
using VaultraMcp.Core.Infrastructure.Events;

namespace VaultraMcp.Core.Features.Memories;

// --- DTOs (Locked 1:1 with Admin API & Frontend types.ts) ---

public sealed record MemorySearchHitDto(
    string PointId,
    double? Score,
    string Document,
    string? Category,
    string? RepoName,
    string? Subdir,
    IReadOnlyList<string> Tags,
    string? TopicKey,
    IReadOnlyList<string> Links,
    long? StoredAt,
    string? StoredBy,
    string? SourcePath = null,
    string? MarkdownPreview = null,
    JsonElement? RawPayload = null);

public sealed record MemorySearchResponseDto(
    string Namespace,
    string Collection,
    string Provider,
    string Mode,
    string SearchMode,
    IReadOnlyList<MemorySearchHitDto> Hits,
    string? NextOffset = null);

public sealed record MemoryStoreRequest(
    string? Namespace,
    string? Collection,
    string Content,
    string Category,
    string? RepoName = null,
    string? Subdir = null,
    IReadOnlyList<string>? Tags = null,
    string? TopicKey = null,
    IReadOnlyList<string>? Links = null);

public sealed record MemoryStoreResponseDto(
    string Status,
    string PointId,
    string Namespace,
    string Collection,
    string Provider,
    string Category,
    string RepoName,
    string Subdir,
    IReadOnlyList<string> Tags,
    string? TopicKey,
    IReadOnlyList<string> Links,
    long StoredAt,
    string StoredBy);

public sealed record MemoryForgetResponseDto(
    string Status,
    string PointId,
    string? DocumentPreview = null,
    string? Category = null,
    string? RepoName = null,
    long? StoredAt = null,
    string Message = "");

public sealed record MemoryStatusDto(
    string Version,
    string Provider,
    string EmbeddingProvider,
    string EmbeddingModel,
    IReadOnlyList<string> SearchModes,
    string DefaultNamespace,
    IReadOnlyList<string> AllowedCategories,
    bool MirrorEnabled,
    bool DeleteEnabled,
    MemoryStoreCapabilities Capabilities);

public sealed record MemoryListResponseDto(
    string Namespace,
    string Collection,
    string Provider,
    int TotalReturned,
    string? NextOffset,
    IReadOnlyList<MemorySearchHitDto> Records);

public sealed record MemoryGetResponseDto(
    string Namespace,
    string Collection,
    string Provider,
    MemorySearchHitDto Record);

public sealed record MemoryForgetBatchItemDto(
    string PointId,
    string? DocumentPreview,
    string? Category,
    string? RepoName,
    long? StoredAt);

public sealed record MemoryForgetBatchResponseDto(
    string Status,
    string Namespace,
    int RequestedCount,
    int MatchedCount,
    int DeletedCount,
    IReadOnlyList<string> NotFoundIds,
    IReadOnlyList<MemoryForgetBatchItemDto> Items,
    string Message);

public sealed record MemoryNamespaceItemDto(
    string Name,
    string Mode,
    bool Writable,
    long Count,
    int? VectorSize,
    string? VectorDistance,
    string? VectorName,
    string Status,
    string ProviderId,
    string? Badge);

public sealed record MemoryNamespacesResponseDto(
    string Provider,
    string DefaultNamespace,
    bool SupportsMultipleNamespaces,
    int Total,
    IReadOnlyList<MemoryNamespaceItemDto> Namespaces);

public sealed record MemoryNamespaceCreateResponseDto(
    string Status,
    string Provider,
    MemoryNamespaceItemDto Namespace);

// --- 1. SearchMemoryQuery (MCP memory_search) ---

public sealed record SearchMemoryQuery(
    string Query,
    string Category = "any",
    string RepoName = "",
    bool IncludeGlobal = true,
    int Limit = 5,
    float MinScore = 0.72f,
    string Namespace = "",
    string SearchMode = "auto",
    string ClientLabel = "MCP Client",
    string? SourceIp = null) : IRequest<Result<MemorySearchResponseDto>>;

public sealed class SearchMemoryQueryValidator : AbstractValidator<SearchMemoryQuery>
{
    public SearchMemoryQueryValidator(IOptions<VaultraOptions> options)
    {
        RuleFor(x => x.Query).NotEmpty().MaximumLength(4000);
        RuleFor(x => x.Category)
            .MaximumLength(64)
            .Must(c => MemoryValidationRules.IsValidOptionalCategoryFilter(c, options.Value))
            .WithMessage(_ => $"category must be 'any' or one of: {string.Join(", ", options.Value.Storage.GetEffectiveAllowedCategories())}.");
        RuleFor(x => x.RepoName).MaximumLength(128);
        RuleFor(x => x.Namespace)
            .MaximumLength(64)
            .Must(ns => MemoryValidationRules.IsValidOptionalNamespace(ns, 64))
            .WithMessage("namespace must be at most 64 characters, contain only letters, digits, '.', '_', or '-', and must not contain '..'.");
        RuleFor(x => x.Limit).InclusiveBetween(1, 20);
        RuleFor(x => x.MinScore).InclusiveBetween(0.0f, 1.0f);
        RuleFor(x => x.SearchMode)
            .Must(m => string.IsNullOrWhiteSpace(m) || VaultraConstants.SearchModes.Valid.Contains(m.Trim()))
            .WithMessage("search_mode must be one of: auto, hybrid, semantic, lexical.");
    }
}

public sealed class SearchMemoryHandler(
    IMemoryStore memoryStore,
    IEmbeddingProvider embeddingProvider,
    IAuditService auditService,
    IOptions<VaultraOptions> options,
    ILogger<SearchMemoryHandler> logger) : IRequestHandler<SearchMemoryQuery, Result<MemorySearchResponseDto>>
{
    public async Task<Result<MemorySearchResponseDto>> HandleAsync(SearchMemoryQuery request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var targetNs = string.IsNullOrWhiteSpace(request.Namespace)
            ? options.Value.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();

        var requestedMode = string.IsNullOrWhiteSpace(request.SearchMode)
            ? VaultraConstants.SearchModes.Auto
            : request.SearchMode.Trim().ToLowerInvariant();

        var embeddingStatus = embeddingProvider.GetStatus();
        var resolution = ResolveSearchMode(requestedMode, memoryStore.Capabilities, embeddingStatus);
        if (!resolution.IsSuccess)
        {
            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_search",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Search mode resolution failed ({resolution.Error!.Code}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemorySearchResponseDto>.Failure(resolution.Error!);
        }

        var effectiveMode = resolution.Value!;
        float[]? queryVector = null;
        if (effectiveMode is VaultraConstants.SearchModes.Semantic or VaultraConstants.SearchModes.Hybrid)
        {
            try
            {
                queryVector = await embeddingProvider.EmbedAsync(request.Query.Trim(), EmbeddingPurpose.Query, ct).ConfigureAwait(false);
                if (queryVector is null)
                {
                    if (memoryStore.Capabilities.SupportsFullTextSearch &&
                        !string.Equals(requestedMode, VaultraConstants.SearchModes.Semantic, StringComparison.Ordinal))
                    {
                        effectiveMode = VaultraConstants.SearchModes.Lexical;
                    }
                    else
                    {
                        sw.Stop();
                        return Result<MemorySearchResponseDto>.Failure(
                            VaultraConstants.ErrorCodes.EmbeddingUnavailable,
                            "Embedding provider is configured as lexical-only ('none'); semantic search requires an active embedding provider.",
                            StatusCodes.Status503ServiceUnavailable);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Embedding unavailable during memory_search for namespace {Namespace}.", LogSanitizer.Sanitize(targetNs));
                if (memoryStore.Capabilities.SupportsFullTextSearch &&
                    !string.Equals(requestedMode, VaultraConstants.SearchModes.Semantic, StringComparison.Ordinal))
                {
                    effectiveMode = VaultraConstants.SearchModes.Lexical;
                    queryVector = null;
                }
                else
                {
                    sw.Stop();
                    await auditService.RecordAsync(
                        request.ClientLabel,
                        VaultraConstants.AuditCategories.DeniedError,
                        "memory_search",
                        VaultraConstants.AuditOutcomes.Error,
                        sw.ElapsedMilliseconds,
                        $"Embedding unavailable ({ex.GetType().Name}).",
                        sourceIp: request.SourceIp,
                        ct: ct).ConfigureAwait(false);

                    return Result<MemorySearchResponseDto>.Failure(
                        VaultraConstants.ErrorCodes.EmbeddingUnavailable,
                        "Embedding service is currently unavailable. Check server logs for details.",
                        StatusCodes.Status503ServiceUnavailable);
                }
            }
        }

        try
        {
            var records = await memoryStore.SearchAsync(
                new MemorySearchRequest(
                    Namespace: targetNs,
                    QueryText: request.Query.Trim(),
                    QueryVector: queryVector,
                    Category: request.Category.Trim(),
                    RepoName: request.RepoName.Trim(),
                    IncludeGlobal: request.IncludeGlobal,
                    Limit: request.Limit,
                    MinScore: request.MinScore,
                    SearchMode: effectiveMode),
                ct).ConfigureAwait(false);

            sw.Stop();
            var hits = records.Select(r => MemorySliceMapper.ToHitDto(r, includeRawPayload: false)).ToArray();

            var queryPreview = request.Query.Length > 60 ? request.Query[..60] + "..." : request.Query;
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.McpTools,
                "memory_search",
                VaultraConstants.AuditOutcomes.Success,
                sw.ElapsedMilliseconds,
                $"provider={memoryStore.ProviderId} ns={targetNs} mode={effectiveMode} hits={hits.Length} category={request.Category} query=\"{queryPreview}\"",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemorySearchResponseDto>.Success(new MemorySearchResponseDto(
                Namespace: targetNs,
                Collection: targetNs,
                Provider: memoryStore.ProviderId,
                Mode: VaultraConstants.NamespaceModeFull,
                SearchMode: effectiveMode,
                Hits: hits));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Storage search failed during memory_search for namespace {Namespace}.", LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_search",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Storage search failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemorySearchResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage search failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }
    }

    internal static Result<string> ResolveSearchMode(
        string requestedMode,
        MemoryStoreCapabilities capabilities,
        EmbeddingStatusDto embeddingStatus)
    {
        var hasActiveEmbedding = embeddingStatus.IsReady &&
            !string.Equals(embeddingStatus.ProviderId, VaultraConstants.EmbeddingProviders.None, StringComparison.OrdinalIgnoreCase);

        return requestedMode switch
        {
            VaultraConstants.SearchModes.Lexical => capabilities.SupportsFullTextSearch
                ? Result<string>.Success(VaultraConstants.SearchModes.Lexical)
                : Result<string>.Failure(
                    VaultraConstants.ErrorCodes.ValidationFailed,
                    "The active storage provider does not support lexical full-text search.",
                    StatusCodes.Status400BadRequest),

            VaultraConstants.SearchModes.Semantic => !capabilities.SupportsVectorSearch
                ? Result<string>.Failure(
                    VaultraConstants.ErrorCodes.ValidationFailed,
                    "The active storage provider does not support semantic vector search.",
                    StatusCodes.Status400BadRequest)
                : !hasActiveEmbedding
                    ? Result<string>.Failure(
                        VaultraConstants.ErrorCodes.EmbeddingUnavailable,
                        "Embedding provider is not ready for semantic vector search.",
                        StatusCodes.Status503ServiceUnavailable)
                    : Result<string>.Success(VaultraConstants.SearchModes.Semantic),

            VaultraConstants.SearchModes.Hybrid => capabilities.SupportsHybridSearch && hasActiveEmbedding
                ? Result<string>.Success(VaultraConstants.SearchModes.Hybrid)
                : capabilities.SupportsFullTextSearch
                    ? Result<string>.Success(VaultraConstants.SearchModes.Lexical)
                    : capabilities.SupportsVectorSearch && hasActiveEmbedding
                        ? Result<string>.Success(VaultraConstants.SearchModes.Semantic)
                        : Result<string>.Failure(
                            VaultraConstants.ErrorCodes.EmbeddingUnavailable,
                            "Embedding provider is not ready for hybrid search.",
                            StatusCodes.Status503ServiceUnavailable),

            _ => capabilities.SupportsHybridSearch && hasActiveEmbedding
                ? Result<string>.Success(VaultraConstants.SearchModes.Hybrid)
                : capabilities.SupportsFullTextSearch
                    ? Result<string>.Success(VaultraConstants.SearchModes.Lexical)
                    : capabilities.SupportsVectorSearch && hasActiveEmbedding
                        ? Result<string>.Success(VaultraConstants.SearchModes.Semantic)
                        : Result<string>.Failure(
                            VaultraConstants.ErrorCodes.EmbeddingUnavailable,
                            "Embedding service is currently unavailable. Check server logs for details.",
                            StatusCodes.Status503ServiceUnavailable)
        };
    }
}

// --- 2. ListAdminMemoriesQuery (Dashboard GET /admin/api/memories) ---

public sealed record ListAdminMemoriesQuery(
    string? Namespace,
    string? Query,
    string? Category,
    string? RepoName,
    int Limit = 20,
    string? Offset = null,
    string? Sort = null,
    string? SearchMode = null) : IRequest<Result<MemorySearchResponseDto>>;

public sealed class ListAdminMemoriesQueryValidator : AbstractValidator<ListAdminMemoriesQuery>
{
    public ListAdminMemoriesQueryValidator()
    {
        RuleFor(x => x.Query).MaximumLength(4000);
        RuleFor(x => x.Namespace).MaximumLength(128);
        RuleFor(x => x.Category).MaximumLength(64);
        RuleFor(x => x.RepoName).MaximumLength(128);
    }
}

public sealed class ListAdminMemoriesHandler(
    IMemoryStore memoryStore,
    IEmbeddingProvider embeddingProvider,
    IOptions<VaultraOptions> options,
    ILogger<ListAdminMemoriesHandler> logger) : IRequestHandler<ListAdminMemoriesQuery, Result<MemorySearchResponseDto>>
{
    public async Task<Result<MemorySearchResponseDto>> HandleAsync(ListAdminMemoriesQuery request, CancellationToken ct)
    {
        var defaultNs = options.Value.Storage.GetEffectiveDefaultNamespace();
        var targetNs = string.IsNullOrWhiteSpace(request.Namespace)
            ? defaultNs
            : request.Namespace.Trim();
        var limit = Math.Clamp(request.Limit, 1, 100);

        try
        {
            var nsInfo = await memoryStore.GetNamespaceInfoAsync(targetNs, ct).ConfigureAwait(false);
            var mode = nsInfo?.Mode ?? VaultraConstants.NamespaceModeFull;
            var searchText = request.Query?.Trim();
            var requestedMode = string.IsNullOrWhiteSpace(request.SearchMode)
                ? VaultraConstants.SearchModes.Auto
                : request.SearchMode.Trim().ToLowerInvariant();

            if (!string.IsNullOrWhiteSpace(searchText) &&
                string.Equals(mode, VaultraConstants.NamespaceModeFull, StringComparison.Ordinal))
            {
                var embeddingStatus = embeddingProvider.GetStatus();
                var modeResolution = SearchMemoryHandler.ResolveSearchMode(
                    requestedMode,
                    memoryStore.Capabilities,
                    embeddingStatus);

                if (modeResolution.IsSuccess)
                {
                    var effectiveMode = modeResolution.Value!;
                    float[]? queryVector = null;

                    if (effectiveMode is VaultraConstants.SearchModes.Semantic or VaultraConstants.SearchModes.Hybrid)
                    {
                        try
                        {
                            queryVector = await embeddingProvider.EmbedAsync(searchText, EmbeddingPurpose.Query, ct).ConfigureAwait(false);
                            if (queryVector is null && memoryStore.Capabilities.SupportsFullTextSearch)
                            {
                                effectiveMode = VaultraConstants.SearchModes.Lexical;
                            }
                        }
                        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                        {
                            logger.LogWarning(ex, "Embedding failed during admin memory search for namespace {Namespace}.", LogSanitizer.Sanitize(targetNs));
                            if (memoryStore.Capabilities.SupportsFullTextSearch)
                            {
                                effectiveMode = VaultraConstants.SearchModes.Lexical;
                            }
                            else
                            {
                                return Result<MemorySearchResponseDto>.Failure(
                                    VaultraConstants.ErrorCodes.EmbeddingUnavailable,
                                    "Embedding service is currently unavailable. Check server logs for details.",
                                    StatusCodes.Status503ServiceUnavailable);
                            }
                        }
                    }

                    var effectiveSort = NormalizeSort(request.Sort, hasSearchRelevance: true);
                    var found = await memoryStore.SearchAsync(
                        new MemorySearchRequest(
                            Namespace: targetNs,
                            QueryText: searchText,
                            QueryVector: queryVector,
                            Category: request.Category,
                            RepoName: request.RepoName,
                            IncludeGlobal: false,
                            Limit: limit,
                            MinScore: 0.30f,
                            SearchMode: effectiveMode),
                        ct).ConfigureAwait(false);

                    var hits = SortRecords(found, effectiveSort)
                        .Select(r => MemorySliceMapper.ToHitDto(r, includeRawPayload: true))
                        .ToArray();

                    return Result<MemorySearchResponseDto>.Success(new MemorySearchResponseDto(
                        Namespace: targetNs,
                        Collection: targetNs,
                        Provider: memoryStore.ProviderId,
                        Mode: mode,
                        SearchMode: effectiveMode,
                        Hits: hits,
                        NextOffset: null));
                }
            }

            var browseSort = NormalizeSort(request.Sort, hasSearchRelevance: false);
            var browse = await memoryStore.BrowseAsync(
                new MemoryBrowseRequest(
                    Namespace: targetNs,
                    QueryText: searchText,
                    Category: request.Category,
                    RepoName: request.RepoName,
                    IncludeGlobal: false,
                    Limit: limit,
                    Offset: request.Offset,
                    Sort: browseSort),
                ct).ConfigureAwait(false);

            var browseHits = browse.Records
                .Select(r => MemorySliceMapper.ToHitDto(r, includeRawPayload: true))
                .ToArray();

            return Result<MemorySearchResponseDto>.Success(new MemorySearchResponseDto(
                Namespace: targetNs,
                Collection: targetNs,
                Provider: memoryStore.ProviderId,
                Mode: mode,
                SearchMode: string.IsNullOrWhiteSpace(searchText) ? "browse" : VaultraConstants.SearchModes.Lexical,
                Hits: browseHits,
                NextOffset: browse.NextOffset));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Storage browse/search failed for namespace {Namespace}.", LogSanitizer.Sanitize(targetNs));
            return Result<MemorySearchResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage memory query failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }
    }

    internal static string NormalizeSort(string? sort, bool hasSearchRelevance)
    {
        var normalized = sort?.Trim().ToLowerInvariant();
        return normalized switch
        {
            VaultraConstants.MemorySortModes.Newest => VaultraConstants.MemorySortModes.Newest,
            VaultraConstants.MemorySortModes.Oldest => VaultraConstants.MemorySortModes.Oldest,
            VaultraConstants.MemorySortModes.ScoreDesc => VaultraConstants.MemorySortModes.ScoreDesc,
            VaultraConstants.MemorySortModes.RepoAsc => VaultraConstants.MemorySortModes.RepoAsc,
            _ => hasSearchRelevance
                ? VaultraConstants.MemorySortModes.ScoreDesc
                : VaultraConstants.MemorySortModes.Newest
        };
    }

    internal static IEnumerable<MemoryRecord> SortRecords(
        IEnumerable<MemoryRecord> records,
        string sortMode)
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
}

// --- 3. StoreMemoryCommand (MCP memory_store & Admin POST /admin/api/memories) ---

public sealed record StoreMemoryCommand(
    string Namespace,
    string Content,
    string Category,
    string RepoName = "global",
    string Subdir = ".",
    IReadOnlyList<string>? Tags = null,
    string? TopicKey = null,
    IReadOnlyList<string>? Links = null,
    string StoredBy = "vaultra",
    string ClientLabel = "MCP Client",
    string AuditCategory = VaultraConstants.AuditCategories.McpTools,
    string? SourceIp = null) : IRequest<Result<MemoryStoreResponseDto>>;

public sealed class StoreMemoryCommandValidator : AbstractValidator<StoreMemoryCommand>
{
    public StoreMemoryCommandValidator(IOptions<VaultraOptions> options)
    {
        RuleFor(x => x.Namespace)
            .MaximumLength(128)
            .Must(ns => MemoryValidationRules.IsValidOptionalNamespace(ns, 128))
            .WithMessage("namespace must be at most 128 characters, contain only letters, digits, '.', '_', or '-', and must not contain '..'.");

        RuleFor(x => x.Content).NotEmpty().MaximumLength(32_000);
        RuleFor(x => x.Category)
            .NotEmpty()
            .MaximumLength(64)
            .Must(c =>
            {
                var trimmed = (c ?? string.Empty).Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    return false;
                }

                if (!options.Value.Storage.IsCategoryStrict())
                {
                    return true;
                }

                return options.Value.Storage.GetEffectiveAllowedCategories()
                    .Contains(trimmed, StringComparer.OrdinalIgnoreCase);
            })
            .WithMessage(_ => $"category must be one of: {string.Join(", ", options.Value.Storage.GetEffectiveAllowedCategories())}.");
        RuleFor(x => x.RepoName).MaximumLength(128);
        RuleFor(x => x.Subdir).MaximumLength(256);
        RuleFor(x => x.TopicKey).MaximumLength(128);

        RuleFor(x => x.Tags)
            .Must(tags => tags is null || tags.Count <= 50)
            .WithMessage("tags must contain at most 50 items.");
        RuleForEach(x => x.Tags)
            .MaximumLength(64)
            .When(x => x.Tags is not null);

        RuleFor(x => x.Links)
            .Must(links => links is null || links.Count <= 100)
            .WithMessage("links must contain at most 100 items.");
        RuleForEach(x => x.Links)
            .MaximumLength(256)
            .When(x => x.Links is not null);
    }
}

public sealed class StoreMemoryHandler(
    IMemoryStore memoryStore,
    IEmbeddingProvider embeddingProvider,
    IMemoryMirror memoryMirror,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster,
    IOptions<VaultraOptions> options,
    ILogger<StoreMemoryHandler> logger) : IRequestHandler<StoreMemoryCommand, Result<MemoryStoreResponseDto>>
{
    public async Task<Result<MemoryStoreResponseDto>> HandleAsync(StoreMemoryCommand request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var defaultNs = options.Value.Storage.GetEffectiveDefaultNamespace();
        var targetNs = string.IsNullOrWhiteSpace(request.Namespace)
            ? defaultNs
            : request.Namespace.Trim();

        // Enforce browse-only protection (e.g. legacy-qdrant-flat secondary collections)
        try
        {
            var (writeGuardError, _) = await MemoryGuardHelper.EnsureNamespaceWritableAsync(
                memoryStore,
                options.Value,
                targetNs,
                ct).ConfigureAwait(false);
            if (writeGuardError is not null)
            {
                return Result<MemoryStoreResponseDto>.Failure(writeGuardError);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Namespace inspection failed during memory_store for namespace {Namespace}.", LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_store",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Namespace inspection failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryStoreResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage namespace inspection failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }

        // Secret-Guard check across content AND metadata fields BEFORE embedding or persistence
        var (secretCheck, blockedField) = ScanStoreRequestForSecrets(request, options.Value.Auth.GetAcceptedPatPrefixes());
        if (secretCheck.IsBlocked)
        {
            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_store",
                VaultraConstants.AuditOutcomes.Blocked,
                sw.ElapsedMilliseconds,
                $"Secret-Guard blocked payload (field={blockedField}, rule={secretCheck.RuleName}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryStoreResponseDto>.Failure(
                VaultraConstants.ErrorCodes.SecretBlocked,
                secretCheck.Message!,
                StatusCodes.Status400BadRequest);
        }

        float[]? vector = null;
        var embeddingStatus = embeddingProvider.GetStatus();
        if (!string.Equals(embeddingStatus.ProviderId, VaultraConstants.EmbeddingProviders.None, StringComparison.OrdinalIgnoreCase))
        {
            if (embeddingStatus.IsReady)
            {
                try
                {
                    vector = await embeddingProvider.EmbedAsync(request.Content.Trim(), EmbeddingPurpose.Document, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    logger.LogWarning(ex, "Embedding failed during memory_store for namespace {Namespace}.", LogSanitizer.Sanitize(targetNs));
                    if (!memoryStore.Capabilities.SupportsFullTextSearch)
                    {
                        sw.Stop();
                        await auditService.RecordAsync(
                            request.ClientLabel,
                            VaultraConstants.AuditCategories.DeniedError,
                            "memory_store",
                            VaultraConstants.AuditOutcomes.Error,
                            sw.ElapsedMilliseconds,
                            $"Embedding unavailable ({ex.GetType().Name}).",
                            sourceIp: request.SourceIp,
                            ct: ct).ConfigureAwait(false);

                        return Result<MemoryStoreResponseDto>.Failure(
                            VaultraConstants.ErrorCodes.EmbeddingUnavailable,
                            "Embedding service is currently unavailable. Check server logs for details.",
                            StatusCodes.Status503ServiceUnavailable);
                    }
                }
            }
            else if (!memoryStore.Capabilities.SupportsFullTextSearch)
            {
                sw.Stop();
                await auditService.RecordAsync(
                    request.ClientLabel,
                    VaultraConstants.AuditCategories.DeniedError,
                    "memory_store",
                    VaultraConstants.AuditOutcomes.Error,
                    sw.ElapsedMilliseconds,
                    $"Embedding provider '{embeddingStatus.ProviderId}' is not ready.",
                    sourceIp: request.SourceIp,
                    ct: ct).ConfigureAwait(false);

                return Result<MemoryStoreResponseDto>.Failure(
                    VaultraConstants.ErrorCodes.EmbeddingUnavailable,
                    "Embedding service is currently unavailable. Check server logs for details.",
                    StatusCodes.Status503ServiceUnavailable);
            }
        }
        else if (!memoryStore.Capabilities.SupportsFullTextSearch)
        {
            sw.Stop();
            return Result<MemoryStoreResponseDto>.Failure(
                VaultraConstants.ErrorCodes.EmbeddingUnavailable,
                "Active storage provider requires vector embeddings, but embedding provider is set to 'none'.",
                StatusCodes.Status503ServiceUnavailable);
        }

        var category = request.Category.Trim().ToLowerInvariant();
        var repoName = string.IsNullOrWhiteSpace(request.RepoName)
            ? VaultraConstants.DefaultRepoName
            : request.RepoName.Trim();
        var subdir = string.IsNullOrWhiteSpace(request.Subdir)
            ? VaultraConstants.DefaultSubdir
            : request.Subdir.Trim();
        var topicKey = string.IsNullOrWhiteSpace(request.TopicKey) ? null : request.TopicKey.Trim();
        var tags = (request.Tags ?? [])
            .Select(t => t?.Trim())
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var links = MarkdownMemoryCodec.NormalizeLinks(request.Links);

        var pointId = UuidV5Helper.ComputeMemoryPointId(category, repoName, subdir, request.Content, topicKey);
        var storedAt = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var storedBy = string.IsNullOrWhiteSpace(request.StoredBy) ? VaultraConstants.DefaultStoredBy : request.StoredBy.Trim();

        var record = new MemoryRecord(
            Id: pointId,
            Namespace: targetNs,
            Score: null,
            Document: request.Content,
            Category: category,
            RepoName: repoName,
            Subdir: subdir,
            Tags: tags,
            TopicKey: topicKey,
            Links: links,
            GitTreeHash: null,
            BlueprintFingerprint: null,
            StoredAt: storedAt,
            StoredBy: storedBy);

        try
        {
            await memoryStore.EnsureNamespaceAsync(targetNs, vector?.Length, ct).ConfigureAwait(false);
            await memoryStore.UpsertAsync(targetNs, record, vector, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Storage upsert failed during memory_store for namespace {Namespace}.", LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_store",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Storage upsert failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryStoreResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage upsert failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }

        // Non-fatal one-way mirror projection
        if (memoryMirror.IsEnabled)
        {
            try
            {
                await memoryMirror.OnStoredAsync(targetNs, record, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Mirror projection failed after storing {PointId} in {Namespace}.", LogSanitizer.Sanitize(pointId), LogSanitizer.Sanitize(targetNs));
                await auditService.RecordAsync(
                    $"Mirror ({memoryMirror.MirrorId})",
                    VaultraConstants.AuditCategories.Mirror,
                    "mirror_store",
                    VaultraConstants.AuditOutcomes.Error,
                    0,
                    $"Mirror projection failed for {pointId[..8]}.. ({ex.GetType().Name}).",
                    sourceIp: request.SourceIp,
                    ct: ct).ConfigureAwait(false);
            }
        }

        sw.Stop();
        await auditService.RecordAsync(
            request.ClientLabel,
            request.AuditCategory,
            "memory_store",
            VaultraConstants.AuditOutcomes.Success,
            sw.ElapsedMilliseconds,
            $"point={pointId[..8]}.. ns={targetNs} provider={memoryStore.ProviderId} category={category} repo={repoName} vector={(vector is not null ? vector.Length : 0)} secret_guard=pass",
            sourceIp: request.SourceIp,
            ct: ct).ConfigureAwait(false);

        sseBroadcaster.Publish(VaultraConstants.SseEvents.MemoryChanged, new
        {
            action = "stored",
            @namespace = targetNs,
            collection = targetNs,
            provider = memoryStore.ProviderId,
            pointId,
            category,
            repoName
        });

        return Result<MemoryStoreResponseDto>.Success(new MemoryStoreResponseDto(
            Status: "stored",
            PointId: pointId,
            Namespace: targetNs,
            Collection: targetNs,
            Provider: memoryStore.ProviderId,
            Category: category,
            RepoName: repoName,
            Subdir: subdir,
            Tags: tags,
            TopicKey: topicKey,
            Links: links,
            StoredAt: storedAt,
            StoredBy: storedBy));
    }

    private static (SecretGuardResult Result, string Field) ScanStoreRequestForSecrets(
        StoreMemoryCommand request,
        IReadOnlyList<string> acceptedTokenPrefixes)
    {
        var contentCheck = SecretGuard.Scan(request.Content, acceptedTokenPrefixes);
        if (contentCheck.IsBlocked)
        {
            return (contentCheck, "content");
        }

        if (!string.IsNullOrWhiteSpace(request.Namespace))
        {
            var nsCheck = SecretGuard.Scan(request.Namespace, acceptedTokenPrefixes);
            if (nsCheck.IsBlocked)
            {
                return (nsCheck, "namespace");
            }
        }

        if (!string.IsNullOrWhiteSpace(request.RepoName))
        {
            var repoCheck = SecretGuard.Scan(request.RepoName, acceptedTokenPrefixes);
            if (repoCheck.IsBlocked)
            {
                return (repoCheck, "repo_name");
            }
        }

        if (!string.IsNullOrWhiteSpace(request.Subdir))
        {
            var subdirCheck = SecretGuard.Scan(request.Subdir, acceptedTokenPrefixes);
            if (subdirCheck.IsBlocked)
            {
                return (subdirCheck, "subdir");
            }
        }

        if (!string.IsNullOrWhiteSpace(request.TopicKey))
        {
            var topicCheck = SecretGuard.Scan(request.TopicKey, acceptedTokenPrefixes);
            if (topicCheck.IsBlocked)
            {
                return (topicCheck, "topic_key");
            }
        }

        if (request.Tags is { Count: > 0 })
        {
            foreach (var tag in request.Tags)
            {
                var tagCheck = SecretGuard.Scan(tag, acceptedTokenPrefixes);
                if (tagCheck.IsBlocked)
                {
                    return (tagCheck, "tags");
                }
            }
        }

        if (request.Links is { Count: > 0 })
        {
            foreach (var link in request.Links)
            {
                var linkCheck = SecretGuard.Scan(link, acceptedTokenPrefixes);
                if (linkCheck.IsBlocked)
                {
                    return (linkCheck, "links");
                }
            }
        }

        return (SecretGuardResult.Allowed(), string.Empty);
    }
}

// --- 4. ForgetMemoryCommand (MCP memory_forget — 4-Layer Guarded) ---

public sealed record ForgetMemoryCommand(
    string PointId,
    bool Confirm = false,
    string Namespace = "",
    bool IsStdioCaller = false,
    string ClientLabel = "MCP Client",
    string? SourceIp = null) : IRequest<Result<MemoryForgetResponseDto>>;

public sealed class ForgetMemoryCommandValidator : AbstractValidator<ForgetMemoryCommand>
{
    public ForgetMemoryCommandValidator()
    {
        RuleFor(x => x.PointId)
            .NotEmpty()
            .MaximumLength(256)
            .Must(id => MemoryValidationRules.IsValidPointId(id, 256))
            .WithMessage("point_id is required and must not contain control characters or path traversal.");
        RuleFor(x => x.Namespace)
            .MaximumLength(64)
            .Must(ns => MemoryValidationRules.IsValidOptionalNamespace(ns, 64))
            .WithMessage("namespace must be at most 64 characters, contain only letters, digits, '.', '_', or '-', and must not contain '..'.");
    }
}

public sealed class ForgetMemoryHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IMemoryStore memoryStore,
    IMemoryMirror memoryMirror,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster,
    IOptions<VaultraOptions> options,
    ILogger<ForgetMemoryHandler> logger) : IRequestHandler<ForgetMemoryCommand, Result<MemoryForgetResponseDto>>
{
    public async Task<Result<MemoryForgetResponseDto>> HandleAsync(ForgetMemoryCommand request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        // Layer 1: allow_remote_delete toggle (or explicit AllowStdioDelete for local stdio)
        var deleteAllowed = await MemoryGuardHelper.IsDeleteAllowedAsync(
            dbContextFactory,
            options.Value,
            request.IsStdioCaller,
            ct).ConfigureAwait(false);
        if (!deleteAllowed)
        {
            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_forget",
                VaultraConstants.AuditOutcomes.Denied,
                sw.ElapsedMilliseconds,
                $"Remote delete disabled (AllowRemoteDelete=false) for point {request.PointId}.",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryForgetResponseDto>.Failure(
                VaultraConstants.ErrorCodes.RemoteDeleteDisabled,
                "Memory deletion via MCP is disabled. Enable 'AllowRemoteDelete' in the Operator Dashboard to allow memory_forget.",
                StatusCodes.Status403Forbidden);
        }

        // Layer 2: ID format validation & browse-only namespace guard
        var normalizedId = request.PointId.Trim();
        if (memoryStore.Capabilities.RequiresUuidIds)
        {
            if (!Guid.TryParse(normalizedId, out var parsedGuid))
            {
                return Result<MemoryForgetResponseDto>.Failure(
                    VaultraConstants.ErrorCodes.ValidationFailed,
                    "point_id must be a valid UUID for the active storage provider.",
                    StatusCodes.Status400BadRequest);
            }

            normalizedId = parsedGuid.ToString("D");
        }

        var targetNs = string.IsNullOrWhiteSpace(request.Namespace)
            ? options.Value.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();

        // Layer 3: Namespace writability & existence check
        MemoryRecord? existing;
        try
        {
            var (writeGuardError, _) = await MemoryGuardHelper.EnsureNamespaceWritableAsync(
                memoryStore,
                options.Value,
                targetNs,
                ct).ConfigureAwait(false);
            if (writeGuardError is not null)
            {
                sw.Stop();
                await auditService.RecordAsync(
                    request.ClientLabel,
                    VaultraConstants.AuditCategories.DeniedError,
                    "memory_forget",
                    VaultraConstants.AuditOutcomes.Denied,
                    sw.ElapsedMilliseconds,
                    $"Blocked memory_forget on browse_only namespace '{targetNs}'.",
                    sourceIp: request.SourceIp,
                    ct: ct).ConfigureAwait(false);

                return Result<MemoryForgetResponseDto>.Failure(writeGuardError);
            }

            existing = await memoryStore.GetByIdAsync(targetNs, normalizedId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Storage lookup failed during memory_forget for {PointId} in {Namespace}.", LogSanitizer.Sanitize(normalizedId), LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_forget",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Storage lookup failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryForgetResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage lookup failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }

        if (existing is null)
        {
            return Result<MemoryForgetResponseDto>.Failure(
                VaultraConstants.ErrorCodes.NotFound,
                $"Memory '{normalizedId}' was not found in namespace '{targetNs}'.",
                StatusCodes.Status404NotFound);
        }

        // Layer 4: Two-step confirmation guard
        if (!request.Confirm)
        {
            var preview = MemoryGuardHelper.BuildDocumentPreview(existing.Document);

            return Result<MemoryForgetResponseDto>.Success(new MemoryForgetResponseDto(
                Status: "confirmation_required",
                PointId: normalizedId,
                DocumentPreview: preview,
                Category: existing.Category,
                RepoName: existing.RepoName,
                StoredAt: existing.StoredAt,
                Message: "Preview only. Re-call memory_forget with confirm=true to permanently delete this memory."));
        }

        try
        {
            await memoryStore.DeleteAsync(targetNs, normalizedId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Storage delete failed during memory_forget for {PointId} in {Namespace}.", LogSanitizer.Sanitize(normalizedId), LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_forget",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Storage delete failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryForgetResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage delete failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }

        if (memoryMirror.IsEnabled)
        {
            try
            {
                await memoryMirror.OnDeletedAsync(targetNs, normalizedId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Mirror delete failed for {PointId} in {Namespace}.", LogSanitizer.Sanitize(normalizedId), LogSanitizer.Sanitize(targetNs));
                await auditService.RecordAsync(
                    $"Mirror ({memoryMirror.MirrorId})",
                    VaultraConstants.AuditCategories.Mirror,
                    "mirror_delete",
                    VaultraConstants.AuditOutcomes.Error,
                    0,
                    $"Mirror delete failed for {normalizedId} ({ex.GetType().Name}).",
                    sourceIp: request.SourceIp,
                    ct: ct).ConfigureAwait(false);
            }
        }

        sw.Stop();
        await auditService.RecordAsync(
            request.ClientLabel,
            VaultraConstants.AuditCategories.McpTools,
            "memory_forget",
            VaultraConstants.AuditOutcomes.Success,
            sw.ElapsedMilliseconds,
            $"Deleted memory {normalizedId} from {targetNs}.",
            sourceIp: request.SourceIp,
            ct: ct).ConfigureAwait(false);

        sseBroadcaster.Publish(VaultraConstants.SseEvents.MemoryChanged, new
        {
            action = "deleted",
            @namespace = targetNs,
            collection = targetNs,
            provider = memoryStore.ProviderId,
            pointId = normalizedId
        });

        return Result<MemoryForgetResponseDto>.Success(new MemoryForgetResponseDto(
            Status: "deleted",
            PointId: normalizedId,
            Message: "Memory permanently deleted."));
    }
}

// --- 5. DeleteAdminMemoryCommand (Dashboard DELETE /admin/api/memories/{id}) ---

public sealed record DeleteAdminMemoryCommand(
    string Namespace,
    string PointId,
    string? SourceIp = null) : IRequest<Result<MemoryForgetResponseDto>>;

public sealed class DeleteAdminMemoryHandler(
    IMemoryStore memoryStore,
    IMemoryMirror memoryMirror,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster,
    IOptions<VaultraOptions> options,
    ILogger<DeleteAdminMemoryHandler> logger) : IRequestHandler<DeleteAdminMemoryCommand, Result<MemoryForgetResponseDto>>
{
    public async Task<Result<MemoryForgetResponseDto>> HandleAsync(DeleteAdminMemoryCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.PointId))
        {
            return Result<MemoryForgetResponseDto>.Failure(
                VaultraConstants.ErrorCodes.ValidationFailed,
                "Point ID is required.",
                StatusCodes.Status400BadRequest);
        }

        var targetNs = string.IsNullOrWhiteSpace(request.Namespace)
            ? options.Value.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();
        var pointId = request.PointId.Trim();

        var sw = Stopwatch.StartNew();
        bool deleted;
        try
        {
            deleted = await memoryStore.DeleteAsync(targetNs, pointId, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Storage delete failed during admin_delete_memory for {PointId} in {Namespace}.", LogSanitizer.Sanitize(pointId), LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                "Owner Dashboard",
                VaultraConstants.AuditCategories.DeniedError,
                "admin_delete_memory",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Storage delete failed for {pointId} ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryForgetResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage delete failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }

        if (!deleted)
        {
            return Result<MemoryForgetResponseDto>.Failure(
                VaultraConstants.ErrorCodes.NotFound,
                $"Memory point '{pointId}' was not found in '{targetNs}'.",
                StatusCodes.Status404NotFound);
        }

        if (memoryMirror.IsEnabled)
        {
            try
            {
                await memoryMirror.OnDeletedAsync(targetNs, pointId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Mirror delete failed during admin_delete_memory for {PointId}.", LogSanitizer.Sanitize(pointId));
            }
        }

        sw.Stop();
        await auditService.RecordAsync(
            "Owner Dashboard",
            VaultraConstants.AuditCategories.Admin,
            "admin_delete_memory",
            VaultraConstants.AuditOutcomes.Success,
            sw.ElapsedMilliseconds,
            $"Deleted memory {pointId} from namespace {targetNs}.",
            sourceIp: request.SourceIp,
            ct: ct).ConfigureAwait(false);

        sseBroadcaster.Publish(VaultraConstants.SseEvents.MemoryChanged, new
        {
            action = "deleted",
            @namespace = targetNs,
            collection = targetNs,
            provider = memoryStore.ProviderId,
            pointId
        });

        return Result<MemoryForgetResponseDto>.Success(new MemoryForgetResponseDto(
            Status: "deleted",
            PointId: pointId,
            Message: "Memory deleted."));
    }
}

// --- 6. GetMemoryStatusQuery (MCP memory_status) ---

public sealed record GetMemoryStatusQuery(bool IsStdioCaller = false) : IRequest<Result<MemoryStatusDto>>;

public sealed class GetMemoryStatusHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IMemoryStore memoryStore,
    IEmbeddingProvider embeddingProvider,
    IMemoryMirror memoryMirror,
    IOptions<VaultraOptions> options) : IRequestHandler<GetMemoryStatusQuery, Result<MemoryStatusDto>>
{
    public async Task<Result<MemoryStatusDto>> HandleAsync(GetMemoryStatusQuery request, CancellationToken ct)
    {
        var embedStatus = embeddingProvider.GetStatus();
        var caps = memoryStore.Capabilities;
        var hasVector = caps.SupportsVectorSearch &&
                        embedStatus.IsReady &&
                        !string.Equals(embedStatus.ProviderId, VaultraConstants.EmbeddingProviders.None, StringComparison.OrdinalIgnoreCase);

        var modes = new List<string> { VaultraConstants.SearchModes.Auto };
        if (caps.SupportsHybridSearch && hasVector)
        {
            modes.Add(VaultraConstants.SearchModes.Hybrid);
        }

        if (hasVector)
        {
            modes.Add(VaultraConstants.SearchModes.Semantic);
        }

        if (caps.SupportsFullTextSearch)
        {
            modes.Add(VaultraConstants.SearchModes.Lexical);
        }

        var deleteEnabled = await MemoryGuardHelper.IsDeleteAllowedAsync(
            dbContextFactory,
            options.Value,
            request.IsStdioCaller,
            ct).ConfigureAwait(false);

        var dto = new MemoryStatusDto(
            Version: VaultraVersion.Current,
            Provider: memoryStore.ProviderId,
            EmbeddingProvider: embedStatus.ProviderId,
            EmbeddingModel: embedStatus.ModelName,
            SearchModes: modes,
            DefaultNamespace: options.Value.Storage.GetEffectiveDefaultNamespace(),
            AllowedCategories: options.Value.Storage.GetEffectiveAllowedCategories(),
            MirrorEnabled: memoryMirror.IsEnabled,
            DeleteEnabled: deleteEnabled,
            Capabilities: caps);

        return Result<MemoryStatusDto>.Success(dto);
    }
}

// --- 7. ListMcpMemoriesQuery (MCP memory_list) ---

public sealed record ListMcpMemoriesQuery(
    string Namespace = "",
    string Category = "any",
    string RepoName = "",
    bool IncludeGlobal = false,
    string Query = "",
    string Sort = "newest",
    int Limit = 20,
    string Offset = "",
    string ClientLabel = "MCP Client",
    string? SourceIp = null) : IRequest<Result<MemoryListResponseDto>>;

public sealed class ListMcpMemoriesQueryValidator : AbstractValidator<ListMcpMemoriesQuery>
{
    public ListMcpMemoriesQueryValidator(IOptions<VaultraOptions> options)
    {
        RuleFor(x => x.Namespace)
            .MaximumLength(64)
            .Must(ns => MemoryValidationRules.IsValidOptionalNamespace(ns, 64))
            .WithMessage("namespace must be at most 64 characters, contain only letters, digits, '.', '_', or '-', and must not contain '..'.");
        RuleFor(x => x.Category)
            .MaximumLength(64)
            .Must(c => MemoryValidationRules.IsValidOptionalCategoryFilter(c, options.Value))
            .WithMessage(_ => $"category must be 'any' or one of: {string.Join(", ", options.Value.Storage.GetEffectiveAllowedCategories())}.");
        RuleFor(x => x.RepoName).MaximumLength(128);
        RuleFor(x => x.Query).MaximumLength(256);
        RuleFor(x => x.Sort)
            .Must(s => string.IsNullOrWhiteSpace(s) || VaultraConstants.MemorySortModes.ValidListSorts.Contains(s.Trim()))
            .WithMessage("sort must be one of: newest, oldest, repo_asc.");
        RuleFor(x => x.Limit).InclusiveBetween(1, 100);
        RuleFor(x => x.Offset).MaximumLength(64);
    }
}

public sealed class ListMcpMemoriesHandler(
    IMemoryStore memoryStore,
    IAuditService auditService,
    IOptions<VaultraOptions> options,
    ILogger<ListMcpMemoriesHandler> logger) : IRequestHandler<ListMcpMemoriesQuery, Result<MemoryListResponseDto>>
{
    public async Task<Result<MemoryListResponseDto>> HandleAsync(ListMcpMemoriesQuery request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var defaultNs = options.Value.Storage.GetEffectiveDefaultNamespace();
        var hasExplicitNs = !string.IsNullOrWhiteSpace(request.Namespace);
        var targetNs = hasExplicitNs ? request.Namespace.Trim() : defaultNs;
        var sort = ListAdminMemoriesHandler.NormalizeSort(request.Sort, hasSearchRelevance: false);
        var queryText = string.IsNullOrWhiteSpace(request.Query) ? null : request.Query.Trim();
        var offset = string.IsNullOrWhiteSpace(request.Offset) ? null : request.Offset.Trim();

        try
        {
            if (hasExplicitNs && !string.Equals(targetNs, defaultNs, StringComparison.Ordinal))
            {
                var nsInfo = await memoryStore.GetNamespaceInfoAsync(targetNs, ct).ConfigureAwait(false);
                if (nsInfo is null)
                {
                    sw.Stop();
                    await auditService.RecordAsync(
                        request.ClientLabel,
                        VaultraConstants.AuditCategories.McpTools,
                        "memory_list",
                        VaultraConstants.AuditOutcomes.Error,
                        sw.ElapsedMilliseconds,
                        $"Namespace '{targetNs}' was not found.",
                        sourceIp: request.SourceIp,
                        ct: ct).ConfigureAwait(false);

                    return Result<MemoryListResponseDto>.Failure(
                        VaultraConstants.ErrorCodes.NotFound,
                        $"Namespace '{targetNs}' was not found.",
                        StatusCodes.Status404NotFound);
                }
            }

            var browse = await memoryStore.BrowseAsync(
                new MemoryBrowseRequest(
                    Namespace: targetNs,
                    QueryText: queryText,
                    Category: request.Category?.Trim(),
                    RepoName: request.RepoName?.Trim(),
                    IncludeGlobal: request.IncludeGlobal,
                    Limit: request.Limit,
                    Offset: offset,
                    Sort: sort),
                ct).ConfigureAwait(false);

            var records = browse.Records
                .Select(r => MemorySliceMapper.ToHitDto(r, includeRawPayload: false))
                .ToArray();

            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.McpTools,
                "memory_list",
                VaultraConstants.AuditOutcomes.Success,
                sw.ElapsedMilliseconds,
                $"provider={memoryStore.ProviderId} ns={targetNs} sort={sort} returned={records.Length} has_more={(browse.NextOffset is not null)}",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryListResponseDto>.Success(new MemoryListResponseDto(
                Namespace: targetNs,
                Collection: targetNs,
                Provider: memoryStore.ProviderId,
                TotalReturned: records.Length,
                NextOffset: browse.NextOffset,
                Records: records));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Storage browse failed during memory_list for namespace {Namespace}.", LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_list",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Storage list failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryListResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage list query failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }
    }
}

// --- 8. GetMemoryByIdQuery (MCP memory_get) ---

public sealed record GetMemoryByIdQuery(
    string PointId,
    string Namespace = "",
    string ClientLabel = "MCP Client",
    string? SourceIp = null) : IRequest<Result<MemoryGetResponseDto>>;

public sealed class GetMemoryByIdQueryValidator : AbstractValidator<GetMemoryByIdQuery>
{
    public GetMemoryByIdQueryValidator()
    {
        RuleFor(x => x.PointId)
            .NotEmpty()
            .MaximumLength(128)
            .Must(id => MemoryValidationRules.IsValidPointId(id, 128))
            .WithMessage("point_id is required (1..128 chars) and must not contain control characters or path traversal.");
        RuleFor(x => x.Namespace)
            .MaximumLength(64)
            .Must(ns => MemoryValidationRules.IsValidOptionalNamespace(ns, 64))
            .WithMessage("namespace must be at most 64 characters, contain only letters, digits, '.', '_', or '-', and must not contain '..'.");
    }
}

public sealed class GetMemoryByIdHandler(
    IMemoryStore memoryStore,
    IAuditService auditService,
    IOptions<VaultraOptions> options,
    ILogger<GetMemoryByIdHandler> logger) : IRequestHandler<GetMemoryByIdQuery, Result<MemoryGetResponseDto>>
{
    public async Task<Result<MemoryGetResponseDto>> HandleAsync(GetMemoryByIdQuery request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var normalizedId = request.PointId.Trim();
        if (memoryStore.Capabilities.RequiresUuidIds)
        {
            if (!Guid.TryParse(normalizedId, out var parsedGuid))
            {
                return Result<MemoryGetResponseDto>.Failure(
                    VaultraConstants.ErrorCodes.ValidationFailed,
                    "point_id must be a valid UUID for the active storage provider.",
                    StatusCodes.Status400BadRequest);
            }

            normalizedId = parsedGuid.ToString("D");
        }

        var targetNs = string.IsNullOrWhiteSpace(request.Namespace)
            ? options.Value.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();

        try
        {
            var found = await memoryStore.GetByIdAsync(targetNs, normalizedId, ct).ConfigureAwait(false);
            if (found is null)
            {
                sw.Stop();
                await auditService.RecordAsync(
                    request.ClientLabel,
                    VaultraConstants.AuditCategories.McpTools,
                    "memory_get",
                    VaultraConstants.AuditOutcomes.Error,
                    sw.ElapsedMilliseconds,
                    $"Memory '{normalizedId}' not found in namespace '{targetNs}'.",
                    sourceIp: request.SourceIp,
                    ct: ct).ConfigureAwait(false);

                return Result<MemoryGetResponseDto>.Failure(
                    VaultraConstants.ErrorCodes.NotFound,
                    $"Memory '{normalizedId}' was not found in namespace '{targetNs}'.",
                    StatusCodes.Status404NotFound);
            }

            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.McpTools,
                "memory_get",
                VaultraConstants.AuditOutcomes.Success,
                sw.ElapsedMilliseconds,
                $"provider={memoryStore.ProviderId} ns={targetNs} point={normalizedId}",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryGetResponseDto>.Success(new MemoryGetResponseDto(
                Namespace: targetNs,
                Collection: targetNs,
                Provider: memoryStore.ProviderId,
                Record: MemorySliceMapper.ToHitDto(found, includeRawPayload: false)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Storage lookup failed during memory_get for {PointId} in {Namespace}.", LogSanitizer.Sanitize(normalizedId), LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_get",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Storage lookup failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryGetResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage lookup failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }
    }
}

// --- 9. ForgetMemoryBatchCommand (MCP memory_forget_batch — 4-Layer Guarded) ---

public sealed record ForgetMemoryBatchCommand(
    IReadOnlyList<string> PointIds,
    bool Confirm = false,
    string Namespace = "",
    bool IsStdioCaller = false,
    string ClientLabel = "MCP Client",
    string? SourceIp = null) : IRequest<Result<MemoryForgetBatchResponseDto>>;

public sealed class ForgetMemoryBatchCommandValidator : AbstractValidator<ForgetMemoryBatchCommand>
{
    public ForgetMemoryBatchCommandValidator()
    {
        RuleFor(x => x.PointIds)
            .NotNull()
            .Must(ids => ids is { Count: >= 1 and <= 50 })
            .WithMessage("point_ids must contain between 1 and 50 items.");
        RuleForEach(x => x.PointIds)
            .NotEmpty()
            .MaximumLength(128)
            .Must(id => MemoryValidationRules.IsValidPointId(id, 128))
            .WithMessage("Each point_id must be 1..128 characters and must not contain control characters or path traversal.")
            .When(x => x.PointIds is not null);
        RuleFor(x => x.Namespace)
            .MaximumLength(64)
            .Must(ns => MemoryValidationRules.IsValidOptionalNamespace(ns, 64))
            .WithMessage("namespace must be at most 64 characters, contain only letters, digits, '.', '_', or '-', and must not contain '..'.");
    }
}

public sealed class ForgetMemoryBatchHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IMemoryStore memoryStore,
    IMemoryMirror memoryMirror,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster,
    IOptions<VaultraOptions> options,
    ILogger<ForgetMemoryBatchHandler> logger) : IRequestHandler<ForgetMemoryBatchCommand, Result<MemoryForgetBatchResponseDto>>
{
    public async Task<Result<MemoryForgetBatchResponseDto>> HandleAsync(ForgetMemoryBatchCommand request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();

        // Layer 1: allow_remote_delete toggle (or explicit AllowStdioDelete for local stdio)
        var deleteAllowed = await MemoryGuardHelper.IsDeleteAllowedAsync(
            dbContextFactory,
            options.Value,
            request.IsStdioCaller,
            ct).ConfigureAwait(false);
        if (!deleteAllowed)
        {
            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_forget_batch",
                VaultraConstants.AuditOutcomes.Denied,
                sw.ElapsedMilliseconds,
                $"Remote delete disabled (AllowRemoteDelete=false) for batch of {request.PointIds.Count} point(s).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryForgetBatchResponseDto>.Failure(
                VaultraConstants.ErrorCodes.RemoteDeleteDisabled,
                "Memory deletion via MCP is disabled. Enable 'AllowRemoteDelete' in the Operator Dashboard to allow memory_forget_batch.",
                StatusCodes.Status403Forbidden);
        }

        // Layer 2: Namespace writability & deduplicated ID format validation
        var targetNs = string.IsNullOrWhiteSpace(request.Namespace)
            ? options.Value.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();

        try
        {
            var (writeGuardError, _) = await MemoryGuardHelper.EnsureNamespaceWritableAsync(
                memoryStore,
                options.Value,
                targetNs,
                ct).ConfigureAwait(false);
            if (writeGuardError is not null)
            {
                sw.Stop();
                await auditService.RecordAsync(
                    request.ClientLabel,
                    VaultraConstants.AuditCategories.DeniedError,
                    "memory_forget_batch",
                    VaultraConstants.AuditOutcomes.Denied,
                    sw.ElapsedMilliseconds,
                    $"Blocked memory_forget_batch on browse_only namespace '{targetNs}'.",
                    sourceIp: request.SourceIp,
                    ct: ct).ConfigureAwait(false);

                return Result<MemoryForgetBatchResponseDto>.Failure(writeGuardError);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Namespace inspection failed during memory_forget_batch for {Namespace}.", LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_forget_batch",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Namespace inspection failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryForgetBatchResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage namespace inspection failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }

        var uniqueIds = new List<string>(request.PointIds.Count);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var rawId in request.PointIds)
        {
            var normalizedId = rawId.Trim();
            if (memoryStore.Capabilities.RequiresUuidIds)
            {
                if (!Guid.TryParse(normalizedId, out var parsedGuid))
                {
                    return Result<MemoryForgetBatchResponseDto>.Failure(
                        VaultraConstants.ErrorCodes.ValidationFailed,
                        "Every point_id must be a valid UUID for the active storage provider.",
                        StatusCodes.Status400BadRequest);
                }

                normalizedId = parsedGuid.ToString("D");
            }

            if (seenIds.Add(normalizedId))
            {
                uniqueIds.Add(normalizedId);
            }
        }

        // Layer 3: Existence check for each requested ID
        var matched = new List<MemoryRecord>(uniqueIds.Count);
        var notFoundIds = new List<string>();
        try
        {
            foreach (var id in uniqueIds)
            {
                var found = await memoryStore.GetByIdAsync(targetNs, id, ct).ConfigureAwait(false);
                if (found is not null)
                {
                    matched.Add(found);
                }
                else
                {
                    notFoundIds.Add(id);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Storage lookup failed during memory_forget_batch in {Namespace}.", LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_forget_batch",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Storage lookup failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryForgetBatchResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage lookup failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }

        if (matched.Count == 0)
        {
            return Result<MemoryForgetBatchResponseDto>.Failure(
                VaultraConstants.ErrorCodes.NotFound,
                $"None of the {uniqueIds.Count} requested memory ID(s) were found in namespace '{targetNs}'.",
                StatusCodes.Status404NotFound);
        }

        var items = matched
            .Select(m => new MemoryForgetBatchItemDto(
                PointId: m.Id,
                DocumentPreview: MemoryGuardHelper.BuildDocumentPreview(m.Document),
                Category: m.Category,
                RepoName: m.RepoName,
                StoredAt: m.StoredAt))
            .ToArray();

        // Layer 4: Two-step confirmation gate
        if (!request.Confirm)
        {
            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.McpTools,
                "memory_forget_batch",
                VaultraConstants.AuditOutcomes.Success,
                sw.ElapsedMilliseconds,
                $"Previewed batch delete ns={targetNs} requested={uniqueIds.Count} matched={matched.Count} not_found={notFoundIds.Count}",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryForgetBatchResponseDto>.Success(new MemoryForgetBatchResponseDto(
                Status: "confirmation_required",
                Namespace: targetNs,
                RequestedCount: uniqueIds.Count,
                MatchedCount: matched.Count,
                DeletedCount: 0,
                NotFoundIds: notFoundIds,
                Items: items,
                Message: "Preview only. Re-call memory_forget_batch with confirm=true to permanently delete the matched memories."));
        }

        var matchedIds = matched.Select(m => m.Id).ToArray();
        int deletedCount;
        try
        {
            deletedCount = await memoryStore.DeleteManyAsync(targetNs, matchedIds, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Storage batch delete failed during memory_forget_batch in {Namespace}.", LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_forget_batch",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Storage batch delete failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryForgetBatchResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage batch delete failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }

        if (memoryMirror.IsEnabled)
        {
            try
            {
                await memoryMirror.OnDeletedManyAsync(targetNs, matchedIds, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Mirror batch delete failed for {Count} records in {Namespace}.", matchedIds.Length, LogSanitizer.Sanitize(targetNs));
                await auditService.RecordAsync(
                    $"Mirror ({memoryMirror.MirrorId})",
                    VaultraConstants.AuditCategories.Mirror,
                    "mirror_delete_batch",
                    VaultraConstants.AuditOutcomes.Error,
                    0,
                    $"Mirror batch delete failed for {matchedIds.Length} record(s) ({ex.GetType().Name}).",
                    sourceIp: request.SourceIp,
                    ct: ct).ConfigureAwait(false);
            }
        }

        sw.Stop();
        await auditService.RecordAsync(
            request.ClientLabel,
            VaultraConstants.AuditCategories.McpTools,
            "memory_forget_batch",
            VaultraConstants.AuditOutcomes.Success,
            sw.ElapsedMilliseconds,
            $"Deleted {deletedCount} memory record(s) from {targetNs} (requested={uniqueIds.Count}, not_found={notFoundIds.Count}).",
            sourceIp: request.SourceIp,
            ct: ct).ConfigureAwait(false);

        sseBroadcaster.Publish(VaultraConstants.SseEvents.MemoryChanged, new
        {
            action = "deleted_batch",
            @namespace = targetNs,
            collection = targetNs,
            provider = memoryStore.ProviderId,
            pointIds = matchedIds,
            deletedCount
        });

        return Result<MemoryForgetBatchResponseDto>.Success(new MemoryForgetBatchResponseDto(
            Status: "deleted",
            Namespace: targetNs,
            RequestedCount: uniqueIds.Count,
            MatchedCount: matched.Count,
            DeletedCount: deletedCount,
            NotFoundIds: notFoundIds,
            Items: items,
            Message: $"Permanently deleted {deletedCount} memory record(s)."));
    }
}

// --- 10. ListMcpNamespacesQuery (MCP memory_namespaces) ---

public sealed record ListMcpNamespacesQuery(
    string Namespace = "",
    string ClientLabel = "MCP Client",
    string? SourceIp = null) : IRequest<Result<MemoryNamespacesResponseDto>>;

public sealed class ListMcpNamespacesQueryValidator : AbstractValidator<ListMcpNamespacesQuery>
{
    public ListMcpNamespacesQueryValidator()
    {
        RuleFor(x => x.Namespace)
            .MaximumLength(64)
            .Must(ns => MemoryValidationRules.IsValidOptionalNamespace(ns, 64))
            .WithMessage("namespace must be at most 64 characters, contain only letters, digits, '.', '_', or '-', and must not contain '..'.");
    }
}

public sealed class ListMcpNamespacesHandler(
    IMemoryStore memoryStore,
    IAuditService auditService,
    IOptions<VaultraOptions> options,
    ILogger<ListMcpNamespacesHandler> logger) : IRequestHandler<ListMcpNamespacesQuery, Result<MemoryNamespacesResponseDto>>
{
    public async Task<Result<MemoryNamespacesResponseDto>> HandleAsync(ListMcpNamespacesQuery request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var defaultNs = options.Value.Storage.GetEffectiveDefaultNamespace();
        var filterNs = request.Namespace?.Trim() ?? string.Empty;

        try
        {
            MemoryNamespaceItemDto[] items;
            if (string.IsNullOrWhiteSpace(filterNs))
            {
                var all = await memoryStore.ListNamespacesAsync(ct).ConfigureAwait(false);
                items = all.Select(MemoryGuardHelper.ToNamespaceItemDto).ToArray();
            }
            else
            {
                var info = await memoryStore.GetNamespaceInfoAsync(filterNs, ct).ConfigureAwait(false);
                if (info is null)
                {
                    sw.Stop();
                    await auditService.RecordAsync(
                        request.ClientLabel,
                        VaultraConstants.AuditCategories.McpTools,
                        "memory_namespaces",
                        VaultraConstants.AuditOutcomes.Error,
                        sw.ElapsedMilliseconds,
                        $"Namespace '{filterNs}' was not found.",
                        sourceIp: request.SourceIp,
                        ct: ct).ConfigureAwait(false);

                    return Result<MemoryNamespacesResponseDto>.Failure(
                        VaultraConstants.ErrorCodes.NotFound,
                        $"Namespace '{filterNs}' was not found.",
                        StatusCodes.Status404NotFound);
                }

                items = [MemoryGuardHelper.ToNamespaceItemDto(info)];
            }

            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.McpTools,
                "memory_namespaces",
                VaultraConstants.AuditOutcomes.Success,
                sw.ElapsedMilliseconds,
                $"provider={memoryStore.ProviderId} filter={(string.IsNullOrEmpty(filterNs) ? "*" : filterNs)} total={items.Length}",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryNamespacesResponseDto>.Success(new MemoryNamespacesResponseDto(
                Provider: memoryStore.ProviderId,
                DefaultNamespace: defaultNs,
                SupportsMultipleNamespaces: memoryStore.Capabilities.SupportsMultipleNamespaces,
                Total: items.Length,
                Namespaces: items));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Namespace discovery failed during memory_namespaces.");
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_namespaces",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Namespace discovery failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryNamespacesResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage namespace query failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }
    }
}

// --- 11. EnsureNamespaceCommand (MCP memory_namespace_create) ---

public sealed record EnsureNamespaceCommand(
    string Namespace,
    string ClientLabel = "MCP Client",
    string? SourceIp = null) : IRequest<Result<MemoryNamespaceCreateResponseDto>>;

public sealed class EnsureNamespaceCommandValidator : AbstractValidator<EnsureNamespaceCommand>
{
    public EnsureNamespaceCommandValidator()
    {
        RuleFor(x => x.Namespace)
            .NotEmpty()
            .MaximumLength(64)
            .Must(MemoryValidationRules.IsValidCreateNamespace)
            .WithMessage("namespace must be 1..64 characters, start with a letter or digit, contain only letters, digits, '.', '_', or '-', and must not contain '..'.");
    }
}

public sealed class EnsureNamespaceHandler(
    IMemoryStore memoryStore,
    IEmbeddingProvider embeddingProvider,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster,
    IOptions<VaultraOptions> options,
    ILogger<EnsureNamespaceHandler> logger) : IRequestHandler<EnsureNamespaceCommand, Result<MemoryNamespaceCreateResponseDto>>
{
    public async Task<Result<MemoryNamespaceCreateResponseDto>> HandleAsync(EnsureNamespaceCommand request, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var targetNs = request.Namespace.Trim();

        // Guard 1: Secret-Guard scan on namespace name
        var secretCheck = SecretGuard.Scan(targetNs, options.Value.Auth.GetAcceptedPatPrefixes());
        if (secretCheck.IsBlocked)
        {
            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_namespace_create",
                VaultraConstants.AuditOutcomes.Blocked,
                sw.ElapsedMilliseconds,
                $"Secret-Guard blocked namespace name (rule={secretCheck.RuleName}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryNamespaceCreateResponseDto>.Failure(
                VaultraConstants.ErrorCodes.SecretBlocked,
                secretCheck.Message!,
                StatusCodes.Status400BadRequest);
        }

        // Guard 2: Provider multi-namespace capability
        if (!memoryStore.Capabilities.SupportsMultipleNamespaces)
        {
            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_namespace_create",
                VaultraConstants.AuditOutcomes.Denied,
                sw.ElapsedMilliseconds,
                $"Provider '{memoryStore.ProviderId}' does not support multiple namespaces.",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryNamespaceCreateResponseDto>.Failure(
                VaultraConstants.ErrorCodes.UnsupportedOperation,
                "The active storage provider does not support creating multiple namespaces.",
                StatusCodes.Status400BadRequest);
        }

        try
        {
            // Guard 3: browse_only / legacy-qdrant-flat protection
            var (writeGuardError, existingInfo) = await MemoryGuardHelper.EnsureNamespaceWritableAsync(
                memoryStore,
                options.Value,
                targetNs,
                ct).ConfigureAwait(false);
            if (writeGuardError is not null)
            {
                sw.Stop();
                await auditService.RecordAsync(
                    request.ClientLabel,
                    VaultraConstants.AuditCategories.DeniedError,
                    "memory_namespace_create",
                    VaultraConstants.AuditOutcomes.Denied,
                    sw.ElapsedMilliseconds,
                    $"Blocked namespace creation for browse_only target '{targetNs}'.",
                    sourceIp: request.SourceIp,
                    ct: ct).ConfigureAwait(false);

                return Result<MemoryNamespaceCreateResponseDto>.Failure(writeGuardError);
            }

            var existedBefore = existingInfo is not null;
            if (!existedBefore)
            {
                var embedStatus = embeddingProvider.GetStatus();
                int? vectorDims = embedStatus.Dimensions is > 0 ? embedStatus.Dimensions : null;
                await memoryStore.EnsureNamespaceAsync(targetNs, vectorDims, ct).ConfigureAwait(false);
            }

            var finalInfo = await memoryStore.GetNamespaceInfoAsync(targetNs, ct).ConfigureAwait(false)
                ?? existingInfo
                ?? new MemoryNamespaceInfo(
                    Name: targetNs,
                    Mode: VaultraConstants.NamespaceModeFull,
                    Count: 0,
                    VectorSize: null,
                    VectorDistance: VaultraConstants.DefaultVectorDistance,
                    VectorName: null,
                    Status: "green",
                    ProviderId: memoryStore.ProviderId,
                    Badge: null);

            var status = existedBefore ? "exists" : "created";
            sw.Stop();
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.McpTools,
                "memory_namespace_create",
                VaultraConstants.AuditOutcomes.Success,
                sw.ElapsedMilliseconds,
                $"provider={memoryStore.ProviderId} ns={targetNs} status={status}",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            if (!existedBefore)
            {
                sseBroadcaster.Publish(VaultraConstants.SseEvents.MemoryChanged, new
                {
                    action = "namespace_created",
                    @namespace = targetNs,
                    collection = targetNs,
                    provider = memoryStore.ProviderId
                });
            }

            return Result<MemoryNamespaceCreateResponseDto>.Success(new MemoryNamespaceCreateResponseDto(
                Status: status,
                Provider: memoryStore.ProviderId,
                Namespace: MemoryGuardHelper.ToNamespaceItemDto(finalInfo)));
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Namespace creation failed during memory_namespace_create for {Namespace}.", LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                request.ClientLabel,
                VaultraConstants.AuditCategories.DeniedError,
                "memory_namespace_create",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Namespace creation failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MemoryNamespaceCreateResponseDto>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Storage namespace creation failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }
    }
}

internal static partial class MemoryValidationRules
{
    [GeneratedRegex(@"^[A-Za-z0-9._-]+$", RegexOptions.Compiled, 100)]
    private static partial Regex SafeNamespaceRegex();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$", RegexOptions.Compiled, 100)]
    private static partial Regex StrictCreateNamespaceRegex();

    public static bool IsValidOptionalNamespace(string? ns, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(ns))
        {
            return true;
        }

        var trimmed = ns.Trim();
        return trimmed.Length <= maxLength &&
               trimmed is not ("." or "..") &&
               !trimmed.Contains("..", StringComparison.Ordinal) &&
               SafeNamespaceRegex().IsMatch(trimmed);
    }

    public static bool IsValidCreateNamespace(string? ns)
    {
        if (string.IsNullOrWhiteSpace(ns))
        {
            return false;
        }

        var trimmed = ns.Trim();
        return trimmed.Length <= 64 &&
               !trimmed.Contains("..", StringComparison.Ordinal) &&
               StrictCreateNamespaceRegex().IsMatch(trimmed);
    }

    public static bool IsValidOptionalCategoryFilter(string? category, VaultraOptions options)
    {
        var trimmed = (category ?? VaultraConstants.MemoryCategories.Any).Trim();
        if (string.IsNullOrEmpty(trimmed) ||
            string.Equals(trimmed, VaultraConstants.MemoryCategories.Any, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(trimmed, "All", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!options.Storage.IsCategoryStrict())
        {
            return true;
        }

        return options.Storage.GetEffectiveAllowedCategories()
            .Contains(trimmed, StringComparer.OrdinalIgnoreCase);
    }

    public static bool IsValidPointId(string? id, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        var trimmed = id.Trim();
        return trimmed.Length <= maxLength &&
               !trimmed.Contains("..", StringComparison.Ordinal) &&
               !trimmed.Any(char.IsControl);
    }
}

internal static class MemoryGuardHelper
{
    public static async Task<bool> IsDeleteAllowedAsync(
        IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
        VaultraOptions options,
        bool isStdioCaller,
        CancellationToken ct)
    {
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var setting = await db.AppSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == VaultraConstants.AllowRemoteDeleteSettingKey, ct)
            .ConfigureAwait(false);

        var allowRemoteDelete = string.Equals(setting?.Value, "true", StringComparison.OrdinalIgnoreCase);
        return allowRemoteDelete || (isStdioCaller && options.AllowStdioDelete);
    }

    public static async Task<(AppError? Error, MemoryNamespaceInfo? ExistingInfo)> EnsureNamespaceWritableAsync(
        IMemoryStore memoryStore,
        VaultraOptions options,
        string targetNs,
        CancellationToken ct)
    {
        var defaultNs = options.Storage.GetEffectiveDefaultNamespace();
        if (memoryStore.Capabilities.LegacyQdrantFlatCompatible &&
            !string.Equals(targetNs, defaultNs, StringComparison.Ordinal))
        {
            return (
                new AppError(
                    VaultraConstants.ErrorCodes.NamespaceBrowseOnly,
                    $"Namespace '{targetNs}' is Browse Only under legacy-qdrant-flat profile. Modifications are restricted to '{defaultNs}'.",
                    StatusCodes.Status400BadRequest),
                null);
        }

        var existingNs = await memoryStore.GetNamespaceInfoAsync(targetNs, ct).ConfigureAwait(false);
        if (existingNs is not null &&
            string.Equals(existingNs.Mode, VaultraConstants.NamespaceModeBrowseOnly, StringComparison.OrdinalIgnoreCase))
        {
            return (
                new AppError(
                    VaultraConstants.ErrorCodes.NamespaceBrowseOnly,
                    $"Namespace '{targetNs}' is Browse Only and cannot be modified.",
                    StatusCodes.Status400BadRequest),
                existingNs);
        }

        return (null, existingNs);
    }

    public static string BuildDocumentPreview(string document) =>
        document.Length > 240 ? document[..240] + "..." : document;

    public static MemoryNamespaceItemDto ToNamespaceItemDto(MemoryNamespaceInfo info) =>
        new(
            Name: info.Name,
            Mode: info.Mode,
            Writable: !string.Equals(info.Mode, VaultraConstants.NamespaceModeBrowseOnly, StringComparison.OrdinalIgnoreCase),
            Count: info.Count,
            VectorSize: info.VectorSize,
            VectorDistance: info.VectorDistance,
            VectorName: info.VectorName,
            Status: info.Status,
            ProviderId: info.ProviderId,
            Badge: info.Badge);
}

internal static class MemorySliceMapper
{
    public static MemorySearchHitDto ToHitDto(MemoryRecord record, bool includeRawPayload)
    {
        var markdownPreview = MarkdownMemoryCodec.RenderPreview(record, includeWikilinks: true, maxChars: 1200);
        return new MemorySearchHitDto(
            PointId: record.Id,
            Score: record.Score,
            Document: record.Document,
            Category: record.Category,
            RepoName: record.RepoName,
            Subdir: record.Subdir,
            Tags: record.Tags,
            TopicKey: record.TopicKey,
            Links: record.Links,
            StoredAt: record.StoredAt,
            StoredBy: record.StoredBy,
            SourcePath: record.SourcePath,
            MarkdownPreview: markdownPreview,
            RawPayload: includeRawPayload ? record.RawPayload : null);
    }
}
