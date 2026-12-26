---
slug: migration-plugins
group: clients-migration
title: "Migrasi & Plugin Kustom"
lead: Migrasi mulus dari central-memory-mcp (agent_hub_memory) tanpa re-embedding dan tanpa token putus, atau bangun plugin storage, embedding, dan mirror kustom memakai VaultraMcp.Abstractions.
keywords:
  - migrasi
  - central-memory-mcp
  - agent_hub_memory
  - legacy-qdrant-flat
  - plugin
  - abstractions
  - IMemoryStore
  - IEmbeddingProvider
  - IMemoryMirror
headings:
  - id: migrating-from-central-memory-mcp
    text: Migrasi dari central-memory-mcp
    level: 2
  - id: what-remains-compatible
    text: Paritas 100% Format Wire & Ruang Vektor
    level: 3
  - id: migration-env-template
    text: Konfigurasi Migrasi Langkah demi Langkah
    level: 3
  - id: post-cutover-verification
    text: Verifikasi Pra-Cutover & Pasca-Cutover
    level: 3
  - id: building-custom-plugins
    text: Membangun Plugin Kustom dengan VaultraMcp.Abstractions
    level: 2
  - id: imemorystore-contract
    text: Mengimplementasikan IMemoryStore
    level: 3
  - id: iembeddingprovider-contract
    text: Mengimplementasikan IEmbeddingProvider
    level: 3
  - id: imemorymirror-contract
    text: Mengimplementasikan IMemoryMirror
    level: 3
  - id: registering-and-testing-plugins
    text: Mendaftarkan & Menguji Provider Kustom
    level: 2
---

## Migrasi dari central-memory-mcp {#migrating-from-central-memory-mcp}

Vaultra MCP menyediakan profil kompatibilitas **`legacy-qdrant-flat`** kelas satu agar instalasi `central-memory-mcp` (`agent_hub_memory`) yang sudah ada dapat ditingkatkan langsung **tanpa re-embedding**, **tanpa pergeseran point ID**, dan **tanpa memutus token klien aktif**.

### Paritas 100% Format Wire & Ruang Vektor {#what-remains-compatible}

1. **Paritas Ruang Vektor (`BAAI/bge-small-en-v1.5` INT8):**
   - Memakai file `Qdrant/bge-small-en-v1.5-onnx-q` (`model_optimized.onnx`) dan `vocab.txt` dengan digest SHA-256 yang identik.
   - Menggunakan CLS pooling (indeks `0`), normalisasi L2, `MaxSequenceLength = 512`, prefix query/dokumen kosong, serta vektor unnamed 384d Cosine yang persis sama.
2. **Paritas Payload Datar & Deduplikasi:**
   - Kalkulasi seed RFC 4122 UUIDv5 identik (`topic_key`, `blueprint`, atau fallback konten).
   - Kunci payload datar identik (`document`, `category`, `repo_name`, `subdir`, `git_tree_hash`, `blueprint_fingerprint`, `tags`, `topic_key`, `stored_at`, `stored_by`) ditambah fallback baca payload `metadata` lama.
   - Kategori ketat lama (`blueprint`, `decision`, `pattern`) aktif otomatis, dan collection sekunder (seperti `vps_memory`) otomatis terkunci sebagai `browse_only`.
3. **Transisi Prefix PAT Tanpa Downtime (`cmm_live_*`):**
   - Daftarkan `vlt_live_` dan `cmm_live_` bersama-sama di `Vaultra__Auth__AcceptedPatPrefixes` agar klien CLI dan IDE lama tetap dapat masuk selama proses rotasi token.

### Konfigurasi Migrasi Langkah demi Langkah {#migration-env-template}

Buat atau perbarui file `.env` kamu dengan profil `legacy-qdrant-flat` yang diarahkan ke instance Qdrant eksisting:

```ini
# Host publik & reverse proxy (contoh: Cloudflare Tunnel)
AllowedHosts=memory.example.com;127.0.0.1;localhost
Vaultra__PublicBaseUrl=https://memory.example.com
Vaultra__ListenHost=127.0.0.1
Vaultra__ListenPort=8100
Vaultra__TrustProxyHeaders=true
Vaultra__TrustCloudflareHeaders=true

# Mode kompatibilitas Qdrant legacy-qdrant-flat
Vaultra__Storage__Provider=qdrant
Vaultra__Storage__DefaultNamespace=agent_hub_memory
Vaultra__Storage__Qdrant__Url=http://127.0.0.1:6333
Vaultra__Storage__Qdrant__ApiKey=<QDRANT_API_KEY_KAMU>
Vaultra__Storage__Qdrant__PrimaryCollection=agent_hub_memory
Vaultra__Storage__Qdrant__Profile=legacy-qdrant-flat

# ONNX INT8 lokal (ruang vektor 384d identik)
Vaultra__Embedding__Provider=onnx
Vaultra__Embedding__Onnx__ModelDir=models/bge-small-en-v1.5-onnx-q

# Autentikasi & transisi mulus prefix PAT
Vaultra__Auth__OwnerPassphraseHash=<HASH_DARI_vaultra_hash-passphrase>
Vaultra__Auth__AcceptedPatPrefixes__0=vlt_live_
Vaultra__Auth__AcceptedPatPrefixes__1=cmm_live_

# Opsional: proyeksikan memori Qdrant satu arah ke catatan Obsidian Markdown!
# Vaultra__Mirror__Obsidian__Enabled=true
# Vaultra__Mirror__Obsidian__TargetPath=/home/user/vault/VaultraMirror
```

### Verifikasi Pra-Cutover & Pasca-Cutover {#post-cutover-verification}

Sebelum mengalihkan trafik produksi, unduh model ONNX terverifikasi dan jalankan `vaultra doctor`:

```bash
vaultra download-model --preset bge-small-en-v1.5 --dir models/bge-small-en-v1.5-onnx-q
vaultra doctor
```

Pastikan `[PASS]` tampil untuk `Control Plane SQLite`, `Storage (qdrant)` yang memuat `agent_hub_memory`, dan `Embedding (onnx/BAAI/bge-small-en-v1.5, 384d)`. Setelah Vaultra berjalan:

1. Pastikan `curl -fsS http://127.0.0.1:8100/healthz` mengembalikan `"status": "ok"`.
2. Buka `/dashboard` → **Providers & Setup** dan pastikan `Qdrant` menampilkan lencana `Legacy Compat` serta `ONNX` berstatus `Ready`.
3. Jalankan `memory_search` terhadap `agent_hub_memory` untuk memastikan `point_id` dan skor cosine identik.
4. Rotasi atau terbitkan ulang client secret OAuth 2.1 untuk Gemini Web di tab **Auth & Connectors** (karena Vaultra membuat `vaultra-control.db` baru).
5. *(Opsional)* Jalankan `vaultra mirror-sync --namespace agent_hub_memory` untuk mengekspor seluruh memori Qdrant menjadi file catatan Obsidian `.md` lengkap dengan `[[wikilinks]]`.

## Membangun Plugin Kustom dengan VaultraMcp.Abstractions {#building-custom-plugins}

Proyek `src/VaultraMcp.Abstractions` memiliki **nol dependensi ASP.NET Core maupun EF Core**, sehingga sangat ringan untuk dijadikan referensi saat membuat provider storage, embedding, atau mirror komunitas (seperti `pgvector`, Chroma, Voyage AI, atau Notion).

### Mengimplementasikan IMemoryStore {#imemorystore-contract}

Implementasikan `IMemoryStore` dan deklarasikan kemampuan backend secara akurat melalui `MemoryStoreCapabilities` agar `SearchMemoryHandler`, `ForgetMemoryHandler`, dan Dasbor Operator menyesuaikan perilakunya otomatis:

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

Tipe kontrak utama di `VaultraMcp.Abstractions`:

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

### Mengimplementasikan IEmbeddingProvider {#iembeddingprovider-contract}

Implementasikan `IEmbeddingProvider` untuk menambahkan engine embedding lokal atau HTTP dengan pembedaan native `EmbeddingPurpose.Document` dan `EmbeddingPurpose.Query`:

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

Kembalikan `null` dari `EmbedAsync` hanya untuk provider lexical-only (`none`). Untuk provider HTTP keluar, selalu konfigurasi `AllowAutoRedirect = false` dan `PooledConnectionLifetime = TimeSpan.FromMinutes(2)`.

### Mengimplementasikan IMemoryMirror {#imemorymirror-contract}

Implementasikan `IMemoryMirror` untuk memproyeksikan memori yang disimpan dan dihapus satu arah ke format atau aplikasi pengetahuan eksternal:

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

Kegagalan mirror saat `memory_store`, `memory_forget`, dan `memory_forget_batch` diperlakukan sebagai non-fatal dan dicatat bersih ke Audit Log supaya durabilitas storage utama tidak pernah terganggu.

## Mendaftarkan & Menguji Provider Kustom {#registering-and-testing-plugins}

1. Tambahkan proyek provider baru ke `VaultraMcp.slnx` dan tambahkan referensi ke `src/VaultraMcp.Abstractions`.
2. Tambahkan opsi konfigurasi di `src/VaultraMcp.Core/Common/VaultraOptions.cs` serta konstanta ID provider di `VaultraConstants.cs`.
3. Daftarkan implementasi singleton di `src/VaultraMcp.Server/ServiceCollectionExtensions.cs`:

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

4. Tambahkan pengujian xUnit di `tests/VaultraMcp.Tests/` (mencakup cek kesehatan, upsert, search, browse, delete, dan guardrail keamanan) lalu pastikan seluruh suite tetap hijau (baseline **85/85 tes lulus**):

```bash
dotnet build VaultraMcp.slnx -c Release
dotnet test VaultraMcp.slnx -c Release --no-build
```
