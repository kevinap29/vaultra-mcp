---
slug: migration-plugins
group: clients-migration
title: "Migration & Custom Plugins"
lead: Migrate seamlessly from central-memory-mcp (agent_hub_memory) with zero re-embedding and zero broken tokens, or build custom storage, embedding, and mirror plugins using VaultraMcp.Abstractions.
keywords:
  - migration
  - central-memory-mcp
  - agent_hub_memory
  - legacy-qdrant-flat
  - plugins
  - abstractions
  - IMemoryStore
  - IEmbeddingProvider
  - IMemoryMirror
headings:
  - id: migrating-from-central-memory-mcp
    text: Migrating from central-memory-mcp
    level: 2
  - id: what-remains-compatible
    text: 100% Wire & Vector Space Parity
    level: 3
  - id: migration-env-template
    text: Step-by-Step Migration Configuration
    level: 3
  - id: post-cutover-verification
    text: Pre-Cutover & Post-Cutover Verification
    level: 3
  - id: building-custom-plugins
    text: Building Custom Plugins with VaultraMcp.Abstractions
    level: 2
  - id: imemorystore-contract
    text: Implementing IMemoryStore
    level: 3
  - id: iembeddingprovider-contract
    text: Implementing IEmbeddingProvider
    level: 3
  - id: imemorymirror-contract
    text: Implementing IMemoryMirror
    level: 3
  - id: registering-and-testing-plugins
    text: Registering & Testing Custom Providers
    level: 2
---

## Migrating from central-memory-mcp {#migrating-from-central-memory-mcp}

Vaultra MCP ships a first-class **`legacy-qdrant-flat`** profile so existing `central-memory-mcp` deployments (`agent_hub_memory`) can upgrade in place with **zero re-embedding**, **zero point ID drift**, and **zero broken client tokens**.

### 100% Wire & Vector Space Parity {#what-remains-compatible}

1. **Vector Space Parity (`BAAI/bge-small-en-v1.5` INT8):**
   - Uses the exact same `Qdrant/bge-small-en-v1.5-onnx-q` (`model_optimized.onnx`) and `vocab.txt` pinned SHA-256 digests.
   - Matches CLS pooling (index `0`), L2 normalization, `MaxSequenceLength = 512`, empty query/document prefixes, and unnamed 384d Cosine vectors.
2. **Flat Payload & Deduplication Parity:**
   - Identical RFC 4122 UUIDv5 seed calculation (`topic_key`, `blueprint`, or content fallback).
   - Identical flat payload keys (`document`, `category`, `repo_name`, `subdir`, `git_tree_hash`, `blueprint_fingerprint`, `tags`, `topic_key`, `stored_at`, `stored_by`) plus legacy nested `metadata` read fallback.
   - Strict legacy categories (`blueprint`, `decision`, `pattern`) are enforced automatically, and secondary collections (such as `vps_memory`) remain locked to `browse_only`.
3. **Zero-Downtime PAT Prefix Transition (`cmm_live_*`):**
   - Configure `Vaultra__Auth__AcceptedPatPrefixes` with both `vlt_live_` and `cmm_live_` so existing CLI and IDE clients keep authenticating while you rotate tokens.

### Step-by-Step Migration Configuration {#migration-env-template}

Create or update your `.env` file with the `legacy-qdrant-flat` profile pointing at your existing Qdrant instance:

```ini
# Public host & reverse proxy (example: Cloudflare Tunnel)
AllowedHosts=memory.example.com;127.0.0.1;localhost
Vaultra__PublicBaseUrl=https://memory.example.com
Vaultra__ListenHost=127.0.0.1
Vaultra__ListenPort=8100
Vaultra__TrustProxyHeaders=true
Vaultra__TrustCloudflareHeaders=true

# Qdrant legacy-qdrant-flat compatibility mode
Vaultra__Storage__Provider=qdrant
Vaultra__Storage__DefaultNamespace=agent_hub_memory
Vaultra__Storage__Qdrant__Url=http://127.0.0.1:6333
Vaultra__Storage__Qdrant__ApiKey=<YOUR_QDRANT_API_KEY>
Vaultra__Storage__Qdrant__PrimaryCollection=agent_hub_memory
Vaultra__Storage__Qdrant__Profile=legacy-qdrant-flat

# Local ONNX INT8 embedding (identical 384d vector space)
Vaultra__Embedding__Provider=onnx
Vaultra__Embedding__Onnx__ModelDir=models/bge-small-en-v1.5-onnx-q

# Auth & seamless PAT prefix transition
Vaultra__Auth__OwnerPassphraseHash=<HASH_FROM_vaultra_hash-passphrase>
Vaultra__Auth__AcceptedPatPrefixes__0=vlt_live_
Vaultra__Auth__AcceptedPatPrefixes__1=cmm_live_

# Optional: project Qdrant memories one-way into Obsidian Markdown notes!
# Vaultra__Mirror__Obsidian__Enabled=true
# Vaultra__Mirror__Obsidian__TargetPath=/home/user/vault/VaultraMirror
```

### Pre-Cutover & Post-Cutover Verification {#post-cutover-verification}

Before switching traffic, download the pinned ONNX model and run `vaultra doctor`:

```bash
vaultra download-model --preset bge-small-en-v1.5 --dir models/bge-small-en-v1.5-onnx-q
vaultra doctor
```

Confirm `[PASS]` for `Control Plane SQLite`, `Storage (qdrant)` listing `agent_hub_memory`, and `Embedding (onnx/BAAI/bge-small-en-v1.5, 384d)`. After starting Vaultra:

1. Verify `curl -fsS http://127.0.0.1:8100/healthz` returns `"status": "ok"`.
2. Open `/dashboard` → **Providers & Setup** and confirm `Qdrant` shows the `Legacy Compat` badge and `ONNX` reports `Ready`.
3. Run a `memory_search` against `agent_hub_memory` and verify identical `point_id` values and cosine similarity scores.
4. Rotate or re-issue OAuth 2.1 client secrets for Gemini Web in **Auth & Connectors** (since Vaultra initializes a fresh `vaultra-control.db`).
5. *(Optional)* Run `vaultra mirror-sync --namespace agent_hub_memory` to export your entire Qdrant vault into Obsidian `.md` notes with `[[wikilinks]]`.

## Building Custom Plugins with VaultraMcp.Abstractions {#building-custom-plugins}

`src/VaultraMcp.Abstractions` has **zero ASP.NET Core or EF Core dependencies**, making it lightweight and easy to reference from community storage, embedding, or mirror providers (such as `pgvector`, Chroma, Voyage AI, or Notion).

### Implementing IMemoryStore {#imemorystore-contract}

Implement `IMemoryStore` and accurately declare your backend's capabilities via `MemoryStoreCapabilities` so `SearchMemoryHandler`, `ForgetMemoryHandler`, and the Operator Dashboard adapt automatically:

```csharp
using VaultraMcp.Abstractions;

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
```

Key records in `VaultraMcp.Abstractions`:

```csharp
public sealed record MemoryStoreCapabilities(
    bool SupportsVectorSearch,
    bool SupportsFullTextSearch,
    bool SupportsHybridSearch,
    bool SupportsMultipleNamespaces,
    bool SupportsMarkdownSource,
    bool SupportsLinks,
    bool RequiresUuidIds,
    bool LegacyQdrantFlatCompatible);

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
```

### Implementing IEmbeddingProvider {#iembeddingprovider-contract}

Implement `IEmbeddingProvider` to add custom local or HTTP embedding engines with native `EmbeddingPurpose.Document` vs `EmbeddingPurpose.Query` differentiation:

```csharp
using VaultraMcp.Abstractions;

public enum EmbeddingPurpose
{
    Document = 0,
    Query = 1
}

public interface IEmbeddingProvider
{
    string ProviderId { get; }

    EmbeddingStatusDto GetStatus();

    Task<float[]?> EmbedAsync(
        string text,
        EmbeddingPurpose purpose,
        CancellationToken ct = default);
}
```

Return `null` from `EmbedAsync` only for lexical-only providers (`none`). Always configure outbound HTTP providers with `AllowAutoRedirect = false` and `PooledConnectionLifetime = TimeSpan.FromMinutes(2)`.

### Implementing IMemoryMirror {#imemorymirror-contract}

Implement `IMemoryMirror` to project stored and deleted memories one-way into external formats or knowledge tools:

```csharp
using VaultraMcp.Abstractions;

public interface IMemoryMirror
{
    string MirrorId { get; }

    bool IsEnabled { get; }

    MirrorStatusDto GetStatus();

    Task OnStoredAsync(string namespaceName, MemoryRecord record, CancellationToken ct = default);

    Task OnDeletedAsync(string namespaceName, string id, CancellationToken ct = default);

    Task OnDeletedManyAsync(string namespaceName, IReadOnlyList<string> ids, CancellationToken ct = default);

    Task<MirrorSyncSummaryDto> FullSyncAsync(
        IMemoryStore primaryStore,
        string namespaceName,
        CancellationToken ct = default);
}
```

Mirror failures during `memory_store`, `memory_forget`, and `memory_forget_batch` are treated as non-fatal and logged cleanly to the Audit Log so primary storage durability is never compromised.

## Registering & Testing Custom Providers {#registering-and-testing-plugins}

1. Add your provider project to `VaultraMcp.slnx` and reference `src/VaultraMcp.Abstractions`.
2. Add configuration options under `src/VaultraMcp.Core/Common/VaultraOptions.cs` and provider ID constants in `VaultraConstants.cs`.
3. Wire singleton registration inside `src/VaultraMcp.Server/ServiceCollectionExtensions.cs`:

```csharp
services.AddSingleton<IMemoryStore>(sp =>
{
    var opts = sp.GetRequiredService<IOptions<VaultraOptions>>();
    var loggerFactory = sp.GetRequiredService<ILoggerFactory>();

    return opts.Value.Storage.GetNormalizedProvider() switch
    {
        "pgvector" => new PgVectorMemoryStore(opts, loggerFactory.CreateLogger<PgVectorMemoryStore>()),
        VaultraConstants.StorageProviders.Qdrant => new QdrantMemoryStore(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient(QdrantHttpClientName),
            opts,
            loggerFactory.CreateLogger<QdrantMemoryStore>()),
        VaultraConstants.StorageProviders.Obsidian => new ObsidianMemoryStore(
            opts,
            sp.GetRequiredService<IEmbeddingProvider>(),
            loggerFactory.CreateLogger<ObsidianMemoryStore>()),
        _ => new SqliteMemoryStore(opts, loggerFactory.CreateLogger<SqliteMemoryStore>())
    };
});
```

4. Add xUnit coverage in `tests/VaultraMcp.Tests/` (verifying health, upsert, search, browse, delete, and security boundaries) and confirm the full suite stays green (baseline **85/85 tests passing**):

```bash
dotnet build VaultraMcp.slnx -c Release
dotnet test VaultraMcp.slnx -c Release --no-build
```
