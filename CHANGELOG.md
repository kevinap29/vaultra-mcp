# Changelog

All notable changes to **Vaultra MCP** will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Planned (v1.1 Roadmap)
- PostgreSQL (`pgvector`) storage provider (`VaultraMcp.Providers.PgVector`)
- Chroma REST storage provider (`VaultraMcp.Providers.Chroma`)
- Voyage AI & Cohere embedding adapters
- Optional Notion & Knowledge Graph backend plugins

## [1.0.2] - 2026-12-26

### Added
- **Full MCP Lifecycle Coverage (9 MCP Tools — up from 4):**
  - **`memory_list`** *(ReadOnly, Idempotent)*: Paginated enumeration/browsing (`limit` `1..100`, cursor `offset`, `sort: newest | oldest | repo_asc`, filters `namespace`, `category`, `repo_name`, `include_global`, `query`) reusing `IMemoryStore.BrowseAsync`.
  - **`memory_get`** *(ReadOnly, Idempotent)*: Exact single-record lookup by `point_id` with full metadata (`subdir`, `tags`, `links`, `topic_key`, `source_path`).
  - **`memory_forget_batch`** *(Destructive, Idempotent)*: 4-layer guarded bulk deletion for `1..50` `point_ids` (`allow_remote_delete` / `AllowStdioDelete`, `browse_only` guard, ID validation & deduplication, two-step `confirm=false` preview returning `confirmation_required` -> `confirm=true` deletion, plus Obsidian Mode B mirror sync via `OnDeletedManyAsync` preserving human notes).
  - **`memory_namespaces`** *(ReadOnly, Idempotent)*: List all namespaces/collections with `mode`, `writable`, `count`, vector metadata, and status, or inspect a single namespace by name.
  - **`memory_namespace_create`** *(Idempotent)*: Idempotently create/ensure isolated namespaces (`created` | `exists`) with `SecretGuard` scanning, regex validation, and `browse_only` protection.
- **Formal JSON Schema 2020-12 & MCP `outputSchema` / `StructuredContent`:**
  - All 9 MCP tools emit formal JSON Schema 2020-12 input constraints (`enum`, `minimum`/`maximum`, `minLength`/`maxLength`, `minItems`/`maxItems`) via shared `VaultraMcpSchemaOptions` (`AIJsonSchemaCreateOptions.TransformSchemaNode`) on both Streamable HTTP `/mcp` and local `--stdio`.
  - All 9 MCP tools advertise typed `outputSchema` (`UseStructuredContent = true`, `OutputSchemaType`) and return both `StructuredContent` and backward-compatible JSON `TextContentBlock`.
  - `memory_status` now includes `delete_enabled` reflecting active caller delete permission (`allow_remote_delete` or stdio `AllowStdioDelete`).
- **Storage & Mirror Batch Deletion Contracts:** Added `IMemoryStore.DeleteManyAsync` (`sqlite` single `BEGIN IMMEDIATE` transaction + `memory_links`/FTS5 sync, `qdrant` batch `points/delete` + `browse_only` fail-closed guard, `obsidian` `_syncLock` + `VaultPathGuard`) and `IMemoryMirror.OnDeletedManyAsync` (single-pass managed-frontmatter guard). Test suite expanded to **85/85 passing**.

### Fixed
- **Linux / macOS Installer & Self-Updater Tar Root Entry (`.`):** Fixed `scripts/install.sh` (Python `tarfile` and POSIX `awk` fallback), `scripts/install.ps1`, and `SelfUpdateCommand` (`vaultra update`) rejecting valid GNU/BSD `.tar.gz` bundles containing a leading root directory entry `.` (`invalid path segment in '.'`). Directory root entries `.` / `./` are skipped cleanly while non-directory `.`, nested `./` segments, `..` traversal, symlinks, and reserved names remain strictly blocked.

## [1.0.1] - 2026-12-26

### Added
- **MCP Tool Annotations & Rich TDQS Descriptions:** Added MCP `ReadOnly`, `Destructive`, `Idempotent`, and `OpenWorld` annotations, detailed tool/parameter descriptions, and `ListToolsAsync` assertions for all MCP tools.
- **CodeQL SAST Workflow & Glama.ai Ownership:** Added `.github/workflows/codeql.yml` for automated C#/JS/TS static security analysis, `glama.json` verified ownership, Glama MCP score badge/backlink, and GitHub Sponsors support UI & README preview.

### Changed
- **Dependency & Community Maintenance:** Updated `FluentValidation` and GitHub Actions (`setup-dotnet`, `upload-artifact`, `download-artifact`, `configure-pages`, `deploy-pages`), added canonical Apache-2.0 `LICENSE`, issue/PR templates, and Dependabot SemVer-major ignore rules.

## [1.0.0] - 2026-12-25

### Added
- **Modular Plugin Architecture (`VaultraMcp.Abstractions`):** Public zero-framework contracts (`IMemoryStore`, `IMemoryMirror`, `IEmbeddingProvider` with `EmbeddingPurpose.Document | Query`, `MemoryStoreCapabilities`).
- **Pluggable Storage Providers (`IMemoryStore`):**
  - **`sqlite`** *(Default — Zero Dependency)*: SQLite WAL + FTS5 BM25 + float32 BLOB cosine vector + Hybrid Reciprocal Rank Fusion (RRF) + `memory_links` (`db/migrations/002_init_sqlite_store.sql`).
  - **`qdrant`**: Qdrant REST backend supporting `standard` and **`legacy-qdrant-flat`** (`agent_hub_memory` unnamed 384d Cosine, RFC 4122 UUIDv5 dedup, secondary `browse_only` collections).
  - **`obsidian`** *(Mode A — Primary Store)*: Markdown `.md` files with YAML frontmatter and `[[wikilinks]]` as source of truth, backed by an incremental SHA-256 SQLite sidecar index (`db/migrations/003_init_obsidian_sidecar.sql`), `FileSystemWatcher`, and `VaultPathGuard`.
- **Optional One-Way Mirror (`IMemoryMirror`):**
  - **`obsidian`** *(Mode B — One-Way Projection)* sharing `MarkdownMemoryCodec` with `IDisposable` locking and strict managed-frontmatter protection (`id:` + `stored_by:`/`stored_at:`) so human Zettelkasten/Templater notes are never pruned.
- **Pluggable Embedding Providers (`IEmbeddingProvider`):**
  - **`none`** (lexical FTS5 instant start), **`onnx`** (local INT8 `BAAI/bge-small-en-v1.5`, `EnableCpuMemArena=false`, `EnableMemoryPattern=false`, `SemaphoreSlim(1,1)`, Linux `libc!malloc_trim(0)`), **`ollama`** (`/api/embed`), **`openai`** (OpenAI-compatible `/embeddings`), and **`gemini`** (`embedContent` with `RETRIEVAL_DOCUMENT`/`RETRIEVAL_QUERY` and `x-goog-api-key` header).
- **Dual MCP Transport & Friendly CLI (`vaultra`):**
  - Stateless Streamable HTTP (`/mcp`) + local **`--stdio`** transport (all logs strictly routed to `stderr`).
  - CLI subcommands: `init`, `hash-passphrase`, `doctor`, `download-model` (HTTPS + pinned SHA-256), `mirror-sync`, `update` (self-updater with fail-closed `SHA256SUMS.txt` verification), and `--version`.
  - One-liner cross-platform CLI installers (`scripts/install.ps1` for Windows and `scripts/install.sh` for Linux/macOS) with fail-closed SHA-256 verification and automatic `db/migrations/*.sql` bundling.
  - 4 MCP Tools: `memory_search`, `memory_store`, `memory_forget`, `memory_status`.
- **Security & Built-in OAuth 2.1:**
  - OAuth 2.1 Authorization Code + PKCE (`S256`), Dual RFC 9728 + RFC 8414 discovery, `client_secret_basic` (`Uri.UnescapeDataString`) & `client_secret_post`, rotating refresh token families (`BEGIN IMMEDIATE`), narrowed Option A `AllowedRedirectUriPatterns` with canonicalized redirect URI persistence, Static Bearer PAT (`vlt_live_*` + configurable `AcceptedPatPrefixes` e.g. `cmm_live_*`), and per-IP rate limiting + sanitized failure auditing on `/mcp` Bearer auth.
  - `SecretGuard` (15 built-in rules + custom `Auth.TokenPrefix`, 1:1 parity across backend & dashboard) scanning `Content`, `TopicKey`, `Tags`, `Links`, `Namespace`, `RepoName`, and `Subdir` before embed/upsert; input validation bounds; 4-layer guarded `memory_forget`; symlink/reparse-point & 2 MiB file-size guards in Obsidian `VaultPathGuard`; `AllowAutoRedirect = false` on all outbound HTTP provider clients; `DirectPeerLoopbackMiddleware` with fail-closed `IsSameOriginRequest` & `/mcp` `Origin` validation; SSE `/admin/api/events` logout revocation, expiry checks & subscriber caps; hourly `ControlPlaneCleanupService`; interactive masked/`--stdin` `hash-passphrase`; dynamic SHA-256 CSP, `Referrer-Policy: same-origin`, `Cache-Control: no-store` on auth endpoints, and zero raw `ex.Message` leaks.
- **Operator Dashboard (`frontend/` — SvelteKit 3.7 / Svelte 5.63 / Tailwind v4):**
  - **Vaultra MCP** identity with **Constellation V (`V3`)** logo, Obsidian Zinc + Indigo + Archival Amber palette, dark/light mode, live version display, SSE `/admin/api/events`, and 5 tabs (`Overview`, `Explorer`, `Providers & Setup` with 6-client snippet generator, `Auth & Connectors`, `Audit Log`).
- **Open-Source Packaging, Docs Website & Bilingual Docs:**
  - Hardened 3-stage `deploy/Dockerfile` (read-only `/app` binaries, writable data/models/vault), `deploy/docker-compose.yml` (`cap_drop: [ALL]`, `no-new-privileges:true`, `sqlite` / `qdrant` / `ollama` profiles), `deploy/systemd/vaultra.service`, SHA-pinned `.github/workflows/{ci,release,pages}.yml` (with Gitleaks secret scanning, NuGet/npm vulnerability checks & GitHub Pages deployment), `.github/FUNDING.yml`, `SECURITY.md`, Apache-2.0 License, bilingual Docs & Changelog Website (`website/`), bilingual `README.md` / `README.id.md`, and step-by-step `docs/INSTALLATION.md` / `docs/INSTALLATION.id.md`.

[Unreleased]: https://github.com/kevinap29/vaultra/compare/v1.0.2...HEAD
[1.0.2]: https://github.com/kevinap29/vaultra/compare/v1.0.1...v1.0.2
[1.0.1]: https://github.com/kevinap29/vaultra/compare/v1.0.0...v1.0.1
[1.0.0]: https://github.com/kevinap29/vaultra/releases/tag/v1.0.0
