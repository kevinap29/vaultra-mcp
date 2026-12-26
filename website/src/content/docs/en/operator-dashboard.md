---
slug: operator-dashboard
group: arch-sec
title: Operator Dashboard
lead: Manage memories, inspect storage and embedding health, approve live OAuth 2.1 consent requests, mint PATs, and stream real-time SSE audit logs from the embedded SvelteKit Operator Dashboard.
keywords:
  - operator dashboard
  - sveltekit
  - sse
  - audit log
  - explorer
  - snippets
headings:
  - id: accessing-the-dashboard
    text: Accessing & Securing the Operator Dashboard
    level: 2
  - id: live-sse-stream
    text: Real-Time SSE Event Stream (/admin/api/events)
    level: 2
  - id: five-tabs-tour
    text: Tour of the 5 Dashboard Tabs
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
    text: Admin REST API Reference
    level: 2
---

## Accessing & Securing the Operator Dashboard {#accessing-the-dashboard}

Vaultra MCP embeds a static **SvelteKit 3 / Svelte 5 / Tailwind CSS v4** Operator Console directly inside `wwwroot/` and serves it at `/dashboard` (for example `http://127.0.0.1:8100/dashboard` locally or `https://memory.yourdomain.com/dashboard` behind a reverse proxy).

Authentication and session controls:

- **Owner Passphrase:** Generate `Vaultra.Auth.OwnerPassphraseHash` with `vaultra hash-passphrase`. In `Production`, Dashboard login stays disabled until a valid PBKDF2-SHA256 hash is configured.
- **Session Cookie:** `POST /admin/api/auth/login` sets an `HttpOnly`, `SameSite=Strict` cookie (`vlt_admin_session`, `Secure` on HTTPS) valid for `Vaultra.Auth.AdminSessionHours` (default **12 hours**).
- **CSRF Guard:** Every `POST`, `PUT`, and `DELETE` call under `/admin/api/*` enforces `IsSameOriginRequest` (checking `Sec-Fetch-Site`, `Origin`, and `Referer`).
- **Dark & Light Theme:** Ships with the Obsidian Zinc + Vaultra Indigo + Archival Amber theme and instant dark/light toggling.

> **Note:** In `--stdio` mode, Kestrel does not bind an HTTP port and the Dashboard is not started. Run `vaultra --config vaultra.json` whenever you want the web console or remote `/mcp` endpoint active.

## Real-Time SSE Event Stream (/admin/api/events) {#live-sse-stream}

Once authenticated, the Dashboard opens a single Server-Sent Events stream at `GET /admin/api/events` powered by `SseEventHub`. Updates appear instantaneously across tabs without polling:

| Event Name | Emitted When |
| :--- | :--- |
| `connected` | Initial handshake (`retry: 3000`) confirms stream readiness |
| `memory_changed` | A memory is stored or deleted via MCP tools or Explorer |
| `oauth_consent_pending` | A new OAuth 2.1 client requests consent on `/oauth/authorize` |
| `oauth_consent_resolved` | Pending consent is approved or denied |
| `tokens_changed` | A Static PAT is created, an OAuth secret rotates, or any token is revoked |
| `settings_changed` | `allow_remote_delete` master switch changes |
| `mirror_synced` | One-way Obsidian mirror full sync finishes |
| `audit_entry` | Any MCP tool, OAuth, Admin, Mirror, or Denied/Error audit event is recorded |

Operational guardrails on `/admin/api/events`:

- **Bounded Concurrency:** Maximum **32 total subscribers** and **8 subscribers per admin session**; exceeding either cap returns `HTTP 429 Too Many Requests` (`too_many_streams`) before opening a stream.
- **Keepalive & Session Re-Verification:** Sends `: keepalive` every 15 seconds (`X-Accel-Buffering: no`) and re-verifies that the admin session is still active in SQLite every 4 ticks (60 seconds).
- **Instant Logout Revocation:** Calling `POST /admin/api/auth/logout` immediately cancels and disconnects all active SSE streams belonging to that session.

## Tour of the 5 Dashboard Tabs {#five-tabs-tour}

### 1. Overview {#tab-overview}

The **Overview** tab aggregates live operational telemetry from `GET /admin/api/overview`:

- **Health & Capacity Cards:** Active storage provider status, primary and total memory counts across namespaces, Control Plane SQLite status, embedding provider readiness, and current process memory (`WorkingSetMb`, `ManagedHeapMb`) compared against Linux cgroup v2 limits (`MemoryLimitMb`).
- **24-Hour Tool Traffic:** Breakdown of `memory_search`, `memory_store`, `memory_forget`, denied/blocked calls, average latency (ms), and error rate percentage.
- **Distribution & Top Repos:** Category distribution across `blueprint`, `decision`, `pattern`, `note`, `reference` (plus any custom categories) and the top 6 repositories by memory count.
- **Live Pending Consent Banner:** Whenever an OAuth 2.1 client (such as Gemini Web) initiates sign-in, an alert banner pops in via SSE so you can click **Approve** or **Deny** immediately.

### 2. Explorer {#tab-explorer}

The **Explorer** tab is a full read/write memory workbench backed by `/admin/api/memories`:

- **Namespace & Mode Switcher:** Inspect any namespace or Qdrant collection (secondary collections under `legacy-qdrant-flat` automatically display a `Browse Only` lock badge).
- **Multi-Mode Search:** Query using `auto`, `hybrid`, `semantic`, or `lexical` search modes, or leave the search bar blank to paginate chronologically (`newest`, `oldest`, `score_desc`, `repo_asc`). Filter by `category` and `repoName`.
- **Store Memory Composer:** Create or deduplicate-upsert records directly from the UI with real-time client + server **SecretGuard** validation, tags, `topic_key`, and `links`.
- **Markdown & Raw Payload Inspector:** Inspect rendered YAML frontmatter + `[[wikilinks]]` Markdown preview alongside raw provider payload metadata, or permanently remove stale entries via direct admin delete.

### 3. Providers & Setup {#tab-providers-setup}

The **Providers & Setup** tab summarizes your active storage, embedding, and mirror pipeline (`GET /admin/api/providers`) and provides ready-to-paste client configs (`GET /admin/api/setup/snippets`):

- **Capabilities Matrix:** Visual badges showing active `MemoryStoreCapabilities` (`Vector`, `FTS5`, `Hybrid RRF`, `Multi-Namespace`, `Markdown Source`, `Links`, `Legacy Compat`).
- **Embedding Preset Catalog:** Displays active model, dimensions, readiness, and built-in presets (`bge-small-en-v1.5`, `nomic-embed-text`, `gemini-embedding-001`, `text-embedding-3-small`, `none`).
- **One-Way Mirror Control:** Shows `Mirror.Obsidian` target path, last sync timestamp, synced count, and a **Sync Now** button (`POST /admin/api/providers/mirror/sync`).
- **6-Client One-Click Snippet Generator:** Pre-populated with your `Vaultra.PublicBaseUrl` and `TokenPrefix`:
  1. Claude Desktop (`--stdio`)
  2. Cursor (`--stdio`)
  3. Cursor / Windsurf (Remote HTTP + PAT)
  4. Antigravity IDE (Remote HTTP + PAT)
  5. Gemini Web (OAuth 2.1 Discovery Summary)
  6. Docker Compose starter snippet

### 4. Auth & Connectors {#tab-auth-connectors}

The **Auth & Connectors** tab centralizes OAuth 2.1, Static PAT lifecycle, and deletion safety:

- **OAuth 2.1 Connector Card:** Copy your **MCP Server URL** (`.../mcp`) and **Client ID** (`vlt_client_*`), inspect the current secret fingerprint, and click **Rotate Secret** in either **`grace_10m`** (10-minute dual-secret overlap) or **`revoke_now`** mode.
- **Pending Consent Queue:** Inspect `client_id`, `scope`, `redirect_uri`, `PKCE S256` challenge preview, and expiration countdown, then **Approve** or **Deny**.
- **Personal Access Tokens (`vlt_live_*`):** Mint labeled PATs with optional expiry days (plaintext displayed once), view `LastUsedUtc`, and revoke individual PATs or active OAuth refresh token families (`DELETE /admin/api/tokens/{id}`).
- **Remote Delete Master Switch (`allow_remote_delete`):** Persisted in SQLite `app_settings` (`OFF` by default). Controls whether remote MCP clients are allowed to execute `memory_forget` and `memory_forget_batch`.

### 5. Audit Log {#tab-audit-log}

The **Audit Log** tab streams live structured audit records (`GET /admin/api/audit-logs` + SSE `audit_entry`):

- Filter by free-text search (`q`), category (`MCP Tools`, `OAuth`, `Admin`, `Mirror`, `Denied/Error`), and sort order (`newest`, `oldest`, `latency_desc`, `latency_asc`).
- Export the current filtered view to a local JSON Lines file (`vaultra-audit-<date>.jsonl`) for offline review.
- Automatic retention cleanup runs hourly via `ControlPlaneCleanupService` (`AuditLogRetentionDays = 30`, `AuditLogMaxRows = 100000`).

## Admin REST API Reference {#admin-api-reference}

All endpoints under `/admin/api/*` (except `/admin/api/auth/*`) require a valid `vlt_admin_session` cookie and emit `Cache-Control: no-store` and `X-Content-Type-Options: nosniff`.

| Method & Path | Purpose |
| :--- | :--- |
| `GET /healthz` | Anonymous health probe (control plane, storage, embedding, mirror, version) |
| `POST /admin/api/auth/login` | Validate Owner Passphrase and issue `vlt_admin_session` cookie |
| `POST /admin/api/auth/logout` | Revoke admin session, disconnect SSE streams, and clear cookie |
| `GET /admin/api/auth/me` | Check session status, expiry, and running `AppVersion` |
| `GET /admin/api/events` | Authenticated SSE live event stream |
| `GET /admin/api/overview` | Dashboard KPIs, memory usage, 24h traffic, distributions, pending approvals |
| `GET /admin/api/namespaces` | List active namespaces (`GET /admin/api/collections` backward-compat alias) |
| `GET /admin/api/memories` | Search or browse memories with `namespace`, `q`, `searchMode`, `category`, `repoName`, `limit`, `offset`, `sort` |
| `POST /admin/api/memories` | Store/upsert memory (SecretGuard enforced) |
| `DELETE /admin/api/memories/{id}` | Direct operator deletion of a memory record |
| `GET /admin/api/providers` | Active storage, embedding, mirror summary & preset catalog |
| `POST /admin/api/providers/mirror/sync` | Trigger full one-way Obsidian mirror reconciliation |
| `GET /admin/api/setup/snippets` | Generate 6 ready-to-copy client configuration snippets |
| `GET /admin/api/oauth/connector` | Inspect OAuth 2.1 client metadata, prefixes, and pending consents |
| `POST /admin/api/oauth/rotate-secret` | Rotate OAuth client secret (`grace_10m` or `revoke_now`) |
| `POST /admin/api/oauth/requests/{id}/approve` | Approve pending OAuth consent request |
| `POST /admin/api/oauth/requests/{id}/deny` | Deny pending OAuth consent request |
| `PUT /admin/api/settings/remote-delete` | Toggle `allow_remote_delete` master switch |
| `GET /admin/api/tokens` | List active/revoked OAuth token families and Static PATs |
| `POST /admin/api/tokens/pat` | Create a new Static Bearer PAT (`vlt_live_*`) |
| `DELETE /admin/api/tokens/{id}` | Revoke a PAT or OAuth refresh token family |
| `GET /admin/api/audit-logs` | Query structured audit logs (`q`, `category`, `limit`, `sort`) |
