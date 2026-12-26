<p align="center">
  <img src="frontend/static/favicon.svg" alt="Vaultra MCP — Constellation V Logo" width="72" height="72" />
</p>

<h1 align="center">Vaultra MCP</h1>

<p align="center">
  <strong>Pluggable, Local-First Memory Vault for AI Agents.</strong><br/>
  Zero-dependency SQLite Hybrid Search · Qdrant · Obsidian Markdown Vault · Dual <code>--stdio</code> &amp; Streamable HTTP · Built-in OAuth 2.1 + Operator Dashboard
</p>

<p align="center">
  <strong>English</strong> · <a href="README.id.md">Bahasa Indonesia</a> · <a href="https://kevinap29.github.io/vaultra/">Docs Website</a> · <a href="https://kevinap29.github.io/vaultra/changelog/">Changelog</a> · <a href="https://kevinap29.github.io/vaultra/demo/">Live Demo</a>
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
    <img src="website/static/og-image.png" alt="Vaultra MCP — Pluggable Local-First Memory Vault & Operator Dashboard" width="760" />
  </a>
</p>

---

## Why Vaultra MCP?

Most AI agent memory servers lock you into a single vector database, require heavy cloud infrastructure, or force you to choose between **human-readable notes** and **semantic agent search**.

**Vaultra MCP** lets you pick your storage backend, embedding engine, and transport mode via clean configuration — while shipping production-grade **OAuth 2.1 + PKCE (`S256`)**, **SecretGuard**, **hybrid RRF search**, and a live **Operator Dashboard** in a single RAM-efficient binary (tuned for 2 GB VPS and local laptops alike).

### Highlights
- **Pluggable Storage (`IMemoryStore`):**
  - **`sqlite`** *(Default — Zero Dependency)*: Embedded SQLite WAL + FTS5 BM25 + float32 vector cosine + Hybrid RRF + `memory_links`. Runs out of the box with zero external containers.
  - **`qdrant`**: Production Qdrant REST backend supporting both `standard` mode and **`legacy-qdrant-flat`** compatibility (`agent_hub_memory` unnamed 384d Cosine + RFC 4122 UUIDv5 + automatic `browse_only` for secondary collections).
  - **`obsidian`** *(Mode A — Primary Store)*: Markdown `.md` files with YAML frontmatter & `[[wikilinks]]` as the single source of truth, backed by an incremental SHA-256 SQLite sidecar index (FTS5 + vector cache) and file watcher.
- **Optional One-Way Mirror (`IMemoryMirror`):**
  - **`obsidian`** *(Mode B — One-Way Projection)*: Keep **Qdrant** or **SQLite** as primary store while automatically projecting every memory into clean `.md` notes + `[[wikilinks]]` for Obsidian Graph View / Git / Syncthing — zero two-way sync conflict nightmares.
- **Pluggable Embeddings (`IEmbeddingProvider` with `Document` / `Query` purpose):**
  - **`none`** *(Default instant start)*: Pure lexical FTS5/BM25 — zero models, zero API keys.
  - **`onnx`**: Offline local INT8 (`BAAI/bge-small-en-v1.5`, CLS pooling + L2 norm, serialized `SemaphoreSlim(1,1)`, `EnableCpuMemArena=false`, Linux `malloc_trim(0)`).
  - **`ollama`**: Local Ollama `/api/embed` (e.g. `nomic-embed-text`).
  - **`openai`**: Any OpenAI-compatible `/embeddings` endpoint (OpenAI, OpenRouter, LM Studio, vLLM, LiteLLM, Jina, Together).
  - **`gemini`**: Google Gemini API (`embedContent` with `RETRIEVAL_DOCUMENT` / `RETRIEVAL_QUERY` and `x-goog-api-key` header).
- **Dual MCP Transport:**
  - **Local `--stdio`:** Drop directly into Claude Desktop, Cursor, Windsurf, or Antigravity with zero OAuth setup (all logs strictly routed to `stderr`).
  - **Remote Streamable HTTP (`/mcp`) + Operator Dashboard:** Built-in OAuth 2.1 + PKCE (`S256`), Dual RFC 9728 + RFC 8414 discovery, Static Bearer PATs (`vlt_live_*` + opt-in legacy prefixes like `cmm_live_*`), real-time SSE, Audit Terminal, and One-Click Client Config Generator.
- **Security by Default:**
  - **SecretGuard** blocks API keys, private keys, bearer headers, and internal tokens *before* embedding or storage.
  - **4-Layer Guarded `memory_forget` & `memory_forget_batch`:** Master `allow_remote_delete` switch (default `OFF`), ID validation, existence check, `browse_only` guard, and mandatory two-step `confirm = true` preview.
  - Dynamic SHA-256 CSP, `SameSite=Strict` cookies, `IsSameOriginRequest` CSRF guard, `DirectPeerLoopbackMiddleware` IP anti-spoofing, SHA-256 token hashing only, and zero raw exception message leaks.

---

## Quick Start

### 1. One-Liner CLI Install & Zero-Dep Start (No .NET SDK Needed)

**Windows (PowerShell):**
```powershell
irm https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.ps1 | iex
```

**macOS / Linux:**
```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
```

Then initialize and start:

```bash
# Generate starter vaultra.json (default: sqlite + none/FTS5)
vaultra init --provider sqlite --embedding none

# Generate an owner passphrase hash interactively (avoids shell history exposure)
vaultra hash-passphrase
# Or pipe via stdin for automation:
# printf '%s' "$PASSPHRASE" | vaultra hash-passphrase --stdin

# Run health & config diagnostics
vaultra doctor

# Start HTTP server + Operator Dashboard (http://127.0.0.1:8100/dashboard)
vaultra
```

Want local offline semantic search too? Download the SHA-256 verified ONNX model in one command:

```bash
vaultra init --provider sqlite --embedding onnx --force
vaultra download-model --preset bge-small-en-v1.5
```

Keep Vaultra up to date anytime:
```bash
vaultra update --check
vaultra update
```

### 2. Local `--stdio` Mode (Claude Desktop / Cursor / Antigravity)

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

> All server diagnostics are written strictly to `stderr` in `--stdio` mode so `stdout` stays clean JSON-RPC.

### 3. Docker Compose (Profiles: `sqlite` default · `qdrant` · `ollama`)

```bash
cp deploy/env.example deploy/.env
# Edit deploy/.env with Vaultra__Auth__OwnerPassphraseHash

# Default zero-dep SQLite profile:
docker compose -f deploy/docker-compose.yml up -d

# With Qdrant vector DB:
docker compose -f deploy/docker-compose.yml --profile qdrant up -d

# With Ollama local embeddings:
docker compose -f deploy/docker-compose.yml --profile ollama up -d
```

> **Note on Docker Image Tags (`:latest` vs Pinned Versions):**
> - In `deploy/docker-compose.yml`, the optional `ollama` profile uses `ollama/ollama:latest` so local developers immediately get support for newly released embedding models, and the Dashboard starter snippet displays `ghcr.io/kevinap29/vaultra:latest` for zero-friction onboarding.
> - For **production deployments**, always pin immutable semver tags (for example `ghcr.io/kevinap29/vaultra:1.0.2`, `qdrant/qdrant:v1.21.0`, or a specific `ollama/ollama:<version>` / `@sha256:...` digest) to guarantee reproducible rollouts.

> Need full step-by-step instructions for **Prebuilt Binaries (Windows/macOS/Linux)**, **Docker**, **Build from Source**, **Ubuntu VPS (`systemd`)**, and **connecting Claude Desktop / Cursor / Antigravity / Gemini Web / Obsidian**? Read the complete [Installation Guide](docs/INSTALLATION.md) ([Panduan Instalasi Bahasa Indonesia](docs/INSTALLATION.id.md)).

---

## MCP Tools (9 Tools · JSON Schema 2020-12 + `outputSchema`)

All 9 tools expose MCP annotations (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`), formal JSON Schema 2020-12 input constraints, typed `outputSchema`, and dual `StructuredContent` + JSON text responses.

| Tool | Purpose | Key Guardrails |
| :--- | :--- | :--- |
| **`memory_search`** | Hybrid RRF, semantic vector, or lexical FTS5 recall (`query`, `category`, `repo_name`, `include_global`, `namespace`, `search_mode`, `limit`, `min_score`). | Read-only; graceful FTS5 fallback on SQLite/Obsidian when embeddings are disabled or unavailable. |
| **`memory_store`** | Store or deterministically deduplicate-upsert via RFC 4122 UUIDv5 (`content`, `category`, `repo_name`, `subdir`, `tags`, `topic_key`, `links`, `namespace`). | **SecretGuard** runs before embedding/write; rejects `browse_only`; triggers optional one-way Obsidian mirror. |
| **`memory_list`** | Paginated enumeration/browsing without requiring a search query (`namespace`, `category`, `repo_name`, `include_global`, `query`, `sort`, `limit`, `offset`). | Read-only; cursor pagination (`next_offset`) with `newest`, `oldest`, and `repo_asc` sorting. |
| **`memory_get`** | Exact single-record lookup by `point_id` with full metadata (`subdir`, `tags`, `links`, `topic_key`, `source_path`). | Read-only; returns `NOT_FOUND` for unknown IDs. |
| **`memory_forget`** | Guarded single-record deletion (`point_id`, `confirm`, `namespace`). | Requires `allow_remote_delete = true` (default `OFF`) + `browse_only` guard + two-step `confirm = true` preview. |
| **`memory_forget_batch`** | Guarded bulk deletion for `1..50` `point_ids` (`point_ids`, `confirm`, `namespace`). | Same 4-layer guard (`confirmation_required` preview -> `deleted`); prunes Obsidian mirror while protecting human notes. |
| **`memory_namespaces`** | List all namespaces/collections (with `mode`, `writable`, `count`, vector metadata) or inspect a single `namespace`. | Read-only; safe for agents to discover available vaults/collections. |
| **`memory_namespace_create`** | Idempotently create or ensure a named namespace (`namespace`). | Validated via regex + **SecretGuard**; rejects `browse_only` overrides. |
| **`memory_status`** | Read-only discovery returning `version`, active storage/embedding provider, `search_modes`, `default_namespace`, `allowed_categories`, `mirror_enabled`, `delete_enabled`, and `capabilities`. | Safe for agents to inspect server capabilities before storing, querying, or deleting. |

---

## CLI Reference

```text
vaultra [--config <path>]                  Start HTTP + Operator Dashboard + /mcp server
vaultra --stdio [--config <path>]          Start local stdio MCP server (logs strictly to stderr)
vaultra init [options]                     Generate vaultra.json (--provider, --embedding, --output, --force)
vaultra hash-passphrase [--stdin]          Generate PBKDF2-SHA256 OwnerPassphraseHash (interactive prompt or stdin)
vaultra doctor [--config <path>]           Diagnose control plane, storage, embedding, mirror & memory limit
vaultra download-model [options]           Download & SHA-256 verify ONNX model (--preset, --dir, --force)
vaultra mirror-sync [--namespace <ns>]     Run full one-way Obsidian/Markdown mirror sync
vaultra update [--check] [--version <tag>] Self-update binary + migrations from GitHub Releases (SHA-256 verified)
```

---

## Architecture & Build From Source

### Solution Structure
- `src/VaultraMcp.Abstractions` — Public plugin interfaces (`IMemoryStore`, `IMemoryMirror`, `IEmbeddingProvider`)
- `src/VaultraMcp.Core` — Vertical Slice handlers, `IMediator`, `SecretGuard`, `UuidV5Helper`, `MarkdownMemoryCodec`, `HybridRrfRanker`, OAuth 2.1, Audit, SSE, MCP tools
- `src/VaultraMcp.Providers.{Sqlite,Qdrant,Obsidian}` — Modular storage & mirror implementations
- `src/VaultraMcp.Embeddings.{Onnx,Http}` — Local ONNX INT8 & HTTP/Lexical embedding providers
- `src/VaultraMcp.Server` — Unified HTTP + Dashboard + `--stdio` + CLI host (`vaultra`)
- `frontend/` — SvelteKit 3 / Svelte 5 / Tailwind CSS v4 static Operator Console (`wwwroot/`)
- `website/` — Bilingual Docs, Changelog & Interactive Demo website (`https://kevinap29.github.io/vaultra/`)
- `scripts/` — SHA-256 verified one-liner installers (`install.ps1`, `install.sh`)
- `db/migrations/` — Strict DB-First SQLite WAL schemas (`001_init_control_plane.sql`, `002_init_sqlite_store.sql`, `003_init_obsidian_sidecar.sql`)

### Prerequisites & Commands
- `.NET 10 SDK` (`10.0.404`+, see `global.json`)
- `Node.js 22+`

```powershell
# 1. Build static Operator Dashboard -> src/VaultraMcp.Server/wwwroot/
npm --prefix frontend ci
npm --prefix frontend run check
npm --prefix frontend run build

# 2. Build & run full test suite (Release)
dotnet build VaultraMcp.slnx -c Release
dotnet test VaultraMcp.slnx -c Release --no-build
```

---

## Documentation & Directory
- [Glama MCP Server Listing](https://glama.ai/mcp/servers/kevinap29/vaultra) — browse Vaultra's MCP tools, check its quality score, or test it online with [Glama MCP Inspector](https://glama.ai/mcp/inspector)
- [Documentation Website & Interactive Demo](https://kevinap29.github.io/vaultra/)
- [Changelog](CHANGELOG.md) ([Web Changelog](https://kevinap29.github.io/vaultra/changelog/))
- [Step-by-Step Installation Guide (EN)](docs/INSTALLATION.md) · [Panduan Instalasi (ID)](docs/INSTALLATION.id.md)
- [README Bahasa Indonesia](README.id.md)
- [Provider & Plugin Configuration Guide](docs/PROVIDERS.md)
- [Migrating from Central Memory MCP (`agent_hub_memory`)](docs/MIGRATION-FROM-CENTRAL-MEMORY.md)
- [Security Policy](SECURITY.md)
- [Contributing Guide](CONTRIBUTING.md)
- [Repository Guidelines (`AGENTS.md`)](AGENTS.md)

## Support & Sponsor

**Vaultra MCP** is 100% free and open-source under the [Apache License 2.0](LICENSE). Your sponsorship directly funds:
- **Dev Hardware Goal:** Upgrading to a new development laptop for building, compiling, and cross-platform testing open-source MCP & AI agent tools (**Vaultra**, **Haspra**, and upcoming projects).
- **Binary Signing & Distribution:** Windows Code Signing & Apple Developer Notarization so local binaries run without OS warnings.
- **New Community Providers:** Accelerating `pgvector`, `Chroma`, `Voyage AI`, and `Cohere` plugins.

| Channel | Best For | Link |
| :--- | :--- | :--- |
| **GitHub Sponsors** | Monthly or one-time (with GitHub corporate invoicing) | [github.com/sponsors/kevinap29](https://github.com/sponsors/kevinap29) |
| **Ko-fi** | Global one-time support (PayPal / Cards) | [ko-fi.com/kevinap29](https://ko-fi.com/kevinap29) |
| **Trakteer** | Indonesia local support (QRIS / GoPay / OVO / DANA) | [trakteer.id/kevinap29](https://trakteer.id/kevinap29) |

> **Need a custom `IMemoryStore` plugin or team deployment support?** Reach out via [GitHub Discussions](https://github.com/kevinap29/vaultra/discussions) or [mainapidev.web.id](https://mainapidev.web.id).

## License

Released under the [Apache License 2.0](LICENSE). See [NOTICE](NOTICE) for attribution details.
