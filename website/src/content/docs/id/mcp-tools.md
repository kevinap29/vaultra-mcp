---
slug: mcp-tools
group: reference
title: Referensi Tool MCP
lead: Skema parameter lengkap, anotasi MCP, batasan JSON Schema 2020-12, payload outputSchema & StructuredContent, serta daftar kode error untuk seluruh 9 tool Vaultra MCP.
keywords:
  - tool mcp
  - memory_search
  - memory_store
  - memory_list
  - memory_get
  - memory_forget
  - memory_forget_batch
  - memory_namespaces
  - memory_namespace_create
  - memory_status
  - outputSchema
  - json schema
  - kode error
  - uuidv5
headings:
  - id: tools-overview
    text: Ringkasan Tool, Presisi Skema & Format Error
    level: 2
  - id: memory-search
    text: memory_search
    level: 2
  - id: search-mode-resolution
    text: Resolusi Mode Pencarian & Fallback
    level: 3
  - id: memory-store
    text: memory_store
    level: 2
  - id: deduplication-and-validation
    text: Deduplikasi UUIDv5 Deterministik & Batas Validasi
    level: 3
  - id: memory-list
    text: memory_list
    level: 2
  - id: memory-get
    text: memory_get
    level: 2
  - id: memory-forget
    text: memory_forget
    level: 2
  - id: memory-forget-batch
    text: memory_forget_batch
    level: 2
  - id: memory-namespaces
    text: memory_namespaces
    level: 2
  - id: memory-namespace-create
    text: memory_namespace_create
    level: 2
  - id: memory-status
    text: memory_status
    level: 2
  - id: error-codes-reference
    text: Daftar Kode Error Standar
    level: 2
---

## Ringkasan Tool, Presisi Skema & Format Error {#tools-overview}

Vaultra MCP menyediakan **9 tool MCP terfokus** yang konsisten pada transport `--stdio` maupun Streamable HTTP (`/mcp`), mencakup siklus hidup memori dan namespace secara lengkap:

| Tool | Peran | Anotasi | Guardrail Utama |
| :--- | :--- | :--- | :--- |
| `memory_search` | Pencarian Hybrid RRF, semantik vektor, atau lexical FTS5 | `ReadOnly`, `Idempotent` | Fallback mulus ke FTS5 bila embedding tidak tersedia |
| `memory_store` | Simpan atau upsert memori deterministik berbasis UUIDv5 | `Idempotent` | **SecretGuard** 15 aturan sebelum embed atau simpan |
| `memory_list` | Enumerasi/telusur berhalaman tanpa query semantik | `ReadOnly`, `Idempotent` | Paginasi kursor (`limit: 1..100`, `sort`, `offset`) |
| `memory_get` | Pencarian tepat satu catatan berdasarkan `point_id` | `ReadOnly`, `Idempotent` | Mengembalikan dokumen utuh, metadata, link & `source_path` |
| `memory_forget` | Penghapusan satu catatan terjaga 4 lapis | `Destructive`, `Idempotent` | `allow_remote_delete = true` + konfirmasi 2 tahap `confirm = true` |
| `memory_forget_batch` | Penghapusan massal terjaga 4 lapis (`1..50` ID) | `Destructive`, `Idempotent` | Pratinjau/konfirmasi 2 tahap + proteksi frontmatter mirror |
| `memory_namespaces` | Discovery & inspeksi namespace/collection read-only | `ReadOnly`, `Idempotent` | Kosong daftar semua; `namespace` spesifik inspeksi atau `NOT_FOUND` |
| `memory_namespace_create` | Pembuatan namespace/collection idempoten | `Idempotent` | Regex ketat + **SecretGuard** + menolak `browse_only` |
| `memory_status` | Discovery read-only untuk storage, embedding & kapabilitas | `ReadOnly`, `Idempotent` | Melaporkan stack aktif, mode cari & status `delete_enabled` |

> **Catatan:** Mulai `v1.0.2`, seluruh 9 tool mengekspos batasan input formal **JSON Schema 2020-12** (`enum`, `minimum`/`maximum`, `minLength`/`maxLength`, `minItems`/`maxItems`), anotasi perilaku MCP (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld=false`), serta **`outputSchema`** bertipe ketat. Respons sukses selalu mengisi **keduanya**: `content[0]` (`TextContentBlock` JSON untuk kompatibilitas mundur) dan **`structuredContent`** (MCP 2025-06-18+).

Ketika tool gagal (`isError: true`), respons JSON selalu memakai format tersanitasi tanpa membocorkan stack trace atau exception mentah:

```json
{
  "errorCode": "SECRET_BLOCKED",
  "message": "Secret-Guard rejected content matching sensitive credential rule 'github_token'. Remove raw keys/tokens before storing memory.",
  "validationErrors": null
}
```

## memory_search {#memory-search}

**Anotasi:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Mencari memori memakai Hybrid RRF, kemiripan vektor semantik, atau pencarian teks penuh BM25.

**Parameter:**

| Parameter | Tipe | Default | Batasan & Deskripsi |
| :--- | :--- | :--- | :--- |
| `query` | `string` *(wajib)* | — | Teks pencarian (`minLength: 1`, `maxLength: 4000`). |
| `category` | `string` | `"any"` | Filter kategori (`blueprint`, `decision`, `pattern`, `note`, `reference`, kustom, atau `"any"`; `maxLength: 64`). |
| `repo_name` | `string` | `""` | Filter nama repositori (`maxLength: 128`); string kosong mencari seluruh repositori. |
| `include_global` | `boolean` | `true` | Sertakan memori `"global"` bersama hasil `repo_name`. |
| `limit` | `integer` | `5` | Jumlah hasil maksimum (`minimum: 1`, `maximum: 20`). |
| `min_score` | `number` | `0.72` | Ambang skor kemiripan minimum (`minimum: 0.0`, `maximum: 1.0`). |
| `namespace` | `string` | `""` | Namespace/collection tujuan (`maxLength: 64`; default ke namespace utama aktif). |
| `search_mode` | `string` | `"auto"` | Enum: `auto`, `hybrid`, `semantic`, atau `lexical`. |

**Contoh Permintaan:**

```json
{
  "query": "SQLite WAL pragma dan batas memori cgroup",
  "category": "decision",
  "repo_name": "vaultra",
  "include_global": true,
  "limit": 5,
  "min_score": 0.65,
  "search_mode": "auto"
}
```

**Contoh Respons (`MemorySearchToolOutput`):**

```json
{
  "collection": "default",
  "namespace": "default",
  "provider": "sqlite",
  "search_mode": "hybrid",
  "hits": [
    {
      "point_id": "6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20",
      "score": 0.914,
      "document": "All SQLite databases run in WAL mode with busy_timeout=5000ms and strict DB-First migrations.",
      "category": "decision",
      "repo_name": "vaultra",
      "tags": ["sqlite", "persistence"],
      "topic_key": "storage-wal-mode",
      "links": ["architecture-overview"],
      "stored_at": 1766678400,
      "stored_by": "pat"
    }
  ]
}
```

### Resolusi Mode Pencarian & Fallback {#search-mode-resolution}

| Mode Diminta | Store Mendukung Hybrid + Embedding Siap | Embedding Tidak Siap / `none` (SQLite atau Obsidian) | Embedding Tidak Siap / `none` (Qdrant) |
| :--- | :--- | :--- | :--- |
| `auto` | `hybrid` (atau `semantic` di Qdrant) | Turun ke `lexical` (FTS5) | `EMBEDDING_UNAVAILABLE` |
| `hybrid` | `hybrid` | Turun ke `lexical` (FTS5) | `EMBEDDING_UNAVAILABLE` |
| `semantic` | `semantic` | `EMBEDDING_UNAVAILABLE` (ketat) | `EMBEDDING_UNAVAILABLE` |
| `lexical` | `lexical` (FTS5) | `lexical` (FTS5) | `VALIDATION_FAILED` (Qdrant tanpa FTS5) |

## memory_store {#memory-store}

**Anotasi:** `ReadOnly = false`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Menyimpan memori baru atau menimpa catatan lama secara deterministik memakai RFC 4122 UUIDv5. Menjalankan **SecretGuard** pada seluruh field sebelum embed atau tulis, lalu memicu **Obsidian One-Way Mirror** opsional dan mengirim event SSE `memory_changed`.

**Parameter:**

| Parameter | Tipe | Default | Batasan & Deskripsi |
| :--- | :--- | :--- | :--- |
| `content` | `string` *(wajib)* | — | Teks memori (`minLength: 1`, `maxLength: 32000`). Tidak boleh memuat secret mentah. |
| `category` | `string` *(wajib)* | — | Kategori (`minLength: 1`, `maxLength: 64`; divalidasi terhadap `AllowedCategories` bila `StrictCategories = true`). |
| `repo_name` | `string` | `"global"` | Nama repositori (`maxLength: 128`). |
| `subdir` | `string` | `"."` | Subdirektori relatif di dalam repo (`maxLength: 256`). |
| `tags` | `string[]` | `null` | Maksimal **50** tag (`maxItems: 50`), masing-masing `<= 64` karakter (dideduplikasi *case-insensitive*). |
| `topic_key` | `string` | `""` | Slug stabil (`maxLength: 128`) untuk deduplikasi upsert deterministik. |
| `links` | `string[]` | `null` | Maksimal **100** judul/link catatan terkait (`maxItems: 100`), masing-masing `<= 256` karakter (otomatis membersihkan `[[...]]` / alias). |
| `namespace` | `string` | `""` | Namespace tujuan (`maxLength: 64`, pola `[A-Za-z0-9._-]+`, tanpa `..`). |

**Contoh Permintaan:**

```json
{
  "content": "Always run DirectPeerLoopbackMiddleware before UseForwardedHeaders so client IP resolution cannot be spoofed.",
  "category": "pattern",
  "repo_name": "vaultra",
  "subdir": "src/VaultraMcp.Server",
  "tags": ["security", "reverse-proxy"],
  "topic_key": "direct-peer-loopback-order",
  "links": ["security-oauth", "reverse-proxy-config"]
}
```

**Contoh Respons (`MemoryStoreToolOutput`):**

```json
{
  "status": "stored",
  "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
  "collection": "default",
  "namespace": "default",
  "provider": "sqlite",
  "metadata": {
    "category": "pattern",
    "repo_name": "vaultra",
    "subdir": "src/VaultraMcp.Server",
    "tags": ["security", "reverse-proxy"],
    "topic_key": "direct-peer-loopback-order",
    "links": ["security-oauth", "reverse-proxy-config"],
    "stored_at": 1766678512,
    "stored_by": "pat"
  }
}
```

### Deduplikasi UUIDv5 Deterministik & Batas Validasi {#deduplication-and-validation}

- Memberikan `topic_key` stabil (misalnya `"auth-cookie-policy"`) memastikan pemanggilan `memory_store` berikutnya dalam `category`, `repo_name`, `subdir`, dan `namespace` yang sama menghasilkan **`point_id` yang sama** dan menimpa catatan lama dengan rapi tanpa duplikasi.
- Menulis ke namespace `browse_only` (seperti collection sekunder di bawah `legacy-qdrant-flat`) ditolak dengan kode `NAMESPACE_BROWSE_ONLY`.

## memory_list {#memory-list}

**Anotasi:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Enumerasi dan penelusuran memori tersimpan secara berhalaman tanpa membutuhkan query semantik maupun pemanggilan embedding. Cocok untuk mengaudit memori sebuah repositori, meninjau catatan kronologis, atau mengumpulkan ID sebelum pembersihan.

**Parameter:**

| Parameter | Tipe | Default | Batasan & Deskripsi |
| :--- | :--- | :--- | :--- |
| `namespace` | `string` | `""` | Namespace/collection target (`maxLength: 64`; kosong menggunakan namespace default). |
| `category` | `string` | `"any"` | Filter kategori (`maxLength: 64`, atau `"any"`). |
| `repo_name` | `string` | `""` | Filter repositori opsional (`maxLength: 128`; kosong menampilkan semua repositori). |
| `include_global` | `boolean` | `false` | Bila `repo_name` diisi, sertakan juga memori `"global"` (default `false` untuk daftar tepat satu repo). |
| `query` | `string` | `""` | Filter substring *case-insensitive* pada dokumen, kategori, repo_name, topic_key, dan tag (`maxLength: 256`). |
| `sort` | `string` | `"newest"` | Enum: `newest` (`stored_at DESC`), `oldest` (`stored_at ASC`), atau `repo_asc` (`repo_name ASC, stored_at DESC`). |
| `limit` | `integer` | `20` | Jumlah catatan maksimum per halaman (`minimum: 1`, `maximum: 100`). |
| `offset` | `string` | `""` | Kursor paginasi opaque dari `next_offset` pemanggilan `memory_list` sebelumnya (`maxLength: 64`). |

**Contoh Permintaan:**

```json
{
  "namespace": "default",
  "category": "decision",
  "repo_name": "vaultra",
  "include_global": false,
  "sort": "newest",
  "limit": 20,
  "offset": ""
}
```

**Contoh Respons (`MemoryListToolOutput`):**

```json
{
  "collection": "default",
  "namespace": "default",
  "provider": "sqlite",
  "total_returned": 1,
  "next_offset": "slice:20",
  "records": [
    {
      "point_id": "6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20",
      "document": "All SQLite databases run in WAL mode with busy_timeout=5000ms and strict DB-First migrations.",
      "category": "decision",
      "repo_name": "vaultra",
      "subdir": ".",
      "tags": ["sqlite", "persistence"],
      "topic_key": "storage-wal-mode",
      "links": ["architecture-overview"],
      "stored_at": 1766678400,
      "stored_by": "pat",
      "source_path": null
    }
  ]
}
```

## memory_get {#memory-get}

**Anotasi:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Pencarian tepat satu catatan memori secara read-only menggunakan `point_id`, mengembalikan teks dokumen utuh, metadata lengkap, `links`, dan `source_path` (terisi untuk vault Markdown Obsidian Mode A).

**Parameter:**

| Parameter | Tipe | Default | Batasan & Deskripsi |
| :--- | :--- | :--- | :--- |
| `point_id` | `string` *(wajib)* | — | ID memori target (`minLength: 1`, `maxLength: 128`; wajib UUID valid pada Qdrant). |
| `namespace` | `string` | `""` | Namespace/collection target (`maxLength: 64`; default ke namespace utama). |

**Contoh Permintaan:**

```json
{
  "point_id": "6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20",
  "namespace": "default"
}
```

**Contoh Respons (`MemoryGetToolOutput`):**

```json
{
  "collection": "default",
  "namespace": "default",
  "provider": "sqlite",
  "record": {
    "point_id": "6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20",
    "document": "All SQLite databases run in WAL mode with busy_timeout=5000ms and strict DB-First migrations.",
    "category": "decision",
    "repo_name": "vaultra",
    "subdir": ".",
    "tags": ["sqlite", "persistence"],
    "topic_key": "storage-wal-mode",
    "links": ["architecture-overview"],
    "stored_at": 1766678400,
    "stored_by": "pat",
    "source_path": null
  }
}
```

## memory_forget {#memory-forget}

**Anotasi:** `ReadOnly = false`, `Destructive = true`, `Idempotent = true`, `OpenWorld = false`

Menghapus satu catatan berdasarkan `point_id` dengan pengaman 4 lapis.

**Parameter:**

| Parameter | Tipe | Default | Batasan & Deskripsi |
| :--- | :--- | :--- | :--- |
| `point_id` | `string` *(wajib)* | — | ID memori target (`minLength: 1`, `maxLength: 128`; wajib UUID jika `RequiresUuidIds = true`). |
| `confirm` | `boolean` | `false` | `false` mengembalikan pratinjau read-only (`confirmation_required`); `true` menghapus permanen. |
| `namespace` | `string` | `""` | Namespace target (`maxLength: 64`; default ke namespace utama). |

**Tahap 1 — Pratinjau (`confirm: false`):**

```json
{
  "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
  "confirm": false
}
```

```json
{
  "status": "confirmation_required",
  "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
  "document_preview": "Always run DirectPeerLoopbackMiddleware before UseForwardedHeaders so client IP resolution cannot be spoofed.",
  "category": "pattern",
  "repo_name": "vaultra",
  "stored_at": 1766678512,
  "message": "Preview only. Re-call memory_forget with confirm=true to permanently delete this memory."
}
```

**Tahap 2 — Hapus Permanen (`confirm: true`):**

```json
{
  "status": "deleted",
  "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
  "document_preview": null,
  "category": null,
  "repo_name": null,
  "stored_at": null,
  "message": "Memory permanently deleted."
}
```

> **Peringatan:** Jika `allow_remote_delete` masih `OFF` (default) dan pemanggil bukan sesi `--stdio` yang diizinkan (`Vaultra.AllowStdioDelete = true`), baik tahap pratinjau maupun hapus langsung mengembalikan `REMOTE_DELETE_DISABLED`.

## memory_forget_batch {#memory-forget-batch}

**Anotasi:** `ReadOnly = false`, `Destructive = true`, `Idempotent = true`, `OpenWorld = false`

Menghapus massal `1..50` catatan memori secara eksplisit berdasarkan daftar `point_ids` dengan pengaman 4 lapis yang sama persis seperti `memory_forget`:

1. **Master Switch (`allow_remote_delete` / `AllowStdioDelete`):** Mengembalikan `REMOTE_DELETE_DISABLED` bila penghapusan dinonaktifkan untuk pemanggil.
2. **Validasi Namespace Tulis:** Menolak namespace `browse_only` dengan kode `NAMESPACE_BROWSE_ONLY`.
3. **Validasi, Deduplikasi & Cek Eksistensi ID:** Menduplikasi-bersih `point_ids` sesuai urutan, memvalidasi format UUID jika `RequiresUuidIds = true`, melaporkan ID tidak ditemukan di `not_found_ids`, dan mengembalikan `NOT_FOUND` jika nol ID ditemukan.
4. **Gerbang 2 Tahap Pratinjau -> Konfirmasi:** `confirm: false` mengembalikan `status: "confirmation_required"` dengan `deleted_count: 0` dan pratinjau catatan yang cocok; `confirm: true` mengeksekusi `IMemoryStore.DeleteManyAsync` dan menyinkronkan mirror Obsidian Mode B lewat `IMemoryMirror.OnDeletedManyAsync` sembari melindungi catatan manusia (hanya frontmatter terkelola dengan `id:` + `stored_by:`/`stored_at:` yang dipangkas).

**Parameter:**

| Parameter | Tipe | Default | Batasan & Deskripsi |
| :--- | :--- | :--- | :--- |
| `point_ids` | `string[]` *(wajib)* | — | Daftar eksplisit `1..50` ID memori target (`minItems: 1`, `maxItems: 50`; duplikat dideduplikasi). |
| `confirm` | `boolean` | `false` | `false` mengembalikan pratinjau read-only (`deleted_count: 0`); `true` menghapus permanen seluruh catatan cocok. |
| `namespace` | `string` | `""` | Namespace/collection target (`maxLength: 64`; default ke namespace utama). |

**Tahap 1 — Pratinjau (`confirm: false`):**

```json
{
  "point_ids": [
    "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
    "00000000-0000-0000-0000-000000000000"
  ],
  "confirm": false,
  "namespace": "default"
}
```

```json
{
  "status": "confirmation_required",
  "namespace": "default",
  "requested_count": 2,
  "matched_count": 1,
  "deleted_count": 0,
  "not_found_ids": ["00000000-0000-0000-0000-000000000000"],
  "items": [
    {
      "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
      "document_preview": "Always run DirectPeerLoopbackMiddleware before UseForwardedHeaders so client IP resolution cannot be spoofed.",
      "category": "pattern",
      "repo_name": "vaultra",
      "stored_at": 1766678512
    }
  ],
  "message": "Preview only. Re-call memory_forget_batch with confirm=true to permanently delete the matched memories."
}
```

**Tahap 2 — Hapus Batch Permanen (`confirm: true`):**

```json
{
  "status": "deleted",
  "namespace": "default",
  "requested_count": 2,
  "matched_count": 1,
  "deleted_count": 1,
  "not_found_ids": ["00000000-0000-0000-0000-000000000000"],
  "items": [
    {
      "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
      "document_preview": "Always run DirectPeerLoopbackMiddleware before UseForwardedHeaders so client IP resolution cannot be spoofed.",
      "category": "pattern",
      "repo_name": "vaultra",
      "stored_at": 1766678512
    }
  ],
  "message": "Permanently deleted 1 memory record(s)."
}
```

## memory_namespaces {#memory-namespaces}

**Anotasi:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Discovery dan inspeksi read-only untuk seluruh namespace atau collection Qdrant pada provider storage aktif. Kosongkan `namespace` untuk mendaftar semua namespace, atau isi nama `namespace` spesifik untuk menginspeksinya (`NOT_FOUND` jika belum ada).

**Parameter:**

| Parameter | Tipe | Default | Batasan & Deskripsi |
| :--- | :--- | :--- | :--- |
| `namespace` | `string` | `""` | Nama namespace opsional untuk diinspeksi (`maxLength: 64`; kosong menampilkan seluruh namespace). |

**Contoh Permintaan:**

```json
{
  "namespace": ""
}
```

**Contoh Respons (`MemoryNamespacesToolOutput`):**

```json
{
  "provider": "sqlite",
  "default_namespace": "default",
  "supports_multiple_namespaces": true,
  "total": 2,
  "namespaces": [
    {
      "name": "default",
      "mode": "full",
      "writable": true,
      "count": 42,
      "vector_size": 384,
      "vector_distance": "Cosine",
      "vector_name": null,
      "status": "green",
      "provider_id": "sqlite",
      "badge": "SQLite Hybrid"
    },
    {
      "name": "project-alpha",
      "mode": "full",
      "writable": true,
      "count": 7,
      "vector_size": 384,
      "vector_distance": "Cosine",
      "vector_name": null,
      "status": "green",
      "provider_id": "sqlite",
      "badge": "SQLite Hybrid"
    }
  ]
}
```

## memory_namespace_create {#memory-namespace-create}

**Anotasi:** `ReadOnly = false`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Membuat atau memastikan keberadaan namespace/collection bernama secara idempoten untuk mengisolasi proyek, tim, atau lingkungan.

**Validasi & Guardrail:**

- Nama harus cocok dengan `^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$` dan tidak mengandung `..` (`VALIDATION_FAILED`).
- Dipindai oleh **SecretGuard** sebelum dibuat (`SECRET_BLOCKED`).
- Menolak provider dengan `Capabilities.SupportsMultipleNamespaces = false` dengan kode `UNSUPPORTED_OPERATION`.
- Menolak target `browse_only` serta collection sekunder pada `legacy-qdrant-flat` dengan kode `NAMESPACE_BROWSE_ONLY`.

**Parameter:**

| Parameter | Tipe | Default | Batasan & Deskripsi |
| :--- | :--- | :--- | :--- |
| `namespace` | `string` *(wajib)* | — | Nama namespace/collection target (`minLength: 1`, `maxLength: 64`, `^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$`, tanpa `..`). |

**Contoh Permintaan:**

```json
{
  "namespace": "project-alpha"
}
```

**Contoh Respons (`MemoryNamespaceCreateToolOutput`):**

```json
{
  "status": "created",
  "provider": "sqlite",
  "namespace": {
    "name": "project-alpha",
    "mode": "full",
    "writable": true,
    "count": 0,
    "vector_size": null,
    "vector_distance": "Cosine",
    "vector_name": null,
    "status": "green",
    "provider_id": "sqlite",
    "badge": "SQLite Hybrid"
  }
}
```

Bila namespace sudah ada dan bersifat writable, panggilan berhasil secara idempoten dengan `"status": "exists"`.

## memory_status {#memory-status}

**Anotasi:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Tool discovery read-only tanpa parameter wajib. AI agent dapat memanggil `memory_status` di awal sesi untuk mengetahui mode pencarian, namespace default, kategori yang diizinkan, serta apakah tool penghapusan aktif untuk pemanggil saat ini (`delete_enabled`).

**Contoh Respons (`MemoryStatusToolOutput`):**

```json
{
  "version": "1.0.2",
  "provider": "sqlite",
  "embedding_provider": "onnx",
  "embedding_model": "BAAI/bge-small-en-v1.5",
  "search_modes": ["auto", "hybrid", "semantic", "lexical"],
  "default_namespace": "default",
  "allowed_categories": ["blueprint", "decision", "pattern", "note", "reference"],
  "mirror_enabled": true,
  "delete_enabled": false,
  "capabilities": {
    "supportsVectorSearch": true,
    "supportsFullTextSearch": true,
    "supportsHybridSearch": true,
    "supportsMultipleNamespaces": true,
    "supportsMarkdownSource": false,
    "supportsLinks": true,
    "requiresUuidIds": false,
    "legacyQdrantFlatCompatible": false
  }
}
```

## Daftar Kode Error Standar {#error-codes-reference}

| Kode Error | Status HTTP Umum | Arti |
| :--- | :---: | :--- |
| `VALIDATION_FAILED` | `400` | Panjang/rentang parameter tidak valid, `search_mode`/`sort` salah, nama namespace tidak valid, atau kategori ditolak |
| `SECRET_BLOCKED` | `400` | SecretGuard mendeteksi kredensial mentah atau mencapai batas waktu regex |
| `NAMESPACE_BROWSE_ONLY` | `400` | Upaya penulisan, penghapusan, atau pembuatan namespace pada target `browse_only` |
| `UNSUPPORTED_OPERATION` | `400` | Provider storage aktif tidak mendukung operasi yang diminta (mis. `memory_namespace_create` saat `SupportsMultipleNamespaces = false`) |
| `UNAUTHORIZED` | `401` | Bearer token atau cookie sesi admin hilang, kedaluwarsa, atau tidak sah |
| `REMOTE_DELETE_DISABLED` | `403` | `memory_forget` atau `memory_forget_batch` diblokir karena `allow_remote_delete` masih `OFF` (dan `AllowStdioDelete` tidak aktif) |
| `FORBIDDEN` | `403` | Permintaan mutasi lintas-origin ditolak oleh penjaga CSRF |
| `NOT_FOUND` | `404` | ID memori target, namespace, atau klien OAuth tidak ditemukan |
| `RATE_LIMITED` | `429` | Batas kegagalan login atau Bearer `/mcp` per IP terlampaui |
| `STORAGE_ERROR` | `502` | Backend penyimpanan utama mengembalikan galat |
| `MIRROR_ERROR` | `502` | Sinkronisasi penuh mirror gagal |
| `EMBEDDING_UNAVAILABLE` | `503` | Model embedding belum tersedia, `none` pada Qdrant, atau galat HTTP upstream |
