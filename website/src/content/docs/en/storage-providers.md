---
slug: storage-providers
group: storage-embeddings
title: "Storage Providers & Obsidian"
lead: Configure SQLite Hybrid Search, Qdrant standard or legacy-qdrant-flat profiles, Obsidian Mode A Primary Store, and Obsidian Mode B One-Way Mirror with YAML frontmatter and wikilinks.
keywords:
  - sqlite
  - fts5
  - hybrid rrf
  - qdrant
  - obsidian
  - wikilinks
  - mirror
headings:
  - id: configuration-precedence
    text: Configuration & Provider Decoupling
    level: 2
  - id: provider-comparison
    text: Storage Provider Comparison Matrix
    level: 2
  - id: sqlite-provider
    text: SQLite Hybrid Provider (Default — Zero Dependency)
    level: 2
  - id: qdrant-provider
    text: Qdrant Provider (Standard & Legacy Compat)
    level: 2
  - id: obsidian-mode-a
    text: Obsidian Primary Store (Mode A)
    level: 2
  - id: obsidian-mode-b-mirror
    text: Obsidian One-Way Mirror (Mode B)
    level: 2
  - id: markdown-frontmatter-wikilinks
    text: Markdown Format, YAML Frontmatter & Wikilinks
    level: 2
---

## Configuration & Provider Decoupling {#configuration-precedence}

Vaultra MCP separates **primary persistence (`IMemoryStore`)**, **optional one-way projection (`IMemoryMirror`)**, and **vector generation (`IEmbeddingProvider`)**. You can swap any storage engine without changing your MCP clients, OAuth credentials, or audit logs (which live in the separate control-plane database `data/vaultra-control.db`).

Configuration is loaded in standard .NET order (later sources override earlier ones):

1. `appsettings.json` (if present)
2. `vaultra.json` in the current working directory, or an explicit `--config <path>` file
3. Environment variables using double-underscore nesting (for example `Vaultra__Storage__Provider=obsidian`)

Default memory categories are `blueprint`, `decision`, `pattern`, `note`, and `reference`. Set `Vaultra.Storage.StrictCategories` to `true` to reject unlisted categories on `memory_store` and `memory_search` (automatically enabled under `legacy-qdrant-flat`).

## Storage Provider Comparison Matrix {#provider-comparison}

| Feature / Capability | `sqlite` (Default) | `qdrant` (`standard`) | `qdrant` (`legacy-qdrant-flat`) | `obsidian` (Mode A) | `obsidian` Mirror (Mode B) |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Role** | Primary `IMemoryStore` | Primary `IMemoryStore` | Primary `IMemoryStore` | Primary `IMemoryStore` | Secondary `IMemoryMirror` |
| **External Service Needed** | None | Qdrant REST | Qdrant REST | None (Local Vault + Sidecar) | Pairs with SQLite or Qdrant |
| **Vector Cosine Search** | Yes (float32 BLOB) | Yes | Yes (unnamed 384d) | Yes (sidecar cache) | N/A (read in Obsidian) |
| **Full-Text Search (FTS5)** | Yes (BM25) | No | No | Yes (sidecar FTS5) | Obsidian native search |
| **Hybrid RRF Search** | Yes | No (semantic) | No (semantic) | Yes | N/A |
| **Graceful `none` Embedding** | Yes (FTS5) | No (vector required) | No (vector required) | Yes (FTS5) | N/A |
| **Multiple Namespaces** | Yes | Yes | Primary write / secondary `browse_only` | Yes (subfolders) | Projects per namespace |
| **Markdown Source & Links** | `memory_links` table | `links` payload | Flat payload | Native `.md` + `[[wikilinks]]` | One-way `.md` + `[[wikilinks]]` |

## SQLite Hybrid Provider (Default — Zero Dependency) {#sqlite-provider}

The **`sqlite`** provider is initialized via DB-First SQL migration `db/migrations/002_init_sqlite_store.sql` in **WAL mode**. It requires zero external containers and combines:

- **FTS5 BM25** full-text search across document text, tags, and topic keys.
- **Float32 BLOB vector cosine similarity** when an embedding provider is active.
- **Hybrid Reciprocal Rank Fusion (RRF)** blending vector and lexical rankings using configurable weights (`HybridVectorWeight = 0.65`, `HybridLexicalWeight = 0.35`).
- **`memory_links` table** for first-class graph relationships between notes and topics.

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "sqlite",
      "DefaultNamespace": "default",
      "AllowedCategories": ["blueprint", "decision", "pattern", "note", "reference"],
      "StrictCategories": false,
      "Sqlite": {
        "DbPath": "data/vaultra-store.db",
        "HybridVectorWeight": 0.65,
        "HybridLexicalWeight": 0.35
      }
    }
  }
}
```

Equivalent environment variables:

```ini
Vaultra__Storage__Provider=sqlite
Vaultra__Storage__DefaultNamespace=default
Vaultra__Storage__Sqlite__DbPath=data/vaultra-store.db
Vaultra__Storage__Sqlite__HybridVectorWeight=0.65
Vaultra__Storage__Sqlite__HybridLexicalWeight=0.35
```

## Qdrant Provider (Standard & Legacy Compat) {#qdrant-provider}

The **`qdrant`** provider communicates with Qdrant over REST using a pooled `HttpClient` (`AllowAutoRedirect = false`) and supports two profiles:

- **`standard`:** Uses `PrimaryCollection` (default `vaultra_memory`), configurable `VectorDimensions` (384, 768, 1536, etc.) and `VectorDistance` (`Cosine`, `Dot`, `Euclid`), custom categories, and `links` payloads.
- **`legacy-qdrant-flat`:** 100% wire-compatible with existing `agent_hub_memory` collections (unnamed 384d Cosine vector, flat payload keys, strict categories `blueprint`/`decision`/`pattern`, RFC 4122 UUIDv5 deduplication, and automatic `browse_only` protection for secondary collections).

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "qdrant",
      "Qdrant": {
        "Url": "http://127.0.0.1:6333",
        "ApiKey": "<YOUR_QDRANT_API_KEY>",
        "PrimaryCollection": "vaultra_memory",
        "Profile": "standard",
        "VectorDimensions": 384,
        "VectorDistance": "Cosine",
        "TimeoutSeconds": 30
      }
    }
  }
}
```

> **Note:** Qdrant is a pure vector store (`SupportsFullTextSearch = false`). Always pair `qdrant` with an active embedding provider (`onnx`, `ollama`, `openai`, or `gemini`) — using `none` returns `EMBEDDING_UNAVAILABLE`.

## Obsidian Primary Store (Mode A) {#obsidian-mode-a}

In **Mode A**, your Obsidian Vault (or any plain Markdown folder) is the **Single Source of Truth**. Every memory is stored as a human-editable `.md` file with YAML frontmatter and `[[wikilinks]]`.

To keep queries fast without scanning disk on every request, Vaultra maintains an incremental SQLite sidecar index (`db/migrations/003_init_obsidian_sidecar.sql`) storing SHA-256 content hashes, an FTS5 full-text index, and cached float32 embeddings.

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "obsidian",
      "DefaultNamespace": "default",
      "Obsidian": {
        "VaultPath": "/path/to/MyObsidianVault",
        "MemorySubfolder": "Vaultra",
        "SidecarIndexPath": "data/obsidian-sidecar.db",
        "WatchFileChanges": true,
        "Preset": "obsidian",
        "IncludeWikilinks": true
      }
    }
  }
}
```

Key operational behaviors in Mode A:

- **External Edits Detected Automatically:** Editing or adding a note inside Obsidian triggers the `FileSystemWatcher` (and SHA-256 diff verification on query) to incrementally re-index and re-embed only changed files.
- **Hardened Filesystem Guard (`VaultPathGuard`):** Every read and write canonicalizes the vault root, blocks `..` traversal, UNC/absolute escapes, hidden dot-directories (like `.obsidian/` or `.git/`), symlinks/junctions/reparse points, and files larger than **2 MiB**.
- **Atomic Writes:** Updates write to a temporary file and atomically replace the target `.md` note so Obsidian never sees half-written files.

## Obsidian One-Way Mirror (Mode B) {#obsidian-mode-b-mirror}

Want the speed or scale of **SQLite** or **Qdrant** as your primary backend while still browsing, visualizing in Obsidian Graph View, or backing up your agent's knowledge in Git/Syncthing? Enable **Mode B (`Vaultra.Mirror.Obsidian`)**.

Mode B projects every `memory_store`, `memory_forget`, `memory_forget_batch`, and Dashboard edit **one-way** from your primary store into Markdown files — completely eliminating two-way sync conflicts.

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "sqlite"
    },
    "Mirror": {
      "Obsidian": {
        "Enabled": true,
        "TargetPath": "/path/to/MyObsidianVault/VaultraMirror",
        "Preset": "obsidian",
        "IncludeWikilinks": true,
        "DeleteRemovedFiles": true
      }
    }
  }
}
```

Trigger a full reconciliation anytime from **Dashboard → Providers & Setup → Sync Now** or via CLI:

```bash
vaultra mirror-sync --namespace default --config vaultra.json
```

> **Security:** Mode B uses strict managed-frontmatter protection (`id:` plus `stored_by:` or `stored_at:`). When `DeleteRemovedFiles` is `true`, Vaultra only prunes notes it created — your own Zettelkasten, Templater, or hand-written Markdown files inside the folder are never modified or deleted.

## Markdown Format, YAML Frontmatter & Wikilinks {#markdown-frontmatter-wikilinks}

Both Mode A and Mode B share `MarkdownMemoryCodec` for deterministic formatting and safe cross-platform filenames (`{category}--{topic-or-repo-slug}--{id12}.md`, avoiding Windows reserved device names like `CON` or `NUL`).

Set `Preset` to `"obsidian"` to emit a managed `[[wikilinks]]` footer block for Obsidian Graph View, or `"plain-markdown"` to keep only YAML frontmatter and body text.

Example rendered note:

```text
---
id: 6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20
namespace: default
category: decision
repo_name: vaultra
subdir: .
topic_key: storage-wal-mode
stored_at: 1766678400
stored_by: pat
tags:
  - sqlite
  - persistence
links:
  - architecture-overview
  - hybrid-rrf-ranking
---

All SQLite control-plane and store databases run in WAL mode with busy_timeout=5000ms and strict DB-First SQL migrations.

<!-- vaultra:links:start -->
## Links
- [[architecture-overview]]
- [[hybrid-rrf-ranking]]
<!-- vaultra:links:end -->
```

When Mode A parses a human-edited Markdown note, `MarkdownMemoryCodec` automatically extracts both YAML `links:` entries and inline `[[Target Note|Alias]]` wikilinks from the body while stripping the managed links comment block to prevent duplication.
