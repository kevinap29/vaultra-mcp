---
slug: storage-providers
group: storage-embeddings
title: "Provider Storage & Obsidian"
lead: Konfigurasi SQLite Hybrid Search, profil Qdrant standard atau legacy-qdrant-flat, Obsidian Mode A Primary Store, serta Obsidian Mode B One-Way Mirror dengan YAML frontmatter dan wikilinks.
keywords:
  - sqlite
  - fts5
  - hybrid rrf
  - qdrant
  - obsidian
  - wikilinks
  - mirror
headings:
  - id: configuration-precedence
    text: Konfigurasi & Pemisahan Provider
    level: 2
  - id: provider-comparison
    text: Matriks Perbandingan Provider Storage
    level: 2
  - id: sqlite-provider
    text: Provider SQLite Hybrid (Default — Tanpa Dependensi)
    level: 2
  - id: qdrant-provider
    text: Provider Qdrant (Standard & Legacy Compat)
    level: 2
  - id: obsidian-mode-a
    text: Obsidian Primary Store (Mode A)
    level: 2
  - id: obsidian-mode-b-mirror
    text: Obsidian One-Way Mirror (Mode B)
    level: 2
  - id: markdown-frontmatter-wikilinks
    text: Format Markdown, YAML Frontmatter & Wikilinks
    level: 2
---

## Konfigurasi & Pemisahan Provider {#configuration-precedence}

Vaultra MCP memisahkan **penyimpanan utama (`IMemoryStore`)**, **proyeksi satu arah opsional (`IMemoryMirror`)**, dan **mesin vektor (`IEmbeddingProvider`)**. Kamu dapat mengganti backend storage kapan saja tanpa mengubah klien MCP, kredensial OAuth, atau log audit (karena control plane tersimpan terpisah di `data/vaultra-control.db`).

Konfigurasi dimuat mengikuti urutan standar .NET (sumber berikutnya menimpa sumber sebelumnya):

1. `appsettings.json` (jika tersedia)
2. `vaultra.json` di direktori kerja aktif, atau file eksplisit via `--config <path>`
3. Variabel lingkungan menggunakan pemisah garis bawah ganda (contoh: `Vaultra__Storage__Provider=obsidian`)

Kategori memori default adalah `blueprint`, `decision`, `pattern`, `note`, dan `reference`. Setel `Vaultra.Storage.StrictCategories` ke `true` bila kamu ingin menolak kategori di luar daftar (aktif otomatis pada profil `legacy-qdrant-flat`).

## Matriks Perbandingan Provider Storage {#provider-comparison}

| Fitur / Kapabilitas | `sqlite` (Default) | `qdrant` (`standard`) | `qdrant` (`legacy-qdrant-flat`) | `obsidian` (Mode A) | `obsidian` Mirror (Mode B) |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Peran** | Primer `IMemoryStore` | Primer `IMemoryStore` | Primer `IMemoryStore` | Primer `IMemoryStore` | Sekunder `IMemoryMirror` |
| **Layanan Eksternal** | Tidak ada | Qdrant REST | Qdrant REST | Tidak ada (Vault Lokal + Sidecar) | Mendampingi SQLite atau Qdrant |
| **Vector Cosine Search** | Ya (float32 BLOB) | Ya | Ya (unnamed 384d) | Ya (cache sidecar) | N/A (baca di Obsidian) |
| **Full-Text Search (FTS5)** | Ya (BM25) | Tidak | Tidak | Ya (FTS5 sidecar) | Pencarian bawaan Obsidian |
| **Hybrid RRF Search** | Ya | Tidak (semantik) | Tidak (semantik) | Ya | N/A |
| **Fallback Embedding `none`** | Ya (FTS5) | Tidak (wajib vektor) | Tidak (wajib vektor) | Ya (FTS5) | N/A |
| **Multi-Namespace** | Ya | Ya | Primer tulis / sekunder `browse_only` | Ya (subfolder) | Proyeksi per namespace |
| **Sumber Markdown & Link** | Tabel `memory_links` | Payload `links` | Payload flat | `.md` asli + `[[wikilinks]]` | `.md` satu arah + `[[wikilinks]]` |

## Provider SQLite Hybrid (Default — Tanpa Dependensi) {#sqlite-provider}

Provider **`sqlite`** diinisialisasi lewat migrasi SQL DB-First `db/migrations/002_init_sqlite_store.sql` dalam **mode WAL**. Tanpa membutuhkan container eksternal, backend ini menggabungkan:

- **FTS5 BM25** untuk pencarian teks penuh pada isi dokumen, tag, dan `topic_key`.
- **Cosine similarity vektor float32 BLOB** saat provider embedding aktif.
- **Hybrid Reciprocal Rank Fusion (RRF)** yang menyatukan peringkat vektor dan lexical dengan bobot yang dapat diatur (`HybridVectorWeight = 0.65`, `HybridLexicalWeight = 0.35`).
- **Tabel `memory_links`** untuk menyimpan relasi graf antar catatan dan topik.

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "sqlite",
      "DefaultNamespace": "default",
      "AllowedCategories": ["blueprint", "decision", "pattern", "note", "reference"],
      "StrictCategories": false,
      "Sqlite": {
        "DbPath": "data/vaultra-store.db",
        "HybridVectorWeight": 0.65,
        "HybridLexicalWeight": 0.35
      }
    }
  }
}
```

Variabel lingkungan yang setara:

```ini
Vaultra__Storage__Provider=sqlite
Vaultra__Storage__DefaultNamespace=default
Vaultra__Storage__Sqlite__DbPath=data/vaultra-store.db
Vaultra__Storage__Sqlite__HybridVectorWeight=0.65
Vaultra__Storage__Sqlite__HybridLexicalWeight=0.35
```

## Provider Qdrant (Standard & Legacy Compat) {#qdrant-provider}

Provider **`qdrant`** berkomunikasi dengan Qdrant melalui REST API menggunakan `HttpClient` pooled (`AllowAutoRedirect = false`) dengan dua pilihan profil:

- **`standard`:** Memakai `PrimaryCollection` (default `vaultra_memory`), dimensi vektor fleksibel (`VectorDimensions`: 384, 768, 1536, dll.), `VectorDistance` (`Cosine`, `Dot`, `Euclid`), kategori kustom, serta payload `links`.
- **`legacy-qdrant-flat`:** 100% kompatibel dengan collection `agent_hub_memory` lama (vektor unnamed 384d Cosine, payload datar, kategori ketat `blueprint`/`decision`/`pattern`, deduplikasi RFC 4122 UUIDv5, dan proteksi otomatis `browse_only` untuk collection sekunder).

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "qdrant",
      "Qdrant": {
        "Url": "http://127.0.0.1:6333",
        "ApiKey": "<QDRANT_API_KEY_KAMU>",
        "PrimaryCollection": "vaultra_memory",
        "Profile": "standard",
        "VectorDimensions": 384,
        "VectorDistance": "Cosine",
        "TimeoutSeconds": 30
      }
    }
  }
}
```

> **Catatan:** Qdrant adalah vector store murni (`SupportsFullTextSearch = false`). Selalu pasangkan `qdrant` dengan provider embedding aktif (`onnx`, `ollama`, `openai`, atau `gemini`) — menyetel `none` akan mengembalikan `EMBEDDING_UNAVAILABLE`.

## Obsidian Primary Store (Mode A) {#obsidian-mode-a}

Pada **Mode A**, Obsidian Vault kamu (atau folder Markdown biasa) menjadi **Single Source of Truth**. Setiap memori disimpan langsung sebagai file `.md` yang bisa diedit manusia lengkap dengan YAML frontmatter dan `[[wikilinks]]`.

Agar pencarian tetap kilat tanpa memindai disk setiap kali query, Vaultra mengelola indeks sidecar SQLite inkremental (`db/migrations/003_init_obsidian_sidecar.sql`) berisi hash SHA-256, indeks FTS5, dan cache embedding float32.

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "obsidian",
      "DefaultNamespace": "default",
      "Obsidian": {
        "VaultPath": "/path/ke/VaultObsidianKamu",
        "MemorySubfolder": "Vaultra",
        "SidecarIndexPath": "data/obsidian-sidecar.db",
        "WatchFileChanges": true,
        "Preset": "obsidian",
        "IncludeWikilinks": true
      }
    }
  }
}
```

Perilaku utama pada Mode A:

- **Deteksi Perubahan Otomatis:** Suntingan langsung di aplikasi Obsidian terdeteksi oleh `FileSystemWatcher` (dan pengecekan diff SHA-256 saat query) sehingga hanya file yang berubah yang diindeks dan di-embed ulang.
- **Pelindung Filesystem (`VaultPathGuard`):** Setiap pembacaan dan penulisan memvalidasi root kanonis, memblokir traversal `..`, path UNC/absolut, folder tersembunyi berawalan titik (`.obsidian/`, `.git/`), symlink/junction/reparse point, serta file berukuran lebih dari **2 MiB**.
- **Penulisan Atomik:** Pembaruan ditulis ke file sementara terlebih dahulu sebelum menggantikan file `.md` tujuan secara atomik.

## Obsidian One-Way Mirror (Mode B) {#obsidian-mode-b-mirror}

Ingin performa dan skala **SQLite** atau **Qdrant** sebagai storage utama sekaligus tetap bisa menelusuri catatan di Obsidian Graph View atau mencadangkannya lewat Git/Syncthing? Aktifkan **Mode B (`Vaultra.Mirror.Obsidian`)**.

Mode B memproyeksikan setiap `memory_store`, `memory_forget`, `memory_forget_batch`, dan perubahan di Dasbor **satu arah** dari storage utama ke file Markdown — bebas konflik *two-way sync*.

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "sqlite"
    },
    "Mirror": {
      "Obsidian": {
        "Enabled": true,
        "TargetPath": "/path/ke/VaultObsidianKamu/VaultraMirror",
        "Preset": "obsidian",
        "IncludeWikilinks": true,
        "DeleteRemovedFiles": true
      }
    }
  }
}
```

Jalankan rekonsiliasi penuh kapan saja dari **Dasbor → Providers & Setup → Sync Now** atau lewat CLI:

```bash
vaultra mirror-sync --namespace default --config vaultra.json
```

> **Keamanan:** Mode B menerapkan proteksi frontmatter terkelola secara ketat (`id:` disertai `stored_by:` atau `stored_at:`). Saat `DeleteRemovedFiles` bernilai `true`, Vaultra hanya menghapus catatan yang dibuatnya sendiri — catatan Zettelkasten, Templater, atau file `.md` pribadimu di folder yang sama tidak pernah disentuh atau dihapus.

## Format Markdown, YAML Frontmatter & Wikilinks {#markdown-frontmatter-wikilinks}

Baik Mode A maupun Mode B berbagi `MarkdownMemoryCodec` yang sama untuk format deterministik serta penamaan file aman lintas OS (`{category}--{slug-topic-atau-repo}--{id12}.md`, menghindari nama terlarang Windows seperti `CON` atau `NUL`).

Setel `Preset` ke `"obsidian"` untuk menambahkan blok footer `[[wikilinks]]` terkelola bagi Obsidian Graph View, atau `"plain-markdown"` bila hanya ingin YAML frontmatter dan isi teks saja.

Contoh file catatan yang dihasilkan:

```text
---
id: 6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20
namespace: default
category: decision
repo_name: vaultra
subdir: .
topic_key: storage-wal-mode
stored_at: 1766678400
stored_by: pat
tags:
  - sqlite
  - persistence
links:
  - architecture-overview
  - hybrid-rrf-ranking
---

Seluruh database SQLite control-plane dan store berjalan dalam mode WAL dengan busy_timeout=5000ms serta migrasi SQL DB-First ketat.

<!-- vaultra:links:start -->
## Links
- [[architecture-overview]]
- [[hybrid-rrf-ranking]]
<!-- vaultra:links:end -->
```

Saat Mode A mem-parsing catatan Markdown yang disunting manusia, `MarkdownMemoryCodec` mengekstrak entri `links:` dari YAML sekaligus `[[Catatan Tujuan|Alias]]` di dalam tubuh teks sambil membersihkan blok komentar link terkelola agar tidak terjadi duplikasi.
