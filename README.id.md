<p align="center">
  <img src="frontend/static/favicon.svg" alt="Vaultra MCP — Logo Constellation V" width="72" height="72" />
</p>

<h1 align="center">Vaultra MCP</h1>

<p align="center">
  <strong>Vault Memori Pluggable &amp; Local-First untuk AI Agent.</strong><br/>
  SQLite Hybrid Search Tanpa Dependensi · Qdrant · Obsidian Markdown Vault · Dual <code>--stdio</code> &amp; Streamable HTTP · OAuth 2.1 + Operator Dashboard
</p>

<p align="center">
  <a href="README.md">English</a> · <strong>Bahasa Indonesia</strong> · <a href="https://kevinap29.github.io/vaultra/">Website Dokumentasi</a> · <a href="https://kevinap29.github.io/vaultra/changelog/">Changelog</a> · <a href="https://kevinap29.github.io/vaultra/demo/">Demo Interaktif</a>
</p>

<p align="center">
  <a href="LICENSE"><img alt="License: Apache-2.0" src="https://img.shields.io/badge/license-Apache--2.0-6366f1.svg" /></a>
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10.0-6366f1.svg" />
  <img alt="MCP 1.4.2" src="https://img.shields.io/badge/MCP-Streamable%20HTTP%20%2B%20stdio-f59e0b.svg" />
  <img alt="SvelteKit 3 / Svelte 5" src="https://img.shields.io/badge/Dashboard-SvelteKit%203%20%2F%20Svelte%205-818cf8.svg" />
  <a href="https://kevinap29.github.io/vaultra/demo/"><img alt="Live Demo" src="https://img.shields.io/badge/Live%20Demo-Try%20Interactive%20UI-10b981.svg" /></a>
  <a href="https://glama.ai/mcp/servers/kevinap29/vaultra"><img alt="Glama MCP Server" src="https://glama.ai/mcp/servers/kevinap29/vaultra/badges/score.svg" /></a>
  <a href="https://github.com/sponsors/kevinap29"><img alt="GitHub Sponsors" src="https://img.shields.io/badge/Sponsor-GitHub%20Sponsors-ea4aaa?logo=githubsponsors&logoColor=white" /></a>
</p>

<p align="center">
  <a href="https://kevinap29.github.io/vaultra/demo/">
    <img src="website/static/og-image.png" alt="Vaultra MCP — Vault Memori Lokal Pluggable & Dasbor Operator" width="760" />
  </a>
</p>

---

## Kenapa Vaultra MCP?

Mayoritas server memori AI agent mengunci kamu ke satu vector database saja, butuh infrastruktur cloud berat, atau memaksa memilih antara **catatan yang enak dibaca manusia** vs **pencarian semantik cepat untuk agent**.

**Vaultra MCP** membebaskan kamu memilih backend storage, engine embedding, dan mode transport lewat konfigurasi sederhana — sambil tetap menyertakan **OAuth 2.1 + PKCE (`S256`)**, **SecretGuard**, **Hybrid RRF Search**, dan **Operator Dashboard** real-time dalam satu binary hemat RAM (cocok untuk laptop lokal maupun VPS 2 GB RAM).

### Fitur Utama
- **Storage Pluggable (`IMemoryStore`):**
  - **`sqlite`** *(Default — Tanpa Dependensi Eksternal)*: SQLite WAL bawaan + FTS5 BM25 + float32 cosine vector + Hybrid RRF + `memory_links`. Langsung jalan tanpa Docker/Qdrant.
  - **`qdrant`**: Backend Qdrant REST untuk skala produksi — mendukung mode `standard` dan profil kompatibilitas **`legacy-qdrant-flat`** (`agent_hub_memory` 384d Cosine unnamed + RFC 4122 UUIDv5 + `browse_only` otomatis untuk collection sekunder).
  - **`obsidian`** *(Mode A — Primary Store)*: File `.md` dengan YAML frontmatter & `[[wikilinks]]` sebagai *Single Source of Truth*, dibantu sidecar index SQLite (SHA-256 + FTS5 + vector cache) dan file watcher.
- **One-Way Mirror Opsional (`IMemoryMirror`):**
  - **`obsidian`** *(Mode B — Proyeksi Satu Arah)*: Tetap pakai **Qdrant** atau **SQLite** sebagai storage utama sambil otomatis mengekspor memori ke file `.md` + `[[wikilinks]]` untuk Obsidian Graph View / Git / Syncthing — bebas konflik *two-way sync*.
- **Embedding Pluggable (`IEmbeddingProvider` dengan `Document` / `Query` purpose):**
  - **`none`** *(Default — Langsung Jalan)*: Pencarian lexical FTS5/BM25 murni tanpa model dan tanpa API key.
  - **`onnx`**: Lokal & offline (`BAAI/bge-small-en-v1.5` INT8, CLS pooling + L2 norm, `EnableCpuMemArena=false`, `EnableMemoryPattern=false`, Linux `malloc_trim(0)`).
  - **`ollama`**: Ollama lokal via `/api/embed` (mis. `nomic-embed-text`).
  - **`openai`**: Endpoint OpenAI-compatible apa pun (OpenAI, OpenRouter, LM Studio, vLLM, LiteLLM, Jina, Together).
  - **`gemini`**: Google Gemini API (`embedContent` dengan `RETRIEVAL_DOCUMENT` / `RETRIEVAL_QUERY` dan header `x-goog-api-key`).
- **Dual Transport MCP:**
  - **Lokal `--stdio`:** Langsung pakai di Claude Desktop, Cursor, Windsurf, atau Antigravity tanpa setup OAuth (seluruh log dialirkan ketat ke `stderr`).
  - **Remote Streamable HTTP (`/mcp`) + Operator Dashboard:** OAuth 2.1 + PKCE (`S256`), Dual RFC 9728 + RFC 8414, Static Bearer PAT (`vlt_live_*` + opt-in prefix lama `cmm_live_*`), live SSE, Audit Terminal, dan Generator Snippet Klien 1-Klik.
- **Keamanan Berlapis:**
  - **SecretGuard** memblokir API key, private key, bearer token, dan token internal pada konten maupun metadata (`tags`, `topic_key`, `links`) sebelum proses embed/simpan.
  - **`memory_forget` & `memory_forget_batch` 4-Lapis:** Master switch `allow_remote_delete` (default `OFF`), validasi ID, proteksi `browse_only`, cek eksistensi, dan konfirmasi 2-tahap (`confirm = true`).
  - Dynamic SHA-256 CSP, cookie `SameSite=Strict`, proteksi CSRF `IsSameOriginRequest`, anti-spoofing IP `DirectPeerLoopbackMiddleware`, hashing token SHA-256, dan zero kebocoran `ex.Message`.

---

## Mulai Cepat (Quick Start)

> Untuk panduan lengkap langkah demi langkah (Binary Windows/macOS/Linux, Docker, Build dari Source, VPS Ubuntu `systemd`, dan koneksi ke Claude Desktop / Cursor / Antigravity / Gemini Web / Obsidian), baca **[Panduan Instalasi Lengkap](docs/INSTALLATION.id.md)**.

### 1. Instalasi 1-Baris & Jalan Lokal Tanpa Dependensi (CLI + Dashboard)

**Windows (PowerShell):**

```powershell
irm https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.ps1 | iex
```

**macOS / Linux:**

```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
```

*(Kedua installer memverifikasi checksum `SHA256SUMS.txt` secara fail-closed dan memasang binary `vaultra` beserta `db/migrations/*.sql`. Untuk pembaruan versi berikutnya, jalankan `vaultra update`.)*

```bash
# 1. Buat file konfigurasi awal vaultra.json (default: sqlite + none/FTS5)
vaultra init --provider sqlite --embedding none

# 2. Buat hash passphrase secara interaktif (aman dari shell history)
vaultra hash-passphrase
# Atau pipe via stdin untuk otomasi:
# printf '%s' "$PASSPHRASE" | vaultra hash-passphrase --stdin

# 3. Cek kesehatan konfigurasi & storage
vaultra doctor

# 4. Jalankan server HTTP + Dashboard (http://127.0.0.1:8100/dashboard)
vaultra
```

Mau aktifkan pencarian semantik offline dengan ONNX lokal?

```bash
vaultra init --provider sqlite --embedding onnx --force
vaultra download-model --preset bge-small-en-v1.5
```

### 2. Mode Lokal `--stdio` (Claude Desktop / Cursor / Antigravity)

```json
{
  "mcpServers": {
    "vaultra": {
      "command": "vaultra",
      "args": ["--stdio", "--config", "/path/to/vaultra.json"]
    }
  }
}
```

### 3. Docker Compose (Profil `sqlite` · `qdrant` · `ollama`)

```bash
cp deploy/env.example deploy/.env
# Isi Vaultra__Auth__OwnerPassphraseHash di deploy/.env

# Profil default SQLite (tanpa DB eksternal):
docker compose -f deploy/docker-compose.yml up -d

# Dengan Qdrant:
docker compose -f deploy/docker-compose.yml --profile qdrant up -d

# Dengan Ollama lokal:
docker compose -f deploy/docker-compose.yml --profile ollama up -d
```

> **Catatan Soal Tag Docker `:latest` vs Pin Versi:**
> - Di `deploy/docker-compose.yml`, profil opsional `ollama` memakai `ollama/ollama:latest` supaya developer lokal otomatis mendapat dukungan model embedding terbaru, dan snippet starter di Dashboard menampilkan `ghcr.io/kevinap29/vaultra:latest` agar mudah dicoba.
> - Untuk **lingkungan produksi**, selalu pin tag versi eksplisit (contoh: `ghcr.io/kevinap29/vaultra:1.0.2`, `qdrant/qdrant:v1.21.0`, atau versi spesifik `ollama/ollama:<versi>` / `@sha256:...`) supaya deploy tetap deterministik dan reproducible.

---

## MCP Tools (9 Tools · JSON Schema 2020-12 + `outputSchema`) & Referensi CLI

Seluruh 9 tool menyertakan anotasi MCP (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`), constraint input JSON Schema 2020-12, `outputSchema` bertipe, serta respons ganda `StructuredContent` + teks JSON.

| Tool MCP | Fungsi |
| :--- | :--- |
| **`memory_search`** | Pencarian Hybrid RRF, semantik, atau FTS5 dengan filter `category`, `repo_name`, `include_global`, `namespace`, `search_mode`, `limit`, `min_score`. |
| **`memory_store`** | Simpan / deduplikasi memori deterministik (RFC 4122 UUIDv5) dengan **SecretGuard**, proteksi `browse_only` & trigger mirror otomatis. |
| **`memory_list`** | Enumerasi & paginasi memori (`limit`, cursor `offset`, `sort: newest\|oldest\|repo_asc`, filter `namespace`/`category`/`repo_name`/`query`) tanpa perlu query semantik. |
| **`memory_get`** | Ambil 1 record memori penuh secara eksak berdasarkan `point_id` (`subdir`, `tags`, `links`, `topic_key`, `source_path`). |
| **`memory_forget`** | Penghapusan satuan terjaga 4-lapis (`allow_remote_delete = true` + preview `confirm = false` → hapus `confirm = true`). |
| **`memory_forget_batch`** | Penghapusan massal terjaga 4-lapis untuk `1..50` `point_ids` (preview `confirmation_required` → hapus `deleted` + sinkron mirror Obsidian tanpa menyentuh catatan manusia). |
| **`memory_namespaces`** | Read-only discovery untuk mendaftar seluruh namespace/koleksi (`mode`, `writable`, `count`, vector metadata) atau inspeksi 1 `namespace`. |
| **`memory_namespace_create`** | Membuat/ensure namespace baru secara idempoten (`created` \| `exists`) dengan validasi nama, **SecretGuard**, dan proteksi `browse_only`. |
| **`memory_status`** | Read-only discovery: melaporkan `version`, storage, embedding, mode pencarian, namespace default, kategori, mirror, `delete_enabled`, dan kapabilitas aktif. |

```text
vaultra [--config <path>]                      Jalankan HTTP + Operator Dashboard + /mcp
vaultra --stdio [--config <path>]              Jalankan server MCP lokal via stdio (log ke stderr)
vaultra init [options]                         Generate vaultra.json (--provider, --embedding, --output, --force)
vaultra hash-passphrase [--stdin]              Generate PBKDF2-SHA256 OwnerPassphraseHash (prompt interaktif / stdin)
vaultra doctor [--config <path>]               Diagnostik control plane, storage, embedding, mirror & RAM
vaultra download-model [options]               Unduh & verifikasi SHA-256 model ONNX (--preset, --dir, --force)
vaultra mirror-sync [--namespace <ns>]         Sinkronisasi penuh satu arah ke Obsidian/Markdown mirror
vaultra update [options]                       Perbarui CLI vaultra ke rilis terbaru dengan verifikasi SHA-256
```

---

## Dokumentasi & Direktori
- [Listing Glama MCP Server](https://glama.ai/mcp/servers/kevinap29/vaultra) — jelajahi MCP tools Vaultra, cek skor kualitasnya, atau uji langsung secara online dengan [Glama MCP Inspector](https://glama.ai/mcp/inspector)
- [Website Dokumentasi & Demo Interaktif](https://kevinap29.github.io/vaultra/)
- [Changelog](CHANGELOG.md) ([Web Changelog](https://kevinap29.github.io/vaultra/changelog/))
- [Panduan Instalasi Lengkap (ID)](docs/INSTALLATION.id.md) · [Installation Guide (EN)](docs/INSTALLATION.md)
- [README English](README.md)
- [Konfigurasi Provider & Plugin (EN)](docs/PROVIDERS.md)
- [Panduan Migrasi dari Central Memory MCP (EN)](docs/MIGRATION-FROM-CENTRAL-MEMORY.md)
- [Kebijakan Keamanan (`SECURITY.md`)](SECURITY.md)
- [Panduan Kontribusi (EN)](CONTRIBUTING.md)
- [Panduan Repositori (`AGENTS.md`)](AGENTS.md)

## Dukung & Sponsor

**Vaultra MCP** 100% gratis dan open-source di bawah [Lisensi Apache 2.0](LICENSE). Dukungan sponsor kamu langsung mendanai:
- **Target Hardware Dev:** Upgrade ke laptop development baru untuk membangun, mengompilasi, dan menguji lintas platform berbagai tool MCP & AI agent open-source (**Vaultra**, **Haspra**, dan proyek berikutnya).
- **Signing & Distribusi Biner:** Windows Code Signing & Apple Developer Notarization agar biner lokal dapat dijalankan tanpa peringatan OS.
- **Provider Komunitas Baru:** Mempercepat pengembangan plugin `pgvector`, `Chroma`, `Voyage AI`, dan `Cohere`.

| Kanal | Cocok Untuk | Tautan |
| :--- | :--- | :--- |
| **GitHub Sponsors** | Bulanan atau sekali bayar (mendukung invoice korporat GitHub) | [github.com/sponsors/kevinap29](https://github.com/sponsors/kevinap29) |
| **Ko-fi** | Dukungan global sekali bayar (PayPal / Kartu) | [ko-fi.com/kevinap29](https://ko-fi.com/kevinap29) |
| **Trakteer** | Dukungan lokal Indonesia (QRIS / GoPay / OVO / DANA) | [trakteer.id/kevinap29](https://trakteer.id/kevinap29) |

> **Butuh plugin `IMemoryStore` kustom atau dukungan deployment tim?** Hubungi melalui [GitHub Discussions](https://github.com/kevinap29/vaultra/discussions) atau [mainapidev.web.id](https://mainapidev.web.id).

## Lisensi

Dirilis di bawah [Lisensi Apache 2.0](LICENSE). Lihat [NOTICE](NOTICE) untuk detail atribusi.
