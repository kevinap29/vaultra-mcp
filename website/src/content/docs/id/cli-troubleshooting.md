---
slug: cli-troubleshooting
group: reference
title: "Referensi CLI & Troubleshooting"
lead: Referensi lengkap subperintah CLI vaultra, matriks variabel lingkungan, pembacaan hasil vaultra doctor, dan solusi langkah demi langkah kendala lokal maupun VPS.
keywords:
  - cli
  - vaultra
  - vaultra doctor
  - vaultra update
  - variabel lingkungan
  - troubleshooting
headings:
  - id: cli-subcommands
    text: Referensi Subperintah CLI
    level: 2
  - id: vaultra-doctor-output
    text: Membaca Output vaultra doctor
    level: 2
  - id: env-vars-reference
    text: Referensi Variabel Lingkungan
    level: 2
  - id: troubleshooting-guide
    text: Troubleshooting Masalah Umum
    level: 2
  - id: issue-onnx-missing
    text: Model ONNX Tidak Ditemukan atau SHA-256 Tidak Cocok
    level: 3
  - id: issue-dashboard-login-csrf
    text: Login Dasbor Nonaktif atau Galat 403 CSRF
    level: 3
  - id: issue-stdio-jsonrpc
    text: Klien stdio Lokal Gagal Mem-parsing JSON-RPC
    level: 3
  - id: issue-oauth-redirect
    text: Redirect OAuth 2.1 Ditolak atau Diminta Passphrase Lintas-Situs
    level: 3
  - id: issue-remote-delete
    text: memory_forget Mengembalikan REMOTE_DELETE_DISABLED
    level: 3
  - id: issue-obsidian-guard
    text: Catatan Obsidian Dilewati oleh VaultPathGuard
    level: 3
  - id: issue-private-repo-404
    text: HTTP 404 pada install.ps1, install.sh, atau vaultra update
    level: 3
---

## Referensi Subperintah CLI {#cli-subcommands}

Semua mode server dan perintah pemeliharaan operator tersedia di satu binary (`vaultra`):

| Perintah | Opsi | Fungsi |
| :--- | :--- | :--- |
| `vaultra` | `[--config <path>]` | Jalankan server HTTP (`127.0.0.1:8100`), Streamable HTTP `/mcp`, dan `/dashboard`. |
| `vaultra --stdio` | `[--config <path>]` | Jalankan transport MCP stdio lokal (seluruh log dialirkan ketat ke `stderr`). |
| `vaultra init` | `--provider <sqlite\|qdrant\|obsidian>` `--embedding <none\|onnx\|ollama\|openai\|gemini>` `--output <path>` `--force` (`-f`) | Buat file konfigurasi starter `vaultra.json`. |
| `vaultra hash-passphrase` | `[--stdin]` | Buat hash PBKDF2-SHA256 `OwnerPassphraseHash` lewat prompt bermasker atau pipe stdin. |
| `vaultra doctor` | `[--config <path>]` | Diagnostik Control Plane SQLite, kesehatan storage, namespace, kesiapan embedding, mirror, limit RAM, dan hash auth. |
| `vaultra download-model` | `--preset bge-small-en-v1.5` `--dir <path>` `--force` (`-f`) | Unduh dan verifikasi SHA-256 `model_optimized.onnx` serta `vocab.txt` lewat HTTPS. |
| `vaultra mirror-sync` | `[--namespace <ns>]` `[--config <path>]` | Jalankan rekonsiliasi penuh satu arah mirror Obsidian/Markdown untuk namespace target. |
| `vaultra update` | `--check` `--version <vX.Y.Z>` `--yes` (`-y`) `--help` (`-h`) | Cek atau pasang pembaruan dari GitHub Releases secara atomik dengan verifikasi `SHA256SUMS.txt` fail-closed. |
| `vaultra --version` | `-v`, `version` | Cetak `vaultra v1.0.2` lalu keluar. |
| `vaultra --help` | `-h`, `help` | Tampilkan ringkasan penggunaan CLI. |

Urutan pembacaan file konfigurasi:

1. Flag eksplisit `--config <path>` (atau `--config=<path>`) — langsung gagal cepat jika file tidak ada.
2. `./vaultra.json` pada direktori kerja aktif (bila ada).
3. `appsettings.json` (bila ada).
4. Variabel lingkungan (`Vaultra__*` dan `AllowedHosts`) menimpa nilai JSON.

## Membaca Output vaultra doctor {#vaultra-doctor-output}

Jalankan `vaultra doctor --config vaultra.json` setiap kali mengganti provider atau melakukan deploy ke server baru:

```text
Vaultra MCP Doctor Diagnostics
------------------------------
[PASS] Control Plane SQLite: data/vaultra-control.db
[PASS] Storage (sqlite): SQLite store healthy (WAL mode).
       Namespaces (1): default(42)
[PASS] Embedding (onnx/BAAI/bge-small-en-v1.5, 384d, semantic): Ready
[INFO] Mirror (obsidian): Enabled -> /home/ubuntu/vault/VaultraMirror
[INFO] Memory: 128.4 MB working set / 448 MB limit
[PASS] Owner Passphrase Hash: Configured
```

Arti status dan kode keluar (*exit code*):

- **`[PASS]` / `[INFO]`:** Komponen sehat. Exit code `0` apabila tidak ada pemeriksaan `[FAIL]`.
- **`[WARN]`:** Peringatan non-fatal — misalnya `OwnerPassphraseHash` belum diisi (login Dasbor nonaktif di Production, tidak berpengaruh untuk mode `--stdio` lokal) atau model embedding belum siap saat memakai SQLite/Obsidian (fallback lexical FTS5 tetap berjalan).
- **`[FAIL]`:** Masalah fatal (exit code `1`) — control plane tidak bisa dibuka, backend storage down, atau model embedding belum ada saat menggunakan vector store murni seperti Qdrant.

## Referensi Variabel Lingkungan {#env-vars-reference}

| Variabel Lingkungan | Default | Deskripsi |
| :--- | :--- | :--- |
| `AllowedHosts` | `localhost;127.0.0.1` | Daftar header `Host` yang diizinkan (dipisah titik koma); masukkan domain publik saat berada di balik reverse proxy. |
| `Vaultra__PublicBaseUrl` | `http://127.0.0.1:8100` | Origin eksternal kanonis untuk discovery OAuth, pemeriksaan CSRF, dan generator snippet. |
| `Vaultra__ListenHost` | `127.0.0.1` | Alamat bind Kestrel (`0.0.0.0` di dalam container Docker). |
| `Vaultra__ListenPort` | `8100` | Port HTTP Kestrel. |
| `Vaultra__TrustProxyHeaders` | `false` | Percayai `X-Forwarded-For` dan `X-Forwarded-Proto` saat peer TCP langsung adalah loopback. |
| `Vaultra__TrustCloudflareHeaders` | `false` | Percayai `CF-Connecting-IP` (aktifkan **hanya** di belakang Cloudflare Tunnel/Proxy pada loopback). |
| `Vaultra__AllowStdioDelete` | `false` | Izinkan `memory_forget` & `memory_forget_batch` lewat `--stdio` lokal meski `allow_remote_delete` masih `OFF`. |
| `Vaultra__ControlPlaneSqlitePath` | `data/vaultra-control.db` | Path database control-plane SQLite (OAuth, PAT, sesi, pengaturan, audit log). |
| `Vaultra__AuditLogRetentionDays` | `30` | Masa simpan audit log yang dibersihkan tiap jam oleh `ControlPlaneCleanupService`. |
| `Vaultra__AuditLogMaxRows` | `100000` | Batas maksimum baris audit log yang dipertahankan. |
| `Vaultra__Storage__Provider` | `sqlite` | Storage primer: `sqlite`, `qdrant`, atau `obsidian`. |
| `Vaultra__Storage__DefaultNamespace` | `default` | Namespace memori default (atau collection primer Qdrant). |
| `Vaultra__Storage__StrictCategories` | `false` | Tolak kategori di luar `AllowedCategories` (otomatis `true` untuk `legacy-qdrant-flat`). |
| `Vaultra__Storage__Sqlite__DbPath` | `data/vaultra-store.db` | Path file SQLite memory store. |
| `Vaultra__Storage__Qdrant__Url` | `http://127.0.0.1:6333` | URL dasar REST Qdrant. |
| `Vaultra__Storage__Qdrant__ApiKey` | *(kosong)* | Kredensial header `api-key` Qdrant. |
| `Vaultra__Storage__Qdrant__Profile` | `standard` | `standard` atau `legacy-qdrant-flat`. |
| `Vaultra__Storage__Obsidian__VaultPath` | *(kosong)* | Path absolut Obsidian vault (Mode A Primary Store). |
| `Vaultra__Mirror__Obsidian__Enabled` | `false` | Aktifkan mirror Markdown satu arah (Mode B). |
| `Vaultra__Mirror__Obsidian__TargetPath` | *(kosong)* | Folder tujuan file `.md` mirror Mode B. |
| `Vaultra__Embedding__Provider` | `onnx` | Engine embedding: `onnx`, `ollama`, `openai`, `gemini`, atau `none`. |
| `Vaultra__Embedding__Preset` | *(kosong)* | Preset cepat: `bge-small-en-v1.5`, `nomic-embed-text`, `gemini-embedding-001`, `text-embedding-3-small`, `none`. |
| `Vaultra__Embedding__Onnx__ModelDir` | `models/bge-small-en-v1.5-onnx-q` | Direktori berisi `model_optimized.onnx` dan `vocab.txt`. |
| `Vaultra__Auth__OwnerPassphraseHash` | *(kosong)* | Hash PBKDF2-SHA256 hasil `vaultra hash-passphrase`. |
| `Vaultra__Auth__TokenPrefix` | `vlt_live_` | Prefix yang dipakai saat menerbitkan Static Bearer PAT baru. |
| `Vaultra__Auth__AcceptedPatPrefixes__0` | `vlt_live_` | Daftar prefix PAT yang diterima (tambah `__1=cmm_live_` saat migrasi). |
| `VAULTRA_GITHUB_TOKEN` | *(kosong)* | GitHub Fine-Grained PAT opsional (`Contents: Read-only`) untuk installer & `vaultra update` (fallback: `GITHUB_TOKEN`, `GH_TOKEN`). |

## Troubleshooting Masalah Umum {#troubleshooting-guide}

### Model ONNX Tidak Ditemukan atau SHA-256 Tidak Cocok {#issue-onnx-missing}

**Gejala:** `vaultra doctor` menampilkan `[WARN]` atau `[FAIL]` pada `Embedding (onnx)` karena model belum tersedia, atau `download-model` gagal memeriksa integritas file.

**Solusi:** Unduh ulang dan verifikasi kedua file secara bersih:

```bash
vaultra download-model --preset bge-small-en-v1.5 --dir models/bge-small-en-v1.5-onnx-q --force
```

Pastikan `Vaultra__Embedding__Onnx__ModelDir` mengarah tepat ke folder yang memuat `model_optimized.onnx` dan `vocab.txt`.

### Login Dasbor Nonaktif atau Galat 403 CSRF {#issue-dashboard-login-csrf}

**Gejala:** Login mengembalikan `401`/`403` di belakang reverse proxy atau melaporkan Owner Passphrase belum dikonfigurasi.

**Solusi:**
1. Buat dan pasang `Vaultra__Auth__OwnerPassphraseHash` via `vaultra hash-passphrase`. Jika men-`source` `.env` di Bash, bungkus `pbkdf2-sha256$...` dengan **tanda kutip tunggal** (`'...'`) supaya tanda `$` tidak diekspan sebagai variabel shell. (Pada `EnvironmentFile` milik `systemd`, tanpa kutip sudah aman.)
2. Setel `Vaultra__PublicBaseUrl` persis sama dengan origin eksternal yang dibuka di browser (contoh: `https://memory.domainkamu.com`), daftarkan domain kamu di `AllowedHosts`, dan aktifkan `Vaultra__TrustProxyHeaders=true`.

### Klien stdio Lokal Gagal Mem-parsing JSON-RPC {#issue-stdio-jsonrpc}

**Gejala:** Claude Desktop atau Cursor langsung terputus begitu menjalankan `vaultra --stdio`.

**Solusi:**
1. Selalu gunakan **path absolut** untuk `--config` karena IDE desktop sering menjalankan child process dengan direktori kerja `/` atau folder instalasi aplikasi.
2. Pastikan direktori `db/migrations/` berada di sebelah binary `vaultra` (installer satu baris sudah menangani ini otomatis melalui wrapper `~/.local/bin/vaultra`).
3. Uji langsung di terminal: `vaultra doctor --config /path/absolut/ke/vaultra.json`.

### Redirect OAuth 2.1 Ditolak atau Diminta Passphrase Lintas-Situs {#issue-oauth-redirect}

**Gejala:** `/oauth/authorize` menolak `redirect_uri` atau meminta Owner Passphrase meskipun kamu sudah login di `/dashboard`.

**Solusi:**
- **`redirect_uri` ditolak:** Tambahkan pola callback klien secara eksplisit ke `Vaultra.Auth.AllowedRedirectUriPatterns` di `vaultra.json` lalu restart Vaultra.
- **Diminta passphrase di halaman consent:** Ini adalah perilaku normal proteksi cookie `SameSite=Strict` saat diarahkan dari domain eksternal seperti Google. Kamu cukup mengisi Owner Passphrase langsung di `/oauth/authorize` atau menekan tombol **Approve** di banner SSE live pada tab `/dashboard` yang sedang terbuka.

### memory_forget Mengembalikan REMOTE_DELETE_DISABLED {#issue-remote-delete}

**Gejala:** AI agent menerima `REMOTE_DELETE_DISABLED` (`HTTP 403`) saat mencoba pratinjau atau menghapus memori.

**Solusi:** Penghapusan remote sengaja `OFF` secara default. Buka **Dasbor → Providers & Setup** lalu aktifkan sakelar **AllowRemoteDelete Guardrail** (atau setel `Vaultra.AllowStdioDelete: true` untuk klien `--stdio` lokal). Pastikan agent tetap menjalankan pratinjau (`confirm: false`) sebelum penghapusan (`confirm: true`) pada `memory_forget` maupun `memory_forget_batch`.

### Catatan Obsidian Dilewati oleh VaultPathGuard {#issue-obsidian-guard}

**Gejala:** Beberapa file Markdown di dalam vault Obsidian tidak muncul pada hasil pencarian Mode A.

**Solusi:** Periksa tiga aturan `VaultPathGuard`:
- File di dalam folder berawalan titik (`.obsidian/`, `.trash/`, `.git/`) sengaja diabaikan.
- Symlink, NTFS junction, dan reparse point di dalam root vault diblokir demi keamanan. Salin file `.md` asli ke dalam vault alih-alih membuat symlink ke luar.
- File `.md` individual berukuran lebih dari **2 MiB** dilewati untuk menjaga kestabilan RAM.

### HTTP 404 pada install.ps1, install.sh, atau vaultra update {#issue-private-repo-404}

**Gejala:** Skrip installer atau `vaultra update` berhenti dengan `HTTP 404` atau limit `HTTP 403` dari `api.github.com`.

**Solusi:** Jika mengunduh dari fork privat atau terkena batas rate GitHub API anonim (60 req/jam), ekspor Fine-Grained GitHub PAT dengan izin **`Contents: Read-only`** sesuai urutan prioritas resmi:

```bash
export VAULTRA_GITHUB_TOKEN="<FINE_GRAINED_PAT_KAMU>"
vaultra update --check
```
