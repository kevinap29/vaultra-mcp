---
slug: quick-start
group: getting-started
title: Mulai Cepat
lead: Pasang Vaultra MCP dalam hitungan detik dan jalankan vault memori local-first untuk AI agent dengan SQLite Hybrid Search, ONNX lokal, atau transport stdio.
keywords:
  - vaultra
  - mulai cepat
  - instalasi
  - sqlite
  - stdio
  - onnx
headings:
  - id: what-is-vaultra
    text: Apa Itu Vaultra MCP?
    level: 2
  - id: step-1-install-vaultra
    text: Langkah 1 — Pasang CLI Vaultra
    level: 2
  - id: step-2-initialize-and-run
    text: Langkah 2 — Inisialisasi Konfigurasi & Jalankan Server
    level: 2
  - id: step-3-enable-offline-onnx
    text: Langkah 3 — Aktifkan Pencarian Semantik ONNX Offline (Opsional)
    level: 2
  - id: step-4-choose-transport
    text: Langkah 4 — Hubungkan via stdio Lokal atau Streamable HTTP
    level: 2
  - id: local-stdio-mode
    text: Mode stdio Lokal (Tanpa OAuth)
    level: 3
  - id: remote-http-dashboard
    text: Streamable HTTP & Dasbor Operator
    level: 3
  - id: step-5-verify-health
    text: Langkah 5 — Verifikasi Kesehatan & Uji Tool Pertama
    level: 2
  - id: next-steps
    text: Langkah Berikutnya
    level: 2
---

## Apa Itu Vaultra MCP? {#what-is-vaultra}

**Vaultra MCP** adalah vault memori *pluggable* dan *local-first* untuk AI agent yang dibangun dengan **.NET 10** dan SDK resmi **Model Context Protocol (MCP) 1.4.2**. Seluruh komponennya dikemas dalam satu binary hemat RAM (`vaultra`) yang ringan dijalankan di laptop developer maupun VPS Linux berkapasitas 2 GB RAM.

Alih-alih mengunci kamu pada satu vector database atau memaksa memilih antara catatan yang mudah dibaca manusia dan pencarian semantik cepat, Vaultra MCP memisahkan tiga lapisan secara bersih:

- **Storage (`IMemoryStore`):** **SQLite** tanpa dependensi eksternal (WAL + FTS5 BM25 + float32 cosine + Hybrid RRF), **Qdrant** (`standard` dan `legacy-qdrant-flat`), atau **Obsidian Markdown Vault** (Mode A Primary Store).
- **One-Way Mirror (`IMemoryMirror`):** Proyeksi satu arah opsional dari SQLite atau Qdrant ke file catatan `.md` Obsidian dengan YAML frontmatter dan `[[wikilinks]]` (Mode B).
- **Embedding (`IEmbeddingProvider`):** Pencarian lexical instan (`none`), **ONNX** INT8 offline (`BAAI/bge-small-en-v1.5`), **Ollama** lokal, endpoint **OpenAI-compatible**, atau **Google Gemini**.

## Langkah 1 — Pasang CLI Vaultra {#step-1-install-vaultra}

Kamu tidak membutuhkan `.NET SDK` atau `Node.js` untuk memakai binary prebuilt. Kedua skrip installer satu baris mengunduh rilis terbaru dari `https://github.com/kevinap29/vaultra`, memverifikasi `SHA256SUMS.txt` secara *fail-closed*, dan memasang `db/migrations/*.sql` bersama binary `vaultra`.

**Windows (PowerShell):**

```powershell
irm https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.ps1 | iex
```

Skrip ini memasang `vaultra.exe` beserta `db\migrations\*.sql` ke `%LOCALAPPDATA%\Vaultra\bin` dan menambahkannya ke User `PATH`.

**macOS / Linux:**

```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
```

Skrip ini memasang `vaultra` beserta `db/migrations/*.sql` ke `~/.local/share/vaultra/bin` dan membuat wrapper `exec` di `~/.local/bin/vaultra`.

Pastikan instalasi berhasil di terminal baru:

```bash
vaultra --version
```

```text
vaultra v1.0.2
```

> **Tips:** Lebih suka memakai container? Langsung lihat panduan profil Docker Compose di [Instalasi, Self-Update & VPS](../installation-update/).

## Langkah 2 — Inisialisasi Konfigurasi & Jalankan Server {#step-2-initialize-and-run}

Buat file konfigurasi awal `vaultra.json` dengan profil SQLite + FTS5 tanpa dependensi, buat hash passphrase Dasbor Operator, lalu cek kesehatan sistem:

```bash
# 1. Buat file konfigurasi starter vaultra.json (storage=sqlite, embedding=none)
vaultra init --provider sqlite --embedding none

# 2. Buat hash OwnerPassphrase PBKDF2-SHA256 lewat prompt bermasker
vaultra hash-passphrase

# Atau pipe lewat stdin untuk otomasi/CI (aman dari shell history):
# printf '%s' "$OWNER_PASSPHRASE" | vaultra hash-passphrase --stdin
```

Salin hash `pbkdf2-sha256$...` yang dihasilkan ke `Vaultra.Auth.OwnerPassphraseHash` di `vaultra.json` (atau ekspor melalui variabel lingkungan `Vaultra__Auth__OwnerPassphraseHash`).

> **Keamanan:** Jangan pernah mengetik passphrase mentah sebagai argumen posisi di CLI karena dapat terekam di shell history dan daftar proses OS. Selalu gunakan prompt interaktif atau `--stdin`.

Jalankan `vaultra doctor` untuk memastikan migrasi SQLite WAL, storage, embedding, dan konfigurasi autentikasi sudah siap:

```bash
vaultra doctor --config vaultra.json
```

```text
Vaultra MCP Doctor Diagnostics
------------------------------
[PASS] Control Plane SQLite: data/vaultra-control.db
[PASS] Storage (sqlite): SQLite store healthy (WAL mode).
       Namespaces (1): default(0)
[PASS] Embedding (none/none, 0d, lexical): Ready
[INFO] Mirror (none): Disabled
[INFO] Memory: 42.3 MB working set / 512 MB limit
[PASS] Owner Passphrase Hash: Configured
```

Jalankan server HTTP, endpoint Streamable HTTP `/mcp`, dan Dasbor Operator bawaan:

```bash
vaultra --config vaultra.json
```

Buka `http://127.0.0.1:8100/dashboard` di browser dan masuk menggunakan Owner Passphrase kamu.

## Langkah 3 — Aktifkan Pencarian Semantik ONNX Offline (Opsional) {#step-3-enable-offline-onnx}

Secara default, `--embedding none` langsung memberikan pencarian teks penuh SQLite FTS5 BM25 tanpa unduhan model. Untuk mengaktifkan **Hybrid Reciprocal Rank Fusion (RRF)** yang menggabungkan FTS5 dengan kemiripan vektor 384 dimensi secara offline, ubah provider ke `onnx` dan unduh model INT8 `BAAI/bge-small-en-v1.5` terverifikasi SHA-256:

```bash
vaultra init --provider sqlite --embedding onnx --force
vaultra download-model --preset bge-small-en-v1.5
vaultra doctor --config vaultra.json
```

Perintah `vaultra download-model` mengunduh `model_optimized.onnx` dan `vocab.txt` lewat HTTPS ke folder `models/bge-small-en-v1.5-onnx-q/` serta memeriksa digest SHA-256 kedua file secara ketat sebelum memindahkannya.

> **Catatan:** Pada provider storage SQLite dan Obsidian, jika mesin embedding sementara tidak tersedia, `memory_search` dalam mode `auto` atau `hybrid` otomatis turun dengan mulus ke pencarian lexical FTS5 tanpa memutus alur kerja agent.

## Langkah 4 — Hubungkan via stdio Lokal atau Streamable HTTP {#step-4-choose-transport}

Vaultra MCP mendukung dua mode transport dari binary yang sama:

| Mode | Paling Cocok Untuk | Autentikasi | Log Diagnostik |
| :--- | :--- | :--- | :--- |
| **`--stdio`** | IDE desktop lokal (Claude Desktop, Cursor, Windsurf, Codex) | Kepercayaan proses OS lokal (tanpa setup OAuth) | Ketat ke `stderr` (`stdout` bersih JSON-RPC) |
| **Streamable HTTP (`/mcp`)** | VPS remote, akses lintas perangkat, Gemini Web | OAuth 2.1 + PKCE (`S256`) atau Static Bearer PAT (`vlt_live_*`) | Terstruktur ke stdout / `journald` |

### Mode stdio Lokal (Tanpa OAuth) {#local-stdio-mode}

Tambahkan blok berikut ke konfigurasi klien MCP kamu (misalnya `claude_desktop_config.json` atau `.cursor/mcp.json`):

```json
{
  "mcpServers": {
    "vaultra": {
      "command": "vaultra",
      "args": ["--stdio", "--config", "/path/absolut/ke/vaultra.json"]
    }
  }
}
```

### Streamable HTTP & Dasbor Operator {#remote-http-dashboard}

Saat menjalankan `vaultra --config vaultra.json`, server secara default mendengarkan di `http://127.0.0.1:8100` dan menyediakan:

- `/dashboard` — Konsol Operator SvelteKit tertanam
- `/mcp` — Endpoint MCP Streamable HTTP stateless
- `/healthz` — Endpoint status kesehatan JSON anonim
- `/.well-known/oauth-protected-resource` dan `/.well-known/oauth-authorization-server` — Metadata discovery OAuth 2.1

Untuk menghubungkan klien MCP HTTP dengan Static Bearer PAT, buat token di **Dasbor → Auth & Connectors → Personal Access Tokens**, lalu pasang konfigurasi ini:

```json
{
  "mcpServers": {
    "vaultra": {
      "url": "http://127.0.0.1:8100/mcp",
      "headers": {
        "Authorization": "Bearer vlt_live_<PAT_KAMU>"
      }
    }
  }
}
```

## Langkah 5 — Verifikasi Kesehatan & Uji Tool Pertama {#step-5-verify-health}

Periksa endpoint `/healthz` saat Vaultra berjalan dalam mode HTTP:

```bash
curl -fsS http://127.0.0.1:8100/healthz
```

```json
{
  "status": "ok",
  "version": "1.0.2",
  "controlPlane": "ok",
  "storageProvider": "sqlite",
  "storageHealthy": true,
  "storageMessage": "SQLite store healthy (WAL mode).",
  "embeddingProvider": "onnx",
  "embeddingReady": true,
  "mirrorEnabled": false
}
```

Dari klien AI yang terhubung, minta agent memanggil `memory_status`, lalu simpan dan cari satu catatan percobaan dengan `memory_store` dan `memory_search`. Setiap pemanggilan tool langsung tercatat real-time di **Dasbor → Audit Log**.

## Langkah Berikutnya {#next-steps}

- Deploy lewat Docker Compose atau Ubuntu VPS `systemd` serta pelajari pembaruan otomatis di [Instalasi, Self-Update & VPS](../installation-update/).
- Bandingkan SQLite, Qdrant, dan Obsidian Mode A/B di [Provider Storage & Obsidian](../storage-providers/).
- Konfigurasi embedding ONNX, Ollama, OpenAI-compatible, atau Gemini di [Provider Embedding & ONNX Lokal](../embedding-providers/).
- Hubungkan Claude Desktop, Cursor, Antigravity, VS Code Copilot, Codex, dan Gemini Web di [Menghubungkan Klien AI](../mcp-clients/).
