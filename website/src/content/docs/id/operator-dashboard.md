---
slug: operator-dashboard
group: arch-sec
title: Dasbor Operator
lead: Kelola memori, pantau kesehatan storage dan embedding, setujui permintaan OAuth 2.1 secara live, buat PAT, dan alirkan log audit real-time via SSE dari Dasbor Operator SvelteKit.
keywords:
  - dasbor operator
  - operator dashboard
  - sveltekit
  - sse
  - audit log
  - explorer
  - snippet
headings:
  - id: accessing-the-dashboard
    text: Mengakses & Mengamankan Dasbor Operator
    level: 2
  - id: live-sse-stream
    text: Aliran Event SSE Real-Time (/admin/api/events)
    level: 2
  - id: five-tabs-tour
    text: Panduan 5 Tab Dasbor Operator
    level: 2
  - id: tab-overview
    text: 1. Overview
    level: 3
  - id: tab-explorer
    text: 2. Explorer
    level: 3
  - id: tab-providers-setup
    text: 3. Providers & Setup
    level: 3
  - id: tab-auth-connectors
    text: 4. Auth & Connectors
    level: 3
  - id: tab-audit-log
    text: 5. Audit Log
    level: 3
  - id: admin-api-reference
    text: Referensi Admin REST API
    level: 2
---

## Mengakses & Mengamankan Dasbor Operator {#accessing-the-dashboard}

Vaultra MCP menyematkan konsol **SvelteKit 3 / Svelte 5 / Tailwind CSS v4** statis langsung di dalam `wwwroot/` dan menyajikannya di rute `/dashboard` (misalnya `http://127.0.0.1:8100/dashboard` di lokal atau `https://memory.domainkamu.com/dashboard` di balik reverse proxy).

Kontrol autentikasi dan sesi:

- **Owner Passphrase:** Buat `Vaultra.Auth.OwnerPassphraseHash` lewat `vaultra hash-passphrase`. Di lingkungan `Production`, login Dasbor dinonaktifkan selama hash PBKDF2-SHA256 belum diatur.
- **Cookie Sesi:** `POST /admin/api/auth/login` menerbitkan cookie `HttpOnly`, `SameSite=Strict` (`vlt_admin_session`, dengan atribut `Secure` pada HTTPS) yang berlaku selama `Vaultra.Auth.AdminSessionHours` (default **12 jam**).
- **Proteksi CSRF:** Setiap permintaan `POST`, `PUT`, dan `DELETE` pada `/admin/api/*` wajib lolos pemeriksaan `IsSameOriginRequest` (`Sec-Fetch-Site`, `Origin`, dan `Referer`).
- **Mode Gelap & Terang:** Hadir dengan tema Obsidian Zinc + Vaultra Indigo + Archival Amber serta pergantian dark/light instan.

> **Catatan:** Pada mode `--stdio`, Kestrel tidak membuka port HTTP sehingga Dasbor tidak dijalankan. Jalankan `vaultra --config vaultra.json` saat kamu membutuhkan konsol web atau endpoint `/mcp` remote.

## Aliran Event SSE Real-Time (/admin/api/events) {#live-sse-stream}

Setelah login, Dasbor membuka satu koneksi Server-Sent Events ke `GET /admin/api/events` yang dikelola `SseEventHub`. Seluruh perubahan langsung muncul di semua tab tanpa polling:

| Nama Event | Dikirim Saat |
| :--- | :--- |
| `connected` | Handshake awal (`retry: 3000`) mengonfirmasi stream aktif |
| `memory_changed` | Memori baru disimpan atau dihapus melalui tool MCP maupun Explorer |
| `oauth_consent_pending` | Klien OAuth 2.1 baru meminta persetujuan di `/oauth/authorize` |
| `oauth_consent_resolved` | Permintaan consent yang menunggu telah disetujui atau ditolak |
| `tokens_changed` | Static PAT dibuat, secret OAuth dirotasi, atau token dicabut |
| `settings_changed` | Master switch `allow_remote_delete` diubah |
| `mirror_synced` | Sinkronisasi penuh satu arah mirror Obsidian selesai |
| `audit_entry` | Setiap aktivitas MCP Tools, OAuth, Admin, Mirror, atau Denied/Error dicatat |

Batas operasional pada `/admin/api/events`:

- **Batas Konkurensi:** Maksimal **32 subscriber total** dan **8 subscriber per sesi admin**; melebihi batas ini akan mengembalikan `HTTP 429 Too Many Requests` (`too_many_streams`) sebelum header stream dibuka.
- **Keepalive & Verifikasi Ulang Sesi:** Mengirim komentar `: keepalive` setiap 15 detik (`X-Accel-Buffering: no`) dan memverifikasi ulang status sesi admin di SQLite setiap 4 tick (60 detik).
- **Pemutusan Instan saat Logout:** Memanggil `POST /admin/api/auth/logout` langsung membatalkan dan memutus seluruh koneksi SSE milik sesi tersebut.

## Panduan 5 Tab Dasbor Operator {#five-tabs-tour}

### 1. Overview {#tab-overview}

Tab **Overview** menampilkan telemetri operasional real-time dari `GET /admin/api/overview`:

- **Kartu Kesehatan & Kapasitas:** Status provider storage aktif, jumlah memori namespace utama dan total lintas namespace, kesehatan Control Plane SQLite, kesiapan provider embedding, serta pemakaian RAM proses (`WorkingSetMb`, `ManagedHeapMb`) dibandingkan batas cgroup v2 Linux (`MemoryLimitMb`).
- **Lalu Lintas Tool 24 Jam:** Rincian jumlah pemanggilan `memory_search`, `memory_store`, `memory_forget`, permintaan ditolak/diblokir, rata-rata latensi (ms), dan persentase error.
- **Distribusi & Top Repo:** Sebaran kategori (`blueprint`, `decision`, `pattern`, `note`, `reference`, serta kategori kustom) dan 6 repositori teratas berdasarkan jumlah memori.
- **Banner Consent OAuth Live:** Setiap kali klien OAuth 2.1 (seperti Gemini Web) memulai login, banner persetujuan langsung tampil via SSE sehingga kamu bisa langsung klik **Approve** atau **Deny**.

### 2. Explorer {#tab-explorer}

Tab **Explorer** menyediakan workbench baca/tulis penuh berbasis `/admin/api/memories`:

- **Pengalih Namespace & Mode:** Telusuri namespace atau collection Qdrant mana pun (collection sekunder di bawah `legacy-qdrant-flat` otomatis menampilkan lencana `Browse Only`).
- **Pencarian Multi-Mode:** Cari memakai mode `auto`, `hybrid`, `semantic`, atau `lexical`, atau kosongkan kolom pencarian untuk menelusuri kronologis (`newest`, `oldest`, `score_desc`, `repo_asc`). Tersedia filter `category` dan `repoName`.
- **Komposer Simpan Memori:** Tambah atau deduplikasi-upsert memori langsung dari UI dengan validasi **SecretGuard** klien + server, `tags`, `topic_key`, dan `links`.
- **Inspektor Markdown & Raw Payload:** Pratinjau render YAML frontmatter + `[[wikilinks]]` berdampingan dengan metadata payload mentah, atau hapus catatan usang langsung dari panel admin.

### 3. Providers & Setup {#tab-providers-setup}

Tab **Providers & Setup** merangkum pipeline storage, embedding, dan mirror aktif (`GET /admin/api/providers`) beserta generator konfigurasi klien (`GET /admin/api/setup/snippets`):

- **Matriks Kapabilitas:** Lencana visual `MemoryStoreCapabilities` aktif (`Vector`, `FTS5`, `Hybrid RRF`, `Multi-Namespace`, `Markdown Source`, `Links`, `Legacy Compat`).
- **Katalog Preset Embedding:** Menampilkan model aktif, dimensi, status kesiapan, serta preset bawaan (`bge-small-en-v1.5`, `nomic-embed-text`, `gemini-embedding-001`, `text-embedding-3-small`, `none`).
- **Kontrol One-Way Mirror:** Memantau target `Mirror.Obsidian`, waktu sinkronisasi terakhir, jumlah file tersinkronisasi, dan tombol **Sync Now** (`POST /admin/api/providers/mirror/sync`).
- **Generator Snippet 6 Klien 1-Klik:** Sudah terisi otomatis sesuai `Vaultra.PublicBaseUrl` dan `TokenPrefix` server kamu:
  1. Claude Desktop (`--stdio`)
  2. Cursor (`--stdio`)
  3. Cursor / Windsurf (Remote HTTP + PAT)
  4. Antigravity IDE (Remote HTTP + PAT)
  5. Gemini Web (Ringkasan Discovery OAuth 2.1)
  6. Snippet starter Docker Compose

### 4. Auth & Connectors {#tab-auth-connectors}

Tab **Auth & Connectors** memusatkan manajemen OAuth 2.1, siklus hidup Static PAT, dan pengaman penghapusan:

- **Kartu Konektor OAuth 2.1:** Salin **MCP Server URL** (`.../mcp`) dan **Client ID** (`vlt_client_*`), periksa fingerprint secret saat ini, dan klik **Rotate Secret** dalam mode **`grace_10m`** (masa tenggang 10 menit) atau **`revoke_now`**.
- **Antrean Consent Menunggu:** Lihat `client_id`, `scope`, `redirect_uri`, pratinjau tantangan `PKCE S256`, dan hitung mundur kedaluwarsa, lalu klik **Approve** atau **Deny**.
- **Personal Access Token (`vlt_live_*`):** Buat PAT berlabel dengan masa kedaluwarsa opsional (plaintext tampil sekali), pantau `LastUsedUtc`, dan cabut PAT atau keluarga refresh token OAuth (`DELETE /admin/api/tokens/{id}`).
- **Master Switch Remote Delete (`allow_remote_delete`):** Disimpan di `app_settings` SQLite (default `OFF`). Mengontrol apakah klien MCP remote boleh menjalankan `memory_forget` dan `memory_forget_batch`.

### 5. Audit Log {#tab-audit-log}

Tab **Audit Log** mengalirkan catatan audit terstruktur secara langsung (`GET /admin/api/audit-logs` + SSE `audit_entry`):

- Filter berdasarkan pencarian bebas (`q`), kategori (`MCP Tools`, `OAuth`, `Admin`, `Mirror`, `Denied/Error`), dan urutan (`newest`, `oldest`, `latency_desc`, `latency_asc`).
- Ekspor tampilan terfilter saat ini menjadi file JSON Lines lokal (`vaultra-audit-<date>.jsonl`) untuk analisis lanjutan.
- Pembersihan retensi berjalan otomatis tiap jam melalui `ControlPlaneCleanupService` (`AuditLogRetentionDays = 30`, `AuditLogMaxRows = 100000`).

## Referensi Admin REST API {#admin-api-reference}

Semua endpoint di bawah `/admin/api/*` (selain `/admin/api/auth/*`) memerlukan cookie `vlt_admin_session` yang sah dan menyertakan header `Cache-Control: no-store` serta `X-Content-Type-Options: nosniff`.

| Metode & Rute | Fungsi |
| :--- | :--- |
| `GET /healthz` | Probe kesehatan anonim (control plane, storage, embedding, mirror, versi) |
| `POST /admin/api/auth/login` | Validasi Owner Passphrase dan terbitkan cookie `vlt_admin_session` |
| `POST /admin/api/auth/logout` | Cabut sesi admin, putus seluruh stream SSE, dan hapus cookie |
| `GET /admin/api/auth/me` | Periksa status sesi, waktu kedaluwarsa, dan `AppVersion` aktif |
| `GET /admin/api/events` | Stream live SSE terautentikasi |
| `GET /admin/api/overview` | KPI Dasbor, pemakaian RAM, trafik 24 jam, distribusi, persetujuan menunggu |
| `GET /admin/api/namespaces` | Daftar namespace aktif (`GET /admin/api/collections` alias kompatibilitas) |
| `GET /admin/api/memories` | Cari atau telusuri memori dengan `namespace`, `q`, `searchMode`, `category`, `repoName`, `limit`, `offset`, `sort` |
| `POST /admin/api/memories` | Simpan/upsert memori (wajib lolos SecretGuard) |
| `DELETE /admin/api/memories/{id}` | Penghapusan memori langsung oleh operator |
| `GET /admin/api/providers` | Ringkasan storage, embedding, mirror aktif & katalog preset |
| `POST /admin/api/providers/mirror/sync` | Picu rekonsiliasi penuh satu arah mirror Obsidian |
| `GET /admin/api/setup/snippets` | Hasilkan 6 snippet konfigurasi klien siap salin |
| `GET /admin/api/oauth/connector` | Lihat metadata klien OAuth 2.1, prefix token, dan consent menunggu |
| `POST /admin/api/oauth/rotate-secret` | Rotasi client secret OAuth (`grace_10m` atau `revoke_now`) |
| `POST /admin/api/oauth/requests/{id}/approve` | Setujui permintaan consent OAuth |
| `POST /admin/api/oauth/requests/{id}/deny` | Tolak permintaan consent OAuth |
| `PUT /admin/api/settings/remote-delete` | Ubah master switch `allow_remote_delete` |
| `GET /admin/api/tokens` | Daftar keluarga token OAuth dan Static PAT |
| `POST /admin/api/tokens/pat` | Buat Static Bearer PAT baru (`vlt_live_*`) |
| `DELETE /admin/api/tokens/{id}` | Cabut PAT atau keluarga refresh token OAuth |
| `GET /admin/api/audit-logs` | Query log audit terstruktur (`q`, `category`, `limit`, `sort`) |
