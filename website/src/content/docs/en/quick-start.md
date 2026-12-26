---
slug: quick-start
group: getting-started
title: Quick Start
lead: Install Vaultra MCP in seconds and launch a local-first AI agent memory vault with SQLite Hybrid Search, local ONNX embeddings, or stdio transport.
keywords:
  - vaultra
  - quick start
  - install
  - sqlite
  - stdio
  - onnx
headings:
  - id: what-is-vaultra
    text: What Is Vaultra MCP?
    level: 2
  - id: step-1-install-vaultra
    text: Step 1 — Install the Vaultra CLI
    level: 2
  - id: step-2-initialize-and-run
    text: Step 2 — Initialize Configuration and Start
    level: 2
  - id: step-3-enable-offline-onnx
    text: Step 3 — Enable Offline ONNX Semantic Search (Optional)
    level: 2
  - id: step-4-choose-transport
    text: Step 4 — Connect via Local stdio or Streamable HTTP
    level: 2
  - id: local-stdio-mode
    text: Local stdio Mode (Zero OAuth)
    level: 3
  - id: remote-http-dashboard
    text: Streamable HTTP and Operator Dashboard
    level: 3
  - id: step-5-verify-health
    text: Step 5 — Verify Health and Run Your First Tool Call
    level: 2
  - id: next-steps
    text: Next Steps
    level: 2
---

## What Is Vaultra MCP? {#what-is-vaultra}

**Vaultra MCP** is a pluggable, local-first memory vault for AI agents built on **.NET 10** and the official **Model Context Protocol (MCP) 1.4.2** SDK. It ships as a single, RAM-efficient binary (`vaultra`) that runs comfortably on a developer laptop or a 2 GB Linux VPS.

Instead of locking you into one vector database or forcing a trade-off between human-readable notes and semantic search, Vaultra MCP decouples three layers:

- **Storage (`IMemoryStore`):** Zero-dependency **SQLite** (WAL + FTS5 BM25 + float32 cosine + Hybrid RRF), **Qdrant** (`standard` and `legacy-qdrant-flat`), or an **Obsidian Markdown Vault** (Mode A Primary Store).
- **One-Way Mirror (`IMemoryMirror`):** Optional one-way projection from SQLite or Qdrant into Obsidian `.md` notes with YAML frontmatter and `[[wikilinks]]` (Mode B).
- **Embeddings (`IEmbeddingProvider`):** Instant lexical-only (`none`), offline INT8 **ONNX** (`BAAI/bge-small-en-v1.5`), local **Ollama**, any **OpenAI-compatible** API, or **Google Gemini**.

## Step 1 — Install the Vaultra CLI {#step-1-install-vaultra}

No `.NET SDK` or `Node.js` is required for prebuilt binaries. Both official one-liner installers download the latest GitHub Release from `https://github.com/kevinap29/vaultra`, verify `SHA256SUMS.txt` fail-closed, and bundle `db/migrations/*.sql` alongside the `vaultra` binary.

**Windows (PowerShell):**

```powershell
irm https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.ps1 | iex
```

This installs `vaultra.exe` and `db\migrations\*.sql` to `%LOCALAPPDATA%\Vaultra\bin` and adds the directory to your User `PATH`.

**macOS / Linux:**

```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
```

This installs `vaultra` and `db/migrations/*.sql` to `~/.local/share/vaultra/bin` and creates an `exec` wrapper at `~/.local/bin/vaultra`.

Verify the installation in a new terminal:

```bash
vaultra --version
```

```text
vaultra v1.0.2
```

> **Tip:** Prefer containers? Skip the local binary and jump to the Docker Compose profiles in [Installation, Self-Update & VPS](../installation-update/).

## Step 2 — Initialize Configuration and Start {#step-2-initialize-and-run}

Generate a starter `vaultra.json` using the zero-dependency SQLite + FTS5 lexical profile, hash your Operator Dashboard passphrase, and verify your environment:

```bash
# 1. Create starter vaultra.json (storage=sqlite, embedding=none)
vaultra init --provider sqlite --embedding none

# 2. Generate a PBKDF2-SHA256 owner passphrase hash (interactive masked prompt)
vaultra hash-passphrase

# Or pipe via stdin for scripts/CI (avoids shell history exposure):
# printf '%s' "$OWNER_PASSPHRASE" | vaultra hash-passphrase --stdin
```

Copy the resulting `pbkdf2-sha256$...` hash into `Vaultra.Auth.OwnerPassphraseHash` inside `vaultra.json` (or export it via `Vaultra__Auth__OwnerPassphraseHash`).

> **Security:** Never pass your raw passphrase as a positional command-line argument; positional arguments appear in shell history and process lists. Always use the interactive prompt or `--stdin`.

Run `vaultra doctor` to confirm that SQLite WAL migrations, storage, embedding, and auth configuration are healthy:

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

Start the HTTP server, Streamable HTTP `/mcp` endpoint, and embedded Operator Dashboard:

```bash
vaultra --config vaultra.json
```

Open `http://127.0.0.1:8100/dashboard` in your browser and sign in with your Owner Passphrase.

## Step 3 — Enable Offline ONNX Semantic Search (Optional) {#step-3-enable-offline-onnx}

Out of the box, `--embedding none` gives you fast SQLite FTS5 BM25 full-text search with zero model downloads. To unlock **Hybrid Reciprocal Rank Fusion (RRF)** combining FTS5 lexical recall with 384-dimensional offline vector similarity, switch to the `onnx` provider and download the SHA-256 verified INT8 `BAAI/bge-small-en-v1.5` model:

```bash
vaultra init --provider sqlite --embedding onnx --force
vaultra download-model --preset bge-small-en-v1.5
vaultra doctor --config vaultra.json
```

`vaultra download-model` downloads `model_optimized.onnx` and `vocab.txt` over HTTPS into `models/bge-small-en-v1.5-onnx-q/` and verifies both files against pinned SHA-256 digests before moving them into place.

> **Note:** On SQLite and Obsidian storage providers, if an embedding engine is temporarily unavailable, `memory_search` in `auto` or `hybrid` mode gracefully degrades to FTS5 lexical search rather than failing your agent workflow.

## Step 4 — Connect via Local stdio or Streamable HTTP {#step-4-choose-transport}

Vaultra MCP supports two transports from the same binary:

| Mode | Best For | Authentication | Logs |
| :--- | :--- | :--- | :--- |
| **`--stdio`** | Local desktop IDEs (Claude Desktop, Cursor, Windsurf, Codex) | Local OS process trust (no OAuth setup) | Strictly `stderr` (`stdout` stays pure JSON-RPC) |
| **Streamable HTTP (`/mcp`)** | Remote VPS, team access, Gemini Web, multi-device sync | Built-in OAuth 2.1 + PKCE (`S256`) or Static Bearer PAT (`vlt_live_*`) | Structured stdout / `journald` |

### Local stdio Mode (Zero OAuth) {#local-stdio-mode}

Add this block to your MCP client configuration (for example `claude_desktop_config.json` or `.cursor/mcp.json`):

```json
{
  "mcpServers": {
    "vaultra": {
      "command": "vaultra",
      "args": ["--stdio", "--config", "/absolute/path/to/vaultra.json"]
    }
  }
}
```

### Streamable HTTP and Operator Dashboard {#remote-http-dashboard}

When running `vaultra --config vaultra.json`, the server listens on `http://127.0.0.1:8100` by default and exposes:

- `/dashboard` — Embedded SvelteKit Operator Console
- `/mcp` — Stateless Streamable HTTP MCP endpoint
- `/healthz` — Anonymous JSON health endpoint
- `/.well-known/oauth-protected-resource` and `/.well-known/oauth-authorization-server` — OAuth 2.1 discovery metadata

To connect an HTTP MCP client using a Static Bearer PAT, create a token under **Dashboard → Auth & Connectors → Personal Access Tokens**, then configure:

```json
{
  "mcpServers": {
    "vaultra": {
      "url": "http://127.0.0.1:8100/mcp",
      "headers": {
        "Authorization": "Bearer vlt_live_<YOUR_PAT>"
      }
    }
  }
}
```

## Step 5 — Verify Health and Run Your First Tool Call {#step-5-verify-health}

Check the `/healthz` endpoint while Vaultra is running in HTTP mode:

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

From your connected AI client, ask the agent to call `memory_status`, then store and recall a test memory using `memory_store` and `memory_search`. Every tool call is audited in real time inside **Dashboard → Audit Log**.

## Next Steps {#next-steps}

- Deploy via Docker Compose or Ubuntu VPS `systemd` and learn self-updating in [Installation, Self-Update & VPS](../installation-update/).
- Compare SQLite, Qdrant, and Obsidian Mode A/B in [Storage Providers & Obsidian](../storage-providers/).
- Configure ONNX, Ollama, OpenAI-compatible, or Gemini embeddings in [Embedding Providers & Local ONNX](../embedding-providers/).
- Connect Claude Desktop, Cursor, Antigravity, VS Code Copilot, Codex, and Gemini Web in [Connecting AI Clients](../mcp-clients/).
