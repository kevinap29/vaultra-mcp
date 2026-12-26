---
slug: security-oauth
group: arch-sec
title: "Security, OAuth 2.1 & SecretGuard"
lead: Deep dive into Vaultra MCP's defense-in-depth security controls including OAuth 2.1 + PKCE S256, Static PATs, 15-rule SecretGuard, 4-layer memory_forget, VaultPathGuard, and proxy anti-spoofing.
keywords:
  - security
  - oauth 2.1
  - pkce
  - pat
  - secretguard
  - vaultpathguard
  - csp
  - reverse proxy
headings:
  - id: security-posture
    text: Defense-in-Depth Security Invariants
    level: 2
  - id: oauth-2-1-pkce
    text: Built-In OAuth 2.1 + PKCE (S256)
    level: 2
  - id: oauth-discovery-endpoints
    text: RFC 9728 & RFC 8414 Discovery Endpoints
    level: 3
  - id: redirect-uri-allowlist
    text: Redirect URI Allowlist & Secret Rotation
    level: 3
  - id: static-bearer-pats
    text: Static Bearer PATs & Rate Limiting
    level: 2
  - id: secret-guard
    text: SecretGuard (15 Built-In Rules + Custom Prefixes)
    level: 2
  - id: memory-forget-guardrails
    text: 4-Layer Guarded memory_forget
    level: 2
  - id: obsidian-vault-path-guard
    text: Obsidian VaultPathGuard
    level: 2
  - id: proxy-trust-headers-csp
    text: Reverse Proxy Trust, CSRF & Dynamic SHA-256 CSP
    level: 2
---

## Defense-in-Depth Security Invariants {#security-posture}

Vaultra MCP is designed to be safe both locally on a developer workstation and publicly behind a TLS reverse proxy:

- **Zero Plaintext Tokens at Rest:** OAuth client secrets, authorization codes, access tokens, refresh tokens, Static PATs, and admin sessions are stored exclusively as **SHA-256 hashes** in SQLite (`data/vaultra-control.db`).
- **PBKDF2-SHA256 Owner Passphrase:** Generated interactively via `vaultra hash-passphrase` or `--stdin`; never passed in argv.
- **Zero Raw Exception Leaks:** HTTP responses, MCP tool errors, `/healthz`, and audit records never leak raw `ex.Message` or stack traces.
- **No Blind Redirects:** All outbound HTTP provider clients (`Qdrant`, `Ollama`, `OpenAI`, `Gemini`) enforce `AllowAutoRedirect = false`.
- **Hourly Control-Plane Cleanup:** `ControlPlaneCleanupService` prunes expired sessions, consent requests, authorization codes, revoked tokens, and audit logs beyond `AuditLogRetentionDays` (default 30 days) or `AuditLogMaxRows` (default 100,000).

## Built-In OAuth 2.1 + PKCE (S256) {#oauth-2-1-pkce}

Vaultra implements a self-contained OAuth 2.1 Authorization Server tailored for hosted MCP clients such as **Gemini Web Custom MCP Connector**:

- **Mandatory PKCE `S256`:** Authorization requests without a valid `S256` `code_challenge` are rejected.
- **Dual Client Auth:** `/oauth/token` accepts both `client_secret_basic` (RFC 6749 form-URL-decoded via `Uri.UnescapeDataString`) and `client_secret_post`.
- **Scope Normalization:** Empty scopes normalize to `"mcp:tools"`.
- **Rotating Refresh Token Families:** Refresh token exchange runs inside an atomic SQLite `BEGIN IMMEDIATE` transaction; reuse of a rotated token revokes the entire token family immediately.
- **Token Prefixes:** Distinct typed prefixes (`vlt_client_`, `vlt_sec_`, `vlt_code_`, `vlt_at_`, `vlt_rt_`, `vlt_live_`, `vlt_sess_`, `vlt_poll_`) simplify auditing and SecretGuard scanning.

Default token & session lifetimes (`Vaultra.Auth`):

| Setting | Default | Description |
| :--- | :---: | :--- |
| `AdminSessionHours` | `12` | Operator Dashboard cookie session TTL |
| `AuthorizationCodeTtlSeconds` | `60` | Single-use OAuth authorization code lifetime |
| `ConsentRequestTtlSeconds` | `300` | Pending OAuth consent window on `/oauth/authorize` |
| `AccessTokenHours` | `24` | Issued `vlt_at_*` OAuth access token TTL |
| `RefreshTokenDays` | `30` | Rotating `vlt_rt_*` refresh token lifetime |
| `SecretRotationGraceMinutes` | `10` | Dual-secret grace period when rotating in `grace_10m` mode |

### RFC 9728 & RFC 8414 Discovery Endpoints {#oauth-discovery-endpoints}

Unauthenticated `/mcp` requests return `HTTP 401` with:

```text
WWW-Authenticate: Bearer resource_metadata="https://memory.yourdomain.com/.well-known/oauth-protected-resource"
```

Vaultra exposes three anonymous metadata endpoints for broad MCP client compatibility:

- `GET /.well-known/oauth-protected-resource` (RFC 9728 root)
- `GET /.well-known/oauth-protected-resource/mcp` (RFC 9728 resource-path variant)
- `GET /.well-known/oauth-authorization-server` (RFC 8414 declaring `/oauth/authorize`, `/oauth/token`, `/oauth/revoke`, `S256`, and `mcp:tools`)

### Redirect URI Allowlist & Secret Rotation {#redirect-uri-allowlist}

By default, `Vaultra.Auth.AllowedRedirectUriPatterns` permits only Google's hosted callback origins and loopback callbacks:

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

> **Warning:** If you integrate another hosted web OAuth client, add its exact origin pattern explicitly. Never add broad multi-tenant wildcards such as `https://*.googleusercontent.com/*`.

From **Dashboard → Auth & Connectors**, you can rotate the OAuth client secret in two modes:
- **`grace_10m` (default):** Keeps the previous secret valid for `SecretRotationGraceMinutes` (10 minutes) for zero-downtime connector updates.
- **`revoke_now`:** Invalidates the previous secret immediately.

## Static Bearer PATs & Rate Limiting {#static-bearer-pats}

For CLI tools, IDE extensions (Cursor, Windsurf, Antigravity, VS Code), and automation scripts, generate a Static Personal Access Token (`vlt_live_*`) in **Dashboard → Auth & Connectors**. The plaintext token is shown once at creation time; only its SHA-256 hash and short fingerprint are persisted.

- **Prefix Migration Support:** Add legacy prefixes alongside `vlt_live_` via `Vaultra__Auth__AcceptedPatPrefixes__0=vlt_live_` and `Vaultra__Auth__AcceptedPatPrefixes__1=cmm_live_`.
- **Per-IP Auth Rate Limiting:** `McpBearerAuthenticationHandler` enforces a cap of **20 failed Bearer authentication attempts per 60 seconds per client IP** *before* touching SQLite, returning `HTTP 429 Too Many Requests` with `Retry-After: 60` and recording a rate-limited sanitized audit entry (`mcp_auth_failed`).

## SecretGuard (15 Built-In Rules + Custom Prefixes) {#secret-guard}

Before any memory is embedded or persisted via `memory_store` or `POST /admin/api/memories`, **SecretGuard** scans **`content`**, **`namespace`**, **`repo_name`**, **`subdir`**, **`topic_key`**, every entry in **`tags`**, and every entry in **`links`**. If any rule matches (or if regex evaluation hits its 100 ms fail-closed timeout), the write is rejected with `SECRET_BLOCKED` (`HTTP 400`) and logged to the Audit Log.

The 15 built-in rules (with 1:1 parity in both the C# backend and Dashboard composer):

| # | Rule Name | Detects |
| :-: | :--- | :--- |
| 1 | `private_key_block` | PEM headers (`-----BEGIN ... PRIVATE KEY-----`) |
| 2 | `github_token` | `ghp_`, `gho_`, `ghu_`, `ghs_`, and `github_pat_` tokens |
| 3 | `gitlab_token` | `glpat-` personal access tokens |
| 4 | `openai_anthropic_key` | `sk-`, `sk-proj-`, and `sk-ant-` API keys |
| 5 | `stripe_key` | `sk_live_` and `rk_live_` live Stripe keys |
| 6 | `slack_token` | `xoxb-`, `xoxa-`, `xoxp-`, `xoxr-`, `xoxs-` tokens |
| 7 | `huggingface_token` | `hf_` access tokens |
| 8 | `npm_token` | `npm_` registry tokens |
| 9 | `aws_access_key` | `AKIA` and `ASIA` 20-character AWS access key IDs |
| 10 | `google_api_key` | `AIza` 39-character Google API keys |
| 11 | `mcp_internal_token` | Internal `vlt_*`, `cmm_*`, and `haspra_*` tokens |
| 12 | `inline_credential_assignment` | Inline `api_key=...`, `password=...`, `client_secret=...`, etc. |
| 13 | `bearer_token_header` | Raw `Authorization: Bearer ...` headers |
| 14 | `raw_jwt` | Three-segment `eyJ...` JSON Web Tokens |
| 15 | `url_credentials` | Embedded `https://user:pass@host` credentials |

In addition, SecretGuard dynamically blocks any custom token matching configured `Vaultra.Auth.TokenPrefix` or `Vaultra.Auth.AcceptedPatPrefixes` (`custom_token_prefix`).

## 4-Layer Guarded memory_forget {#memory-forget-guardrails}

AI agents cannot silently wipe your vault. Every `memory_forget` and `memory_forget_batch` call passes through four strict guards:

1. **Master Switch (`allow_remote_delete`):** Disabled (`OFF`) by default in SQLite `app_settings`. Remote MCP callers receive `REMOTE_DELETE_DISABLED` (`HTTP 403`) until you explicitly toggle it ON in the Dashboard. Local `--stdio` callers can optionally enable `Vaultra.AllowStdioDelete = true` in `vaultra.json`.
2. **Namespace & ID Validation:** Rejects `browse_only` targets (`NAMESPACE_BROWSE_ONLY`), empty/oversized ID lists (`1..50` for batch), control characters, `..` traversal, and non-UUID values when the active storage provider sets `RequiresUuidIds = true`.
3. **Existence Verification:** Confirms the target record(s) exist in the target namespace (`NOT_FOUND` if none match; partial batch matches report missing IDs in `not_found_ids`).
4. **Two-Step Confirmation:** Calling `memory_forget` or `memory_forget_batch` with `confirm: false` (default) returns `status: "confirmation_required"` and 240-character `document_preview` entries. Permanent deletion executes only when re-invoked with `confirm: true`.

## Obsidian VaultPathGuard {#obsidian-vault-path-guard}

Both Obsidian Mode A (Primary Store) and Mode B (One-Way Mirror) route every filesystem access through `VaultPathGuard`:

- **Canonical Root Resolution:** Resolves the configured vault root once and verifies every child path stays strictly inside it.
- **Traversal & UNC Rejection:** Blocks `..`, null bytes, rooted paths, and UNC (`\\server\share`) paths.
- **Symlink & Reparse-Point Barrier:** Walks every path segment below the vault root and rejects symlinks, junctions, and reparse points (fail-closed on unreadable entries).
- **Hidden Paths & Size Cap:** Ignores dot-prefixed directories/files (`.obsidian/`, `.git/`) and enforces a **2 MiB (`MaxMarkdownFileBytes`)** per-file limit to prevent memory exhaustion.

## Reverse Proxy Trust, CSRF & Dynamic SHA-256 CSP {#proxy-trust-headers-csp}

- **IP Anti-Spoofing (`DirectPeerLoopbackMiddleware`):** Runs *before* `UseForwardedHeaders` to record whether the direct TCP peer is loopback. Forwarded headers (`X-Forwarded-For`, `X-Forwarded-Proto`) are ignored unless `Vaultra__TrustProxyHeaders=true` **and** the direct TCP peer is loopback. `CF-Connecting-IP` is trusted only when `Vaultra__TrustCloudflareHeaders=true` as well.
- **Strict Origin & CSRF Protection:** All state-changing `/admin/api/*` requests require `IsSameOriginRequest` (checking `Sec-Fetch-Site`, `Origin`, and `Referer` against `PublicBaseUrl` or loopback). Streamable HTTP `/mcp` validates `Origin` whenever present (allowing absent `Origin` for non-browser CLI/desktop clients).
- **Cookie & Auth Headers:** Admin cookies use `HttpOnly`, `SameSite=Strict`, and `Secure` over HTTPS. `GET /oauth/authorize` sets `Referrer-Policy: same-origin`, and auth/admin endpoints enforce `Cache-Control: no-store`.
- **Dynamic SHA-256 CSP (`SecurityHeadersMiddleware`):** Computes exact `'sha256-...'` hashes of the built SvelteKit `index.html` bootstrap script on startup/change (zero `'unsafe-inline'` scripts), applies `default-src 'none'; frame-ancestors 'none'` on API/MCP routes, and sets `X-Content-Type-Options: nosniff`, `X-Frame-Options: DENY`, `Cross-Origin-Resource-Policy: same-origin`, and `Permissions-Policy`.

> **Security:** To report a vulnerability privately, use GitHub Security Advisories at `https://github.com/kevinap29/vaultra/security/advisories/new` instead of opening a public issue.
