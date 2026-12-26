using System.Diagnostics;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Mediator;
using VaultraMcp.Core.Common.Security;
using VaultraMcp.Core.Data;
using VaultraMcp.Core.Data.Entities;
using VaultraMcp.Core.Infrastructure.Audit;
using VaultraMcp.Core.Infrastructure.Auth;
using VaultraMcp.Core.Infrastructure.Events;
using VaultraMcp.Core.Infrastructure.System;

namespace VaultraMcp.Core.Features.Admin;

// --- DTOs (Locked 1:1 with Section 6.3 & frontend/src/lib/types.ts) ---

public sealed record AuthMeDto(
    bool Authenticated,
    DateTime? ExpiresUtc,
    string AppVersion);

public sealed record PendingConsentDto(
    string Id,
    string ClientId,
    string ClientName,
    string Scope,
    string RedirectUri,
    string CodeChallengePreview,
    string PkceMethod,
    DateTime CreatedUtc,
    DateTime ExpiresUtc);

public sealed record AuditLogItemDto(
    string Id,
    DateTime TimestampUtc,
    string ClientLabel,
    string Category,
    string Action,
    string Outcome,
    long LatencyMs,
    string Detail);

public sealed record CategoryCountDto(
    string Category,
    int Count);

public sealed record RepoCountDto(
    string RepoName,
    int Count);

public sealed record ToolTraffic24hDto(
    int SearchCount,
    int StoreCount,
    int ForgetCount,
    int DeniedCount,
    long AvgLatencyMs,
    double ErrorRatePct);

public sealed record OverviewDto(
    string StorageProvider,
    bool StorageHealthy,
    string StorageMessage,
    MemoryStoreCapabilities StorageCapabilities,
    string PrimaryNamespace,
    long TotalMemoriesAllNamespaces,
    long PrimaryNamespaceCount,
    IReadOnlyList<MemoryNamespaceInfo> Namespaces,
    double WorkingSetMb,
    double ManagedHeapMb,
    double MemoryLimitMb,
    bool SqliteControlPlaneHealthy,
    EmbeddingStatusDto Embedding,
    MirrorStatusDto Mirror,
    int ActiveOAuthTokens,
    int ActivePatTokens,
    int McpCalls24h,
    bool AllowRemoteDelete,
    IReadOnlyList<string> AllowedCategories,
    IReadOnlyList<PendingConsentDto> PendingApprovals,
    IReadOnlyList<AuditLogItemDto> RecentActivity,
    IReadOnlyList<CategoryCountDto> CategoryDistribution,
    IReadOnlyList<RepoCountDto> TopRepos,
    ToolTraffic24hDto ToolTraffic24h,
    string AppVersion);

public sealed record StorageProviderSummaryDto(
    string ProviderId,
    string DisplayName,
    string? Profile,
    string DefaultNamespace,
    bool Healthy,
    string Message,
    string? Detail,
    MemoryStoreCapabilities Capabilities);

public sealed record ProvidersSummaryDto(
    StorageProviderSummaryDto Storage,
    EmbeddingStatusDto Embedding,
    MirrorStatusDto Mirror,
    IReadOnlyList<string> AllowedCategories,
    bool StrictCategories,
    bool AllowRemoteDelete,
    IReadOnlyList<string> AcceptedPatPrefixes,
    IReadOnlyList<EmbeddingPresetInfo> EmbeddingPresets,
    string AppVersion);

public sealed record ClientSnippetsDto(
    string PublicOrigin,
    string McpUrl,
    string ClaudeDesktopStdio,
    string CursorStdio,
    string CursorHttp,
    string AntigravityPat,
    string GeminiWebOAuthSummary,
    string DockerCompose);

public sealed record OAuthConnectorDto(
    string McpUrl,
    string PublicOrigin,
    string ClientId,
    string ClientName,
    string ClientSecretFingerprint,
    bool HasPreviousSecret,
    DateTime? PreviousSecretExpiresUtc,
    bool AllowRemoteDelete,
    string TokenPrefix,
    IReadOnlyList<string> AcceptedPatPrefixes,
    IReadOnlyList<PendingConsentDto> PendingRequests);

public sealed record RotateSecretResultDto(
    string ClientId,
    string NewClientSecret,
    string NewFingerprint,
    string Mode,
    DateTime? PreviousSecretExpiresUtc);

public sealed record TokenListItemDto(
    string Id,
    string FamilyOrTokenId,
    string ClientLabel,
    string Type,
    string Scope,
    string Fingerprint,
    DateTime CreatedUtc,
    DateTime? ExpiresUtc,
    DateTime? LastUsedUtc,
    string Status);

public sealed record CreatePatResultDto(
    string Id,
    string Label,
    string PlaintextToken,
    string Fingerprint,
    string Scope,
    DateTime CreatedUtc,
    DateTime? ExpiresUtc);

public sealed record ApiErrorPayload(
    string ErrorCode,
    string Message,
    IReadOnlyDictionary<string, string[]>? ValidationErrors = null);

// --- 1. Overview ---

public sealed record GetOverviewQuery : IRequest<Result<OverviewDto>>;

public sealed class GetOverviewHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IMemoryStore memoryStore,
    IEmbeddingProvider embeddingProvider,
    IMemoryMirror memoryMirror,
    IOptions<VaultraOptions> options,
    ILogger<GetOverviewHandler> logger) : IRequestHandler<GetOverviewQuery, Result<OverviewDto>>
{
    public async Task<Result<OverviewDto>> HandleAsync(GetOverviewQuery request, CancellationToken ct)
    {
        var primaryNs = options.Value.Storage.GetEffectiveDefaultNamespace();
        var allowedCategories = options.Value.Storage.GetEffectiveAllowedCategories();
        var storeHealth = await memoryStore.CheckHealthAsync(ct).ConfigureAwait(false);
        IReadOnlyList<MemoryNamespaceInfo> namespaces = [];

        if (storeHealth.IsHealthy)
        {
            try
            {
                namespaces = await memoryStore.ListNamespacesAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Failed to list storage namespaces during overview aggregation.");
                namespaces = [];
            }
        }

        var totalMemories = namespaces.Sum(n => n.Count);
        var primaryCount = namespaces.FirstOrDefault(n => string.Equals(n.Name, primaryNs, StringComparison.Ordinal))?.Count ?? 0L;

        var now = DateTime.UtcNow;
        var since24h = now.AddHours(-24);

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var sqliteOk = await db.Database.CanConnectAsync(ct).ConfigureAwait(false);

        var allowRemoteDeleteSetting = await db.AppSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == VaultraConstants.AllowRemoteDeleteSettingKey, ct)
            .ConfigureAwait(false);
        var allowRemoteDelete = string.Equals(allowRemoteDeleteSetting?.Value, "true", StringComparison.OrdinalIgnoreCase);

        var activeOAuth = await db.OAuthRefreshTokens
            .AsNoTracking()
            .CountAsync(r => r.RevokedUtc == null && r.RotatedUtc == null && r.ExpiresUtc > now, ct)
            .ConfigureAwait(false);

        var activePat = await db.PersonalAccessTokens
            .AsNoTracking()
            .CountAsync(p => p.RevokedUtc == null && (p.ExpiresUtc == null || p.ExpiresUtc > now), ct)
            .ConfigureAwait(false);

        var trafficGroups24h = await db.AuditLogs
            .AsNoTracking()
            .Where(a => a.TimestampUtc >= since24h)
            .GroupBy(a => new { a.Category, a.Action, a.Outcome })
            .Select(g => new
            {
                g.Key.Category,
                g.Key.Action,
                g.Key.Outcome,
                Count = g.Count(),
                SumLatencyMs = g.Sum(x => x.LatencyMs)
            })
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var totalLogs24h = trafficGroups24h.Sum(g => g.Count);
        var totalLatency24h = trafficGroups24h.Sum(g => g.SumLatencyMs);
        var mcpCalls24h = trafficGroups24h
            .Where(g => string.Equals(g.Category, VaultraConstants.AuditCategories.McpTools, StringComparison.Ordinal))
            .Sum(g => g.Count);
        var searchCount = trafficGroups24h
            .Where(g => string.Equals(g.Action, "memory_search", StringComparison.OrdinalIgnoreCase))
            .Sum(g => g.Count);
        var storeCount = trafficGroups24h
            .Where(g => string.Equals(g.Action, "memory_store", StringComparison.OrdinalIgnoreCase))
            .Sum(g => g.Count);
        var forgetCount = trafficGroups24h
            .Where(g => string.Equals(g.Action, "memory_forget", StringComparison.OrdinalIgnoreCase))
            .Sum(g => g.Count);
        var deniedCount = trafficGroups24h
            .Where(g =>
                string.Equals(g.Category, VaultraConstants.AuditCategories.DeniedError, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(g.Outcome, VaultraConstants.AuditOutcomes.Denied, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(g.Outcome, VaultraConstants.AuditOutcomes.Blocked, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(g.Outcome, VaultraConstants.AuditOutcomes.Error, StringComparison.OrdinalIgnoreCase))
            .Sum(g => g.Count);
        var avgLatencyMs = totalLogs24h > 0
            ? (long)Math.Round(totalLatency24h / (double)totalLogs24h, MidpointRounding.AwayFromZero)
            : 0L;
        var errorRatePct = totalLogs24h > 0
            ? Math.Round(deniedCount * 100.0 / totalLogs24h, 1, MidpointRounding.AwayFromZero)
            : 0.0;
        var toolTraffic24h = new ToolTraffic24hDto(
            searchCount,
            storeCount,
            forgetCount,
            deniedCount,
            avgLatencyMs,
            errorRatePct);

        var (categoryDistribution, topRepos) = await ComputePrimaryDistributionAsync(
            primaryNs,
            allowedCategories,
            storeHealth.IsHealthy,
            ct).ConfigureAwait(false);

        var clients = await db.OAuthClients
            .AsNoTracking()
            .ToDictionaryAsync(c => c.ClientId, c => c.ClientName, StringComparer.Ordinal, ct)
            .ConfigureAwait(false);

        var pendingEntities = await db.OAuthConsentRequests
            .AsNoTracking()
            .Where(c => c.Status == "pending" && c.ExpiresUtc > now)
            .OrderByDescending(c => c.CreatedUtc)
            .Take(10)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var pendingDtos = pendingEntities.Select(c => new PendingConsentDto(
            c.Id,
            c.ClientId,
            clients.GetValueOrDefault(c.ClientId, c.ClientId),
            c.Scope,
            c.RedirectUri,
            c.CodeChallenge.Length > 24 ? c.CodeChallenge[..24] + "..." : c.CodeChallenge,
            c.CodeChallengeMethod,
            c.CreatedUtc,
            c.ExpiresUtc)).ToArray();

        var recentLogs = await db.AuditLogs
            .AsNoTracking()
            .OrderByDescending(a => a.TimestampUtc)
            .Take(6)
            .Select(a => new AuditLogItemDto(
                a.Id,
                a.TimestampUtc,
                a.ClientLabel,
                a.Category,
                a.Action,
                a.Outcome,
                a.LatencyMs,
                a.Detail))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        using var proc = Process.GetCurrentProcess();
        var workingSetMb = Math.Round(proc.WorkingSet64 / (1024.0 * 1024.0), 1);
        var managedHeapMb = Math.Round(GC.GetTotalMemory(false) / (1024.0 * 1024.0), 1);
        var limitMb = LinuxCgroupMemoryReader.ResolveProcessMemoryLimitMb();

        return Result<OverviewDto>.Success(new OverviewDto(
            StorageProvider: memoryStore.ProviderId,
            StorageHealthy: storeHealth.IsHealthy,
            StorageMessage: storeHealth.Message,
            StorageCapabilities: memoryStore.Capabilities,
            PrimaryNamespace: primaryNs,
            TotalMemoriesAllNamespaces: totalMemories,
            PrimaryNamespaceCount: primaryCount,
            Namespaces: namespaces,
            WorkingSetMb: workingSetMb,
            ManagedHeapMb: managedHeapMb,
            MemoryLimitMb: limitMb,
            SqliteControlPlaneHealthy: sqliteOk,
            Embedding: embeddingProvider.GetStatus(),
            Mirror: memoryMirror.GetStatus(),
            ActiveOAuthTokens: activeOAuth,
            ActivePatTokens: activePat,
            McpCalls24h: mcpCalls24h,
            AllowRemoteDelete: allowRemoteDelete,
            AllowedCategories: allowedCategories,
            PendingApprovals: pendingDtos,
            RecentActivity: recentLogs,
            CategoryDistribution: categoryDistribution,
            TopRepos: topRepos,
            ToolTraffic24h: toolTraffic24h,
            AppVersion: VaultraVersion.Current));
    }

    private async Task<(IReadOnlyList<CategoryCountDto> Categories, IReadOnlyList<RepoCountDto> TopRepos)> ComputePrimaryDistributionAsync(
        string primaryNs,
        IReadOnlyList<string> allowedCategories,
        bool storeHealthy,
        CancellationToken ct)
    {
        if (!storeHealthy)
        {
            return (allowedCategories.Select(c => new CategoryCountDto(c, 0)).ToArray(), []);
        }

        try
        {
            var records = new List<MemoryRecord>();
            string? offset = null;
            const int maxScan = 500;

            while (records.Count < maxScan)
            {
                var page = await memoryStore.BrowseAsync(
                    new MemoryBrowseRequest(
                        Namespace: primaryNs,
                        Limit: Math.Min(100, maxScan - records.Count),
                        Offset: offset,
                        Sort: VaultraConstants.MemorySortModes.Newest),
                    ct).ConfigureAwait(false);

                if (page.Records.Count == 0)
                {
                    break;
                }

                records.AddRange(page.Records);
                if (string.IsNullOrWhiteSpace(page.NextOffset))
                {
                    break;
                }

                offset = page.NextOffset;
            }

            var categoryCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var cat in allowedCategories)
            {
                categoryCounts[cat] = 0;
            }

            var repoCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in records)
            {
                var cat = string.IsNullOrWhiteSpace(item.Category) ? "other" : item.Category.Trim().ToLowerInvariant();
                categoryCounts[cat] = categoryCounts.TryGetValue(cat, out var existingCat) ? existingCat + 1 : 1;

                var repo = string.IsNullOrWhiteSpace(item.RepoName) ? VaultraConstants.DefaultRepoName : item.RepoName.Trim();
                repoCounts[repo] = repoCounts.TryGetValue(repo, out var existingRepo) ? existingRepo + 1 : 1;
            }

            var orderedCategories = new List<CategoryCountDto>();
            var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var cat in allowedCategories)
            {
                if (emitted.Add(cat))
                {
                    orderedCategories.Add(new CategoryCountDto(cat, categoryCounts.GetValueOrDefault(cat, 0)));
                }
            }

            foreach (var extra in categoryCounts
                         .Where(kv => !emitted.Contains(kv.Key) && kv.Value > 0)
                         .OrderByDescending(kv => kv.Value)
                         .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                orderedCategories.Add(new CategoryCountDto(extra.Key, extra.Value));
            }

            var topRepos = repoCounts
                .OrderByDescending(kv => kv.Value)
                .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
                .Take(6)
                .Select(kv => new RepoCountDto(kv.Key, kv.Value))
                .ToArray();

            return (orderedCategories, topRepos);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Failed to aggregate primary namespace distribution for overview.");
            return (allowedCategories.Select(c => new CategoryCountDto(c, 0)).ToArray(), []);
        }
    }
}

// --- 2. Namespaces ---

public sealed record ListNamespacesQuery : IRequest<Result<IReadOnlyList<MemoryNamespaceInfo>>>;

public sealed class ListNamespacesHandler(
    IMemoryStore memoryStore,
    ILogger<ListNamespacesHandler> logger) : IRequestHandler<ListNamespacesQuery, Result<IReadOnlyList<MemoryNamespaceInfo>>>
{
    public async Task<Result<IReadOnlyList<MemoryNamespaceInfo>>> HandleAsync(ListNamespacesQuery request, CancellationToken ct)
    {
        try
        {
            var list = await memoryStore.ListNamespacesAsync(ct).ConfigureAwait(false);
            return Result<IReadOnlyList<MemoryNamespaceInfo>>.Success(list);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Failed to list storage namespaces.");
            return Result<IReadOnlyList<MemoryNamespaceInfo>>.Failure(
                VaultraConstants.ErrorCodes.StorageError,
                "Failed to list storage namespaces. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }
    }
}

// --- 3. Providers Summary & Mirror Sync ---

public sealed record GetProvidersSummaryQuery : IRequest<Result<ProvidersSummaryDto>>;

public sealed class GetProvidersSummaryHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IMemoryStore memoryStore,
    IEmbeddingProvider embeddingProvider,
    IMemoryMirror memoryMirror,
    IEnumerable<EmbeddingPresetInfo> embeddingPresets,
    IOptions<VaultraOptions> options) : IRequestHandler<GetProvidersSummaryQuery, Result<ProvidersSummaryDto>>
{
    public async Task<Result<ProvidersSummaryDto>> HandleAsync(GetProvidersSummaryQuery request, CancellationToken ct)
    {
        var opts = options.Value;
        var health = await memoryStore.CheckHealthAsync(ct).ConfigureAwait(false);

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var allowSetting = await db.AppSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == VaultraConstants.AllowRemoteDeleteSettingKey, ct)
            .ConfigureAwait(false);
        var allowRemoteDelete = string.Equals(allowSetting?.Value, "true", StringComparison.OrdinalIgnoreCase);

        var (displayName, profile) = memoryStore.ProviderId switch
        {
            VaultraConstants.StorageProviders.Sqlite => ("SQLite Hybrid (FTS5 + Vector RRF)", "zero-dep"),
            VaultraConstants.StorageProviders.Qdrant => ("Qdrant Vector Store", opts.Storage.Qdrant.GetNormalizedProfile()),
            VaultraConstants.StorageProviders.Obsidian => ("Obsidian / Markdown Vault", opts.Storage.Obsidian.Preset),
            _ => (memoryStore.ProviderId, null)
        };

        var storageSummary = new StorageProviderSummaryDto(
            ProviderId: memoryStore.ProviderId,
            DisplayName: displayName,
            Profile: profile,
            DefaultNamespace: opts.Storage.GetEffectiveDefaultNamespace(),
            Healthy: health.IsHealthy,
            Message: health.Message,
            Detail: health.Detail,
            Capabilities: memoryStore.Capabilities);

        var presetsList = embeddingPresets.ToArray();
        return Result<ProvidersSummaryDto>.Success(new ProvidersSummaryDto(
            Storage: storageSummary,
            Embedding: embeddingProvider.GetStatus(),
            Mirror: memoryMirror.GetStatus(),
            AllowedCategories: opts.Storage.GetEffectiveAllowedCategories(),
            StrictCategories: opts.Storage.IsCategoryStrict(),
            AllowRemoteDelete: allowRemoteDelete,
            AcceptedPatPrefixes: opts.Auth.GetAcceptedPatPrefixes(),
            EmbeddingPresets: presetsList,
            AppVersion: VaultraVersion.Current));
    }
}

public sealed record TriggerMirrorSyncCommand(
    string? Namespace = null,
    string? SourceIp = null) : IRequest<Result<MirrorSyncSummaryDto>>;

public sealed class TriggerMirrorSyncHandler(
    IMemoryStore memoryStore,
    IMemoryMirror memoryMirror,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster,
    IOptions<VaultraOptions> options,
    ILogger<TriggerMirrorSyncHandler> logger) : IRequestHandler<TriggerMirrorSyncCommand, Result<MirrorSyncSummaryDto>>
{
    public async Task<Result<MirrorSyncSummaryDto>> HandleAsync(TriggerMirrorSyncCommand request, CancellationToken ct)
    {
        if (!memoryMirror.IsEnabled)
        {
            return Result<MirrorSyncSummaryDto>.Failure(
                VaultraConstants.ErrorCodes.ValidationFailed,
                "Mirror projection is disabled. Enable Mirror.Obsidian in configuration before triggering sync.",
                StatusCodes.Status400BadRequest);
        }

        var targetNs = string.IsNullOrWhiteSpace(request.Namespace)
            ? options.Value.Storage.GetEffectiveDefaultNamespace()
            : request.Namespace.Trim();

        var sw = Stopwatch.StartNew();
        try
        {
            var summary = await memoryMirror.FullSyncAsync(memoryStore, targetNs, ct).ConfigureAwait(false);
            sw.Stop();

            await auditService.RecordAsync(
                "Owner Dashboard",
                VaultraConstants.AuditCategories.Mirror,
                "mirror_full_sync",
                VaultraConstants.AuditOutcomes.Success,
                sw.ElapsedMilliseconds,
                $"mirror={memoryMirror.MirrorId} ns={targetNs} synced={summary.SyncedCount} deleted={summary.DeletedCount} skipped={summary.SkippedCount}",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            sseBroadcaster.Publish(VaultraConstants.SseEvents.MirrorSynced, new
            {
                @namespace = targetNs,
                mirrorId = memoryMirror.MirrorId,
                syncedCount = summary.SyncedCount,
                deletedCount = summary.DeletedCount,
                skippedCount = summary.SkippedCount,
                durationMs = summary.DurationMs,
                syncedUtc = summary.SyncedUtc
            });

            return Result<MirrorSyncSummaryDto>.Success(summary);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            logger.LogWarning(ex, "Mirror full sync failed for namespace {Namespace}.", LogSanitizer.Sanitize(targetNs));
            await auditService.RecordAsync(
                "Owner Dashboard",
                VaultraConstants.AuditCategories.Mirror,
                "mirror_full_sync",
                VaultraConstants.AuditOutcomes.Error,
                sw.ElapsedMilliseconds,
                $"Mirror full sync failed ({ex.GetType().Name}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            return Result<MirrorSyncSummaryDto>.Failure(
                VaultraConstants.ErrorCodes.MirrorError,
                "Mirror synchronization failed. Check server logs for details.",
                StatusCodes.Status502BadGateway);
        }
    }
}

// --- 4. Setup Client Snippets ---

public sealed record GetClientSnippetsQuery : IRequest<Result<ClientSnippetsDto>>;

public sealed class GetClientSnippetsHandler(
    IOptions<VaultraOptions> options) : IRequestHandler<GetClientSnippetsQuery, Result<ClientSnippetsDto>>
{
    public Task<Result<ClientSnippetsDto>> HandleAsync(GetClientSnippetsQuery request, CancellationToken ct)
    {
        var opts = options.Value;
        var origin = opts.GetNormalizedPublicOrigin();
        var mcpUrl = opts.GetPublicMcpUrl();
        var patPlaceholder = $"{opts.Auth.GetEffectivePatPrefix()}YOUR_PAT_HERE";

        var claudeDesktopStdio = $$"""
{
  "mcpServers": {
    "vaultra-memory": {
      "command": "vaultra",
      "args": ["--stdio", "--config", "/path/to/vaultra.json"]
    }
  }
}
""";

        var cursorStdio = $$"""
{
  "mcpServers": {
    "vaultra-memory": {
      "command": "vaultra",
      "args": ["--stdio"]
    }
  }
}
""";

        var cursorHttp = $$"""
{
  "mcpServers": {
    "vaultra-memory": {
      "url": "{{mcpUrl}}",
      "headers": {
        "Authorization": "Bearer {{patPlaceholder}}"
      }
    }
  }
}
""";

        var antigravityPat = $$"""
{
  "mcpServers": {
    "vaultra_memory": {
      "serverUrl": "{{mcpUrl}}",
      "headers": {
        "Authorization": "Bearer {{patPlaceholder}}"
      }
    }
  }
}
""";

        var geminiSummary = $"""
MCP Endpoint:        {mcpUrl}
Discovery (RFC 9728): {origin}/.well-known/oauth-protected-resource
Auth Server (8414):   {origin}/.well-known/oauth-authorization-server
Authorize Endpoint:   {origin}/oauth/authorize  (PKCE S256 mandatory)
Token Endpoint:       {origin}/oauth/token      (client_secret_basic / post)
Default Scope:        {VaultraConstants.DefaultScope}
""";

        var dockerCompose = $$"""
services:
  vaultra:
    image: ghcr.io/kevinap29/vaultra:latest
    ports:
      - "127.0.0.1:8100:8100"
    environment:
      Vaultra__PublicBaseUrl: "{{origin}}"
      Vaultra__Storage__Provider: "{{opts.Storage.GetNormalizedProvider()}}"
      Vaultra__Embedding__Provider: "{{opts.Embedding.GetNormalizedProvider()}}"
    volumes:
      - ./data:/app/data
      - ./models:/app/models
""";

        return Task.FromResult(Result<ClientSnippetsDto>.Success(new ClientSnippetsDto(
            PublicOrigin: origin,
            McpUrl: mcpUrl,
            ClaudeDesktopStdio: claudeDesktopStdio,
            CursorStdio: cursorStdio,
            CursorHttp: cursorHttp,
            AntigravityPat: antigravityPat,
            GeminiWebOAuthSummary: geminiSummary,
            DockerCompose: dockerCompose)));
    }
}

// --- 5. OAuth Connector, Consent & Secret Rotation ---

public sealed record GetOAuthConnectorQuery : IRequest<Result<OAuthConnectorDto>>;

public sealed class GetOAuthConnectorHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IOptions<VaultraOptions> options) : IRequestHandler<GetOAuthConnectorQuery, Result<OAuthConnectorDto>>
{
    public async Task<Result<OAuthConnectorDto>> HandleAsync(GetOAuthConnectorQuery request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var client = await db.OAuthClients
            .AsNoTracking()
            .OrderBy(c => c.CreatedUtc)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (client is null)
        {
            return Result<OAuthConnectorDto>.Failure(
                VaultraConstants.ErrorCodes.NotFound,
                "No OAuth client configured.",
                StatusCodes.Status404NotFound);
        }

        var allowSetting = await db.AppSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.Key == VaultraConstants.AllowRemoteDeleteSettingKey, ct)
            .ConfigureAwait(false);
        var allowRemoteDelete = string.Equals(allowSetting?.Value, "true", StringComparison.OrdinalIgnoreCase);

        var pending = await db.OAuthConsentRequests
            .AsNoTracking()
            .Where(c => c.Status == "pending" && c.ExpiresUtc > now)
            .OrderByDescending(c => c.CreatedUtc)
            .Take(10)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var pendingDtos = pending.Select(c => new PendingConsentDto(
            c.Id,
            c.ClientId,
            client.ClientName,
            c.Scope,
            c.RedirectUri,
            c.CodeChallenge.Length > 24 ? c.CodeChallenge[..24] + "..." : c.CodeChallenge,
            c.CodeChallengeMethod,
            c.CreatedUtc,
            c.ExpiresUtc)).ToArray();

        var hasPrev = !string.IsNullOrWhiteSpace(client.PreviousSecretHash) &&
                      client.PreviousSecretExpiresUtc is not null &&
                      client.PreviousSecretExpiresUtc.Value > now;

        return Result<OAuthConnectorDto>.Success(new OAuthConnectorDto(
            McpUrl: options.Value.GetPublicMcpUrl(),
            PublicOrigin: options.Value.GetNormalizedPublicOrigin(),
            ClientId: client.ClientId,
            ClientName: client.ClientName,
            ClientSecretFingerprint: client.ClientSecretFingerprint,
            HasPreviousSecret: hasPrev,
            PreviousSecretExpiresUtc: hasPrev ? client.PreviousSecretExpiresUtc : null,
            AllowRemoteDelete: allowRemoteDelete,
            TokenPrefix: options.Value.Auth.GetEffectivePatPrefix(),
            AcceptedPatPrefixes: options.Value.Auth.GetAcceptedPatPrefixes(),
            PendingRequests: pendingDtos));
    }
}

public sealed record RotateOAuthSecretCommand(
    string Mode = "grace_10m",
    string? SourceIp = null) : IRequest<Result<RotateSecretResultDto>>;

public sealed class RotateOAuthSecretHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster,
    IOptions<VaultraOptions> options) : IRequestHandler<RotateOAuthSecretCommand, Result<RotateSecretResultDto>>
{
    public async Task<Result<RotateSecretResultDto>> HandleAsync(RotateOAuthSecretCommand request, CancellationToken ct)
    {
        var mode = string.Equals(request.Mode?.Trim(), "revoke_now", StringComparison.OrdinalIgnoreCase)
            ? "revoke_now"
            : "grace_10m";

        var now = DateTime.UtcNow;
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var client = await db.OAuthClients
            .OrderBy(c => c.CreatedUtc)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);

        if (client is null)
        {
            return Result<RotateSecretResultDto>.Failure(
                VaultraConstants.ErrorCodes.NotFound,
                "No OAuth client configured.",
                StatusCodes.Status404NotFound);
        }

        var newSecret = CryptoTokenHelper.GenerateToken(VaultraConstants.TokenPrefixes.ClientSecret, 24);
        var newHash = CryptoTokenHelper.Sha256Hex(newSecret);
        var newFp = CryptoTokenHelper.ComputeFingerprint(newSecret);

        if (mode == "grace_10m")
        {
            var graceMinutes = Math.Clamp(options.Value.Auth.SecretRotationGraceMinutes, 1, 60);
            client.PreviousSecretHash = client.ClientSecretHash;
            client.PreviousSecretFingerprint = client.ClientSecretFingerprint;
            client.PreviousSecretExpiresUtc = now.AddMinutes(graceMinutes);
        }
        else
        {
            client.PreviousSecretHash = null;
            client.PreviousSecretFingerprint = null;
            client.PreviousSecretExpiresUtc = null;
        }

        client.ClientSecretHash = newHash;
        client.ClientSecretFingerprint = newFp;
        client.UpdatedUtc = now;

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        await auditService.RecordAsync(
            "Owner Dashboard",
            VaultraConstants.AuditCategories.OAuth,
            "oauth_rotate_secret",
            VaultraConstants.AuditOutcomes.Success,
            4,
            $"Rotated OAuth client secret for {client.ClientId} (mode={mode}, fp={newFp}).",
            sourceIp: request.SourceIp,
            ct: ct).ConfigureAwait(false);

        sseBroadcaster.Publish(VaultraConstants.SseEvents.TokensChanged, new
        {
            action = "client_secret_rotated",
            clientId = client.ClientId,
            mode
        });

        return Result<RotateSecretResultDto>.Success(new RotateSecretResultDto(
            client.ClientId,
            newSecret,
            newFp,
            mode,
            client.PreviousSecretExpiresUtc));
    }
}

public sealed record ResolveOAuthConsentCommand(
    string RequestId,
    bool Approve,
    string? Reason = null,
    string SourceIp = "127.0.0.1") : IRequest<Result<string>>;

public sealed class ResolveOAuthConsentHandler(
    IOAuth21Service oauthService) : IRequestHandler<ResolveOAuthConsentCommand, Result<string>>
{
    public Task<Result<string>> HandleAsync(ResolveOAuthConsentCommand request, CancellationToken ct) =>
        oauthService.ResolveConsentFromDashboardAsync(
            request.RequestId,
            request.Approve,
            request.Reason,
            request.SourceIp,
            ct);
}

// --- 6. Remote Delete Setting ---

public sealed record SetRemoteDeleteSettingCommand(
    bool AllowRemoteDelete,
    string? SourceIp = null) : IRequest<Result<bool>>;

public sealed class SetRemoteDeleteSettingHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster) : IRequestHandler<SetRemoteDeleteSettingCommand, Result<bool>>
{
    public async Task<Result<bool>> HandleAsync(SetRemoteDeleteSettingCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var stringVal = request.AllowRemoteDelete ? "true" : "false";

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        var setting = await db.AppSettings
            .FirstOrDefaultAsync(s => s.Key == VaultraConstants.AllowRemoteDeleteSettingKey, ct)
            .ConfigureAwait(false);

        if (setting is null)
        {
            db.AppSettings.Add(new AppSettingEntity
            {
                Key = VaultraConstants.AllowRemoteDeleteSettingKey,
                Value = stringVal,
                UpdatedUtc = now
            });
        }
        else
        {
            setting.Value = stringVal;
            setting.UpdatedUtc = now;
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        await auditService.RecordAsync(
            "Owner Dashboard",
            VaultraConstants.AuditCategories.Admin,
            "setting_remote_delete",
            VaultraConstants.AuditOutcomes.Success,
            3,
            $"Updated allow_remote_delete={stringVal}.",
            sourceIp: request.SourceIp,
            ct: ct).ConfigureAwait(false);

        sseBroadcaster.Publish(VaultraConstants.SseEvents.SettingsChanged, new
        {
            allowRemoteDelete = request.AllowRemoteDelete
        });

        return Result<bool>.Success(request.AllowRemoteDelete);
    }
}

// --- 7. Tokens (OAuth 2.1 + Static PAT) ---

public sealed record GetTokensQuery : IRequest<Result<IReadOnlyList<TokenListItemDto>>>;

public sealed class GetTokensHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory) : IRequestHandler<GetTokensQuery, Result<IReadOnlyList<TokenListItemDto>>>
{
    public async Task<Result<IReadOnlyList<TokenListItemDto>>> HandleAsync(GetTokensQuery request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var refreshTokens = await db.OAuthRefreshTokens
            .AsNoTracking()
            .Where(r => r.RotatedUtc == null)
            .OrderByDescending(r => r.CreatedUtc)
            .Take(100)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var pats = await db.PersonalAccessTokens
            .AsNoTracking()
            .OrderByDescending(p => p.CreatedUtc)
            .Take(100)
            .ToListAsync(ct)
            .ConfigureAwait(false);

        var items = new List<TokenListItemDto>(refreshTokens.Count + pats.Count);

        foreach (var rt in refreshTokens)
        {
            var status = rt.RevokedUtc is not null ? "Revoked" : rt.ExpiresUtc <= now ? "Expired" : "Active";
            items.Add(new TokenListItemDto(
                rt.Id,
                rt.FamilyId,
                rt.ClientLabel,
                "OAuth 2.1",
                rt.Scope,
                rt.TokenFingerprint,
                rt.CreatedUtc,
                rt.ExpiresUtc,
                rt.LastUsedUtc,
                status));
        }

        foreach (var pat in pats)
        {
            var status = pat.RevokedUtc is not null
                ? "Revoked"
                : pat.ExpiresUtc is not null && pat.ExpiresUtc <= now
                    ? "Expired"
                    : "Active";

            items.Add(new TokenListItemDto(
                pat.Id,
                pat.Id,
                pat.Label,
                "Static PAT",
                pat.Scope,
                pat.TokenFingerprint,
                pat.CreatedUtc,
                pat.ExpiresUtc,
                pat.LastUsedUtc,
                status));
        }

        var ordered = items
            .OrderBy(t => t.Status != "Active")
            .ThenByDescending(t => t.CreatedUtc)
            .ToArray();

        return Result<IReadOnlyList<TokenListItemDto>>.Success(ordered);
    }
}

public sealed record CreatePatCommand(
    string Label,
    int? ExpiresInDays = 90,
    string? SourceIp = null) : IRequest<Result<CreatePatResultDto>>;

public sealed class CreatePatCommandValidator : AbstractValidator<CreatePatCommand>
{
    public CreatePatCommandValidator()
    {
        RuleFor(x => x.Label).NotEmpty().MaximumLength(100);
        RuleFor(x => x.ExpiresInDays)
            .InclusiveBetween(1, 3650)
            .When(x => x.ExpiresInDays.HasValue);
    }
}

public sealed class CreatePatHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster,
    IOptions<VaultraOptions> options) : IRequestHandler<CreatePatCommand, Result<CreatePatResultDto>>
{
    public async Task<Result<CreatePatResultDto>> HandleAsync(CreatePatCommand request, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var prefix = options.Value.Auth.GetEffectivePatPrefix();
        var rawToken = CryptoTokenHelper.GenerateToken(prefix, 32);
        var entity = new PersonalAccessTokenEntity
        {
            Id = CryptoTokenHelper.GenerateShortId("pat"),
            Label = request.Label.Trim(),
            TokenHash = CryptoTokenHelper.Sha256Hex(rawToken),
            TokenFingerprint = CryptoTokenHelper.ComputeFingerprint(rawToken),
            Scope = VaultraConstants.DefaultScope,
            CreatedUtc = now,
            ExpiresUtc = request.ExpiresInDays.HasValue ? now.AddDays(request.ExpiresInDays.Value) : null
        };

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        db.PersonalAccessTokens.Add(entity);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);

        await auditService.RecordAsync(
            "Owner Dashboard",
            VaultraConstants.AuditCategories.OAuth,
            "pat_create",
            VaultraConstants.AuditOutcomes.Success,
            4,
            $"Created Static PAT '{entity.Label}' ({entity.Id}, {entity.TokenFingerprint}).",
            sourceIp: request.SourceIp,
            ct: ct).ConfigureAwait(false);

        sseBroadcaster.Publish(VaultraConstants.SseEvents.TokensChanged, new { action = "pat_created", id = entity.Id });

        return Result<CreatePatResultDto>.Success(new CreatePatResultDto(
            entity.Id,
            entity.Label,
            rawToken,
            entity.TokenFingerprint,
            entity.Scope,
            entity.CreatedUtc,
            entity.ExpiresUtc));
    }
}

public sealed record RevokeTokenByIdCommand(
    string TokenId,
    string? SourceIp = null) : IRequest<Result<Unit>>;

public sealed class RevokeTokenByIdHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory,
    IAuditService auditService,
    ISseEventBroadcaster sseBroadcaster) : IRequestHandler<RevokeTokenByIdCommand, Result<Unit>>
{
    public async Task<Result<Unit>> HandleAsync(RevokeTokenByIdCommand request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.TokenId))
        {
            return Result<Unit>.Failure(VaultraConstants.ErrorCodes.ValidationFailed, "Token ID is required.", StatusCodes.Status400BadRequest);
        }

        var id = request.TokenId.Trim();
        var now = DateTime.UtcNow;

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);

        var pat = await db.PersonalAccessTokens
            .FirstOrDefaultAsync(p => p.Id == id, ct)
            .ConfigureAwait(false);
        if (pat is not null)
        {
            pat.RevokedUtc ??= now;
            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            await auditService.RecordAsync(
                pat.Label,
                VaultraConstants.AuditCategories.OAuth,
                "token_revoke",
                VaultraConstants.AuditOutcomes.Revoked,
                3,
                $"Revoked Static PAT ({pat.Id}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            sseBroadcaster.Publish(VaultraConstants.SseEvents.TokensChanged, new { action = "revoked", id = pat.Id });
            return Result<Unit>.Success(Unit.Value);
        }

        var rt = await db.OAuthRefreshTokens
            .FirstOrDefaultAsync(r => r.Id == id || r.FamilyId == id, ct)
            .ConfigureAwait(false);
        if (rt is not null)
        {
            var familyId = rt.FamilyId;
            var familyRts = await db.OAuthRefreshTokens
                .Where(r => r.FamilyId == familyId && r.RevokedUtc == null)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (var item in familyRts)
            {
                item.RevokedUtc = now;
                item.RevokeReason = "admin_revoked";
            }

            var familyAts = await db.OAuthAccessTokens
                .Where(a => a.FamilyId == familyId && a.RevokedUtc == null)
                .ToListAsync(ct)
                .ConfigureAwait(false);
            foreach (var item in familyAts)
            {
                item.RevokedUtc = now;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);

            await auditService.RecordAsync(
                rt.ClientLabel,
                VaultraConstants.AuditCategories.OAuth,
                "token_revoke",
                VaultraConstants.AuditOutcomes.Revoked,
                4,
                $"Revoked OAuth 2.1 session family ({familyId}).",
                sourceIp: request.SourceIp,
                ct: ct).ConfigureAwait(false);

            sseBroadcaster.Publish(VaultraConstants.SseEvents.TokensChanged, new { action = "revoked", familyId });
            return Result<Unit>.Success(Unit.Value);
        }

        return Result<Unit>.Failure(VaultraConstants.ErrorCodes.NotFound, $"Token '{id}' was not found.", StatusCodes.Status404NotFound);
    }
}

// --- 8. Audit Logs ---

public sealed record GetAuditLogsQuery(
    string? Query = null,
    string? Category = null,
    int Limit = 50,
    string? Sort = null) : IRequest<Result<IReadOnlyList<AuditLogItemDto>>>;

public sealed class GetAuditLogsHandler(
    IDbContextFactory<ControlPlaneDbContext> dbContextFactory) : IRequestHandler<GetAuditLogsQuery, Result<IReadOnlyList<AuditLogItemDto>>>
{
    public async Task<Result<IReadOnlyList<AuditLogItemDto>>> HandleAsync(GetAuditLogsQuery request, CancellationToken ct)
    {
        var limit = Math.Clamp(request.Limit, 1, 200);

        await using var db = await dbContextFactory.CreateDbContextAsync(ct).ConfigureAwait(false);
        IQueryable<McpAuditLogEntity> query = db.AuditLogs.AsNoTracking();

        var cat = request.Category?.Trim();
        if (!string.IsNullOrWhiteSpace(cat) && !string.Equals(cat, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(a => a.Category == cat);
        }

        var search = request.Query?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var lowered = search.ToLower();
            query = query.Where(a =>
                a.ClientLabel.ToLower().Contains(lowered) ||
                a.Action.ToLower().Contains(lowered) ||
                a.Detail.ToLower().Contains(lowered) ||
                a.Outcome.ToLower().Contains(lowered));
        }

        var orderedQuery = (request.Sort?.Trim().ToLowerInvariant()) switch
        {
            VaultraConstants.AuditSortModes.Oldest => query
                .OrderBy(a => a.TimestampUtc)
                .ThenBy(a => a.Id),
            VaultraConstants.AuditSortModes.LatencyDesc => query
                .OrderByDescending(a => a.LatencyMs)
                .ThenByDescending(a => a.TimestampUtc),
            VaultraConstants.AuditSortModes.LatencyAsc => query
                .OrderBy(a => a.LatencyMs)
                .ThenByDescending(a => a.TimestampUtc),
            _ => query
                .OrderByDescending(a => a.TimestampUtc)
                .ThenByDescending(a => a.Id)
        };

        var items = await orderedQuery
            .Take(limit)
            .Select(a => new AuditLogItemDto(
                a.Id,
                a.TimestampUtc,
                a.ClientLabel,
                a.Category,
                a.Action,
                a.Outcome,
                a.LatencyMs,
                a.Detail))
            .ToListAsync(ct)
            .ConfigureAwait(false);

        return Result<IReadOnlyList<AuditLogItemDto>>.Success(items);
    }
}
