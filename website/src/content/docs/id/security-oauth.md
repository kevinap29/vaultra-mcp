---
slug: security-oauth
group: arch-sec
title: "Keamanan, OAuth 2.1 & SecretGuard"
lead: Pembahasan mendalam kontrol keamanan berlapis Vaultra MCP meliputi OAuth 2.1 + PKCE S256, Static PAT, SecretGuard 15 aturan, memory_forget 4 lapis, VaultPathGuard, dan anti-spoofing proxy.
keywords:
  - keamanan
  - oauth 2.1
  - pkce
  - pat
  - secretguard
  - vaultpathguard
  - csp
  - reverse proxy
headings:
  - id: security-posture
    text: Prinsip Keamanan Berlapis (Defense-in-Depth)
    level: 2
  - id: oauth-2-1-pkce
    text: OAuth 2.1 + PKCE (S256) Bawaan
    level: 2
  - id: oauth-discovery-endpoints
    text: Endpoint Discovery RFC 9728 & RFC 8414
    level: 3
  - id: redirect-uri-allowlist
    text: Daftar Izin Redirect URI & Rotasi Secret
    level: 3
  - id: static-bearer-pats
    text: Static Bearer PAT & Rate Limiting
    level: 2
  - id: secret-guard
    text: SecretGuard (15 Aturan Bawaan + Prefix Kustom)
    level: 2
  - id: memory-forget-guardrails
    text: Proteksi 4 Lapis pada memory_forget
    level: 2
  - id: obsidian-vault-path-guard
    text: Obsidian VaultPathGuard
    level: 2
  - id: proxy-trust-headers-csp
    text: Reverse Proxy Trust, CSRF & Dynamic SHA-256 CSP
    level: 2
---

## Prinsip Keamanan Berlapis (Defense-in-Depth) {#security-posture}

Vaultra MCP dirancang aman baik untuk penggunaan lokal di laptop developer maupun deployment publik di balik reverse proxy TLS:

- **Nol Token Plaintext di Disk:** Client secret OAuth, authorization code, access token, refresh token, Static PAT, dan sesi admin seluruhnya disimpan dalam bentuk **hash SHA-256** di SQLite (`data/vaultra-control.db`).
- **Owner Passphrase PBKDF2-SHA256:** Dibuat secara interaktif melalui `vaultra hash-passphrase` atau `--stdin`; tidak pernah dikirim melalui argumen CLI.
- **Nol Kebocoran Exception Mentah:** Respons HTTP, error tool MCP, `/healthz`, maupun catatan audit tidak pernah mengekspos `ex.Message` atau stack trace mentah.
- **Tanpa Redirect Otomatis Keluar:** Semua klien HTTP provider eksternal (`Qdrant`, `Ollama`, `OpenAI`, `Gemini`) mewajibkan `AllowAutoRedirect = false`.
- **Pembersihan Control Plane Per Jam:** `ControlPlaneCleanupService` membersihkan sesi kedaluwarsa, permintaan consent, authorization code, token dicabut, serta audit log melewati `AuditLogRetentionDays` (default 30 hari) atau `AuditLogMaxRows` (default 100.000 baris).

## OAuth 2.1 + PKCE (S256) Bawaan {#oauth-2-1-pkce}

Vaultra menyertakan Authorization Server OAuth 2.1 mandiri yang siap dipakai klien MCP hosted seperti **Gemini Web Custom MCP Connector**:

- **PKCE `S256` Wajib:** Permintaan otorisasi tanpa `code_challenge` metode `S256` yang valid langsung ditolak.
- **Autentikasi Klien Ganda:** `/oauth/token` mendukung `client_secret_basic` (form-URL-decoded sesuai RFC 6749 via `Uri.UnescapeDataString`) maupun `client_secret_post`.
- **Normalisasi Scope:** Scope kosong dinormalisasi ke `"mcp:tools"`.
- **Rotasi Keluarga Refresh Token:** Pertukaran refresh token berjalan di dalam transaksi SQLite `BEGIN IMMEDIATE` atomik; pemakaian ulang token yang sudah dirotasi langsung mencabut seluruh keluarga token tersebut.
- **Prefix Token Terstruktur:** Prefix bertipe (`vlt_client_`, `vlt_sec_`, `vlt_code_`, `vlt_at_`, `vlt_rt_`, `vlt_live_`, `vlt_sess_`, `vlt_poll_`) mempermudah audit serta deteksi SecretGuard.

Masa berlaku default token & sesi (`Vaultra.Auth`):

| Pengaturan | Default | Deskripsi |
| :--- | :---: | :--- |
| `AdminSessionHours` | `12` | Masa aktif cookie sesi Dasbor Operator |
| `AuthorizationCodeTtlSeconds` | `60` | Masa aktif authorization code sekali pakai |
| `ConsentRequestTtlSeconds` | `300` | Batas waktu persetujuan consent di `/oauth/authorize` |
| `AccessTokenHours` | `24` | Masa aktif access token OAuth `vlt_at_*` |
| `RefreshTokenDays` | `30` | Masa aktif refresh token bergilir `vlt_rt_*` |
| `SecretRotationGraceMinutes` | `10` | Masa tenggang dual-secret saat rotasi mode `grace_10m` |

### Endpoint Discovery RFC 9728 & RFC 8414 {#oauth-discovery-endpoints}

Permintaan tanpa autentikasi ke `/mcp` mengembalikan `HTTP 401` dengan header:

```text
WWW-Authenticate: Bearer resource_metadata="https://memory.domainkamu.com/.well-known/oauth-protected-resource"
```

Vaultra menyediakan tiga endpoint metadata anonim demi kompatibilitas luas antar klien MCP:

- `GET /.well-known/oauth-protected-resource` (root RFC 9728)
- `GET /.well-known/oauth-protected-resource/mcp` (varian resource-path RFC 9728)
- `GET /.well-known/oauth-authorization-server` (RFC 8414 mengumumkan `/oauth/authorize`, `/oauth/token`, `/oauth/revoke`, `S256`, dan `mcp:tools`)

### Daftar Izin Redirect URI & Rotasi Secret {#redirect-uri-allowlist}

Secara default, `Vaultra.Auth.AllowedRedirectUriPatterns` hanya mengizinkan origin callback Google dan loopback lokal:

```json
{
  "Vaultra": {
    "Auth": {
      "AllowedRedirectUriPatterns": [
        "https://*.google.com/*",
        "http://127.0.0.1:*/*",
        "http://localhost:*/*",
        "http://[::1]:*/*"
      ]
    }
  }
}
```

> **Peringatan:** Jika kamu menghubungkan web client OAuth lain, tambahkan pola origin callback-nya secara eksplisit. Jangan pernah memasukkan wildcard multi-tenant yang terlalu luas seperti `https://*.googleusercontent.com/*`.

Melalui **Dasbor → Auth & Connectors**, kamu bisa merotasi client secret OAuth dalam dua mode:
- **`grace_10m` (default):** Mempertahankan secret lama tetap aktif selama `SecretRotationGraceMinutes` (10 menit) untuk pembaruan konektor tanpa downtime.
- **`revoke_now`:** Langsung menonaktifkan secret lama saat itu juga.

## Static Bearer PAT & Rate Limiting {#static-bearer-pats}

Untuk alat CLI, ekstensi IDE (Cursor, Windsurf, Antigravity, VS Code), dan skrip otomasi, buat Static Personal Access Token (`vlt_live_*`) dari **Dasbor → Auth & Connectors**. Token plaintext hanya ditampilkan sekali saat pembuatan; hanya hash SHA-256 dan fingerprint singkat yang disimpan.

- **Dukungan Migrasi Prefix:** Tambahkan prefix lama di samping `vlt_live_` melalui `Vaultra__Auth__AcceptedPatPrefixes__0=vlt_live_` dan `Vaultra__Auth__AcceptedPatPrefixes__1=cmm_live_`.
- **Rate Limiting Per IP:** `McpBearerAuthenticationHandler` membatasi maksimal **20 kegagalan autentikasi Bearer per 60 detik per IP klien** *sebelum* menyentuh SQLite, mengembalikan `HTTP 429 Too Many Requests` dengan `Retry-After: 60`, serta mencatat entri audit tersanitasi (`mcp_auth_failed`).

## SecretGuard (15 Aturan Bawaan + Prefix Kustom) {#secret-guard}

Sebelum memori apa pun di-embed atau disimpan melalui `memory_store` maupun `POST /admin/api/memories`, **SecretGuard** memindai **`content`**, **`namespace`**, **`repo_name`**, **`subdir`**, **`topic_key`**, seluruh item **`tags`**, dan seluruh item **`links`**. Bila ada aturan yang cocok (atau regex mencapai batas timeout fail-closed 100 ms), penulisan langsung ditolak dengan `SECRET_BLOCKED` (`HTTP 400`) dan dicatat ke Audit Log.

Ke-15 aturan bawaan (paritas 1:1 di backend C# dan komposer Dasbor):

| # | Nama Aturan | Pola yang Diblokir |
| :-: | :--- | :--- |
| 1 | `private_key_block` | Header kunci privat PEM (`-----BEGIN ... PRIVATE KEY-----`) |
| 2 | `github_token` | Token `ghp_`, `gho_`, `ghu_`, `ghs_`, dan `github_pat_` |
| 3 | `gitlab_token` | Personal access token `glpat-` |
| 4 | `openai_anthropic_key` | API key `sk-`, `sk-proj-`, dan `sk-ant-` |
| 5 | `stripe_key` | Kunci Stripe live `sk_live_` dan `rk_live_` |
| 6 | `slack_token` | Token Slack `xoxb-`, `xoxa-`, `xoxp-`, `xoxr-`, `xoxs-` |
| 7 | `huggingface_token` | Token akses Hugging Face `hf_` |
| 8 | `npm_token` | Token registry `npm_` |
| 9 | `aws_access_key` | AWS Access Key ID 20 karakter (`AKIA` / `ASIA`) |
| 10 | `google_api_key` | Google API key 39 karakter (`AIza...`) |
| 11 | `mcp_internal_token` | Token internal `vlt_*`, `cmm_*`, dan `haspra_*` |
| 12 | `inline_credential_assignment` | Penugasan inline `api_key=...`, `password=...`, `client_secret=...`, dll. |
| 13 | `bearer_token_header` | Header mentah `Authorization: Bearer ...` |
| 14 | `raw_jwt` | JSON Web Token 3 segmen `eyJ...` |
| 15 | `url_credentials` | Kredensial tertanam dalam URL `https://user:pass@host` |

Selain itu, SecretGuard secara dinamis memblokir token kustom apa pun yang sesuai dengan `Vaultra.Auth.TokenPrefix` atau `Vaultra.Auth.AcceptedPatPrefixes` (`custom_token_prefix`).

## Proteksi 4 Lapis pada memory_forget {#memory-forget-guardrails}

AI agent tidak bisa menghapus isi vault secara diam-diam. Setiap pemanggilan `memory_forget` dan `memory_forget_batch` melewati empat lapisan pengaman:

1. **Master Switch (`allow_remote_delete`):** Mati (`OFF`) secara default di `app_settings` SQLite. Klien MCP remote menerima `REMOTE_DELETE_DISABLED` (`HTTP 403`) hingga kamu mengaktifkannya secara sadar di Dasbor. Klien lokal `--stdio` dapat mengaktifkan `Vaultra.AllowStdioDelete = true` di `vaultra.json` secara opsional.
2. **Validasi Namespace & Format ID:** Menolak target `browse_only` (`NAMESPACE_BROWSE_ONLY`), daftar ID kosong/melebihi batas (`1..50` untuk batch), karakter kontrol, traversal `..`, dan format non-UUID jika provider storage aktif menetapkan `RequiresUuidIds = true`.
3. **Verifikasi Eksistensi:** Memastikan catatan target memang ada pada namespace yang diminta (`NOT_FOUND` jika nol catatan cocok; batch parsial melaporkan ID tidak ditemukan di `not_found_ids`).
4. **Konfirmasi 2 Tahap:** Memanggil `memory_forget` atau `memory_forget_batch` dengan `confirm: false` (default) mengembalikan `status: "confirmation_required"` beserta cuplikan `document_preview` 240 karakter. Penghapusan permanen baru berjalan saat dipanggil ulang dengan `confirm: true`.

## Obsidian VaultPathGuard {#obsidian-vault-path-guard}

Baik Obsidian Mode A (Primary Store) maupun Mode B (One-Way Mirror) memvalidasi setiap operasi filesystem lewat `VaultPathGuard`:

- **Kanonisasi Root:** Menyelesaikan root vault sekali dan memastikan setiap child path berada ketat di dalamnya.
- **Penolakan Traversal & UNC:** Memblokir `..`, null byte, path absolut, serta path UNC (`\\server\share`).
- **Penghalang Symlink & Reparse Point:** Memeriksa setiap segmen direktori di bawah root vault dan menolak symlink, junction, maupun reparse point (*fail-closed* pada entri tak terbaca).
- **Path Tersembunyi & Batas Ukuran:** Mengabaikan direktori/file berawalan titik (`.obsidian/`, `.git/`) serta membatasi ukuran file maksimal **2 MiB (`MaxMarkdownFileBytes`)** demi melindungi RAM.

## Reverse Proxy Trust, CSRF & Dynamic SHA-256 CSP {#proxy-trust-headers-csp}

- **Anti-Spoofing IP (`DirectPeerLoopbackMiddleware`):** Berjalan *sebelum* `UseForwardedHeaders` untuk merekam apakah peer TCP langsung adalah loopback. Header `X-Forwarded-For` dan `X-Forwarded-Proto` diabaikan kecuali `Vaultra__TrustProxyHeaders=true` **dan** peer TCP langsung adalah loopback. Header `CF-Connecting-IP` hanya dipercaya jika `Vaultra__TrustCloudflareHeaders=true` ikut aktif.
- **Proteksi Origin & CSRF Ketat:** Semua request mutasi ke `/admin/api/*` wajib lolos `IsSameOriginRequest` (memeriksa `Sec-Fetch-Site`, `Origin`, dan `Referer` terhadap `PublicBaseUrl` atau loopback). Endpoint Streamable HTTP `/mcp` memvalidasi header `Origin` setiap kali header tersebut dikirim (klien CLI/desktop tanpa `Origin` tetap diizinkan).
- **Cookie & Header Auth:** Cookie admin menggunakan `HttpOnly`, `SameSite=Strict`, serta `Secure` pada HTTPS. `GET /oauth/authorize` menyetel `Referrer-Policy: same-origin`, dan endpoint auth/admin mewajibkan `Cache-Control: no-store`.
- **Dynamic SHA-256 CSP (`SecurityHeadersMiddleware`):** Menghitung hash `'sha256-...'` persis dari skrip bootstrap `index.html` SvelteKit saat startup/perubahan (nol `'unsafe-inline'` untuk skrip), memasang `default-src 'none'; frame-ancestors 'none'` pada rute API/MCP, serta menyetel `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Cross-Origin-Resource-Policy: same-origin`, dan `Permissions-Policy`.

> **Keamanan:** Untuk melaporkan kerentanan keamanan secara privat, gunakan GitHub Security Advisories di `https://github.com/kevinap29/vaultra/security/advisories/new` alih-alih membuka issue publik.
