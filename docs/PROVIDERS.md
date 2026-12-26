# Vaultra MCP — Provider & Plugin Configuration Guide

Vaultra MCP decouples **Storage (`IMemoryStore`)**, **Mirroring (`IMemoryMirror`)**, and **Embeddings (`IEmbeddingProvider`)** so you can combine any backend with any embedding engine.

Configuration can be supplied via:
1. `vaultra.json` (in working directory or `--config <path>`)
2. `appsettings.json`
3. Environment variables using double-underscore nesting (`Vaultra__Storage__Provider=obsidian`)

---

## 1. Storage Providers (`Vaultra.Storage.Provider`)

### A. `sqlite` *(Default — Zero Dependency)*
Embedded SQLite WAL (`db/migrations/002_init_sqlite_store.sql`) combining **FTS5 BM25** full-text search, **float32 BLOB** cosine vector search, **Hybrid Reciprocal Rank Fusion (RRF)**, and lightweight `memory_links`.

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "sqlite",
      "DefaultNamespace": "default",
      "Sqlite": {
        "DbPath": "data/vaultra-store.db",
        "HybridVectorWeight": 0.65,
        "HybridLexicalWeight": 0.35
      }
    }
  }
}
```

### B. `qdrant`
Connects to Qdrant via REST API. Supports two profiles:
- **`standard`**: Configurable `PrimaryCollection`, `VectorDimensions`, `VectorDistance`, custom categories, and `links` payload.
- **`legacy-qdrant-flat`**: 100% wire-compatible with `agent_hub_memory` (unnamed 384d Cosine vector, flat payload, RFC 4122 UUIDv5 dedup, secondary collections marked `browse_only`).

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "qdrant",
      "Qdrant": {
        "Url": "http://127.0.0.1:6333",
        "ApiKey": "",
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

### C. `obsidian` *(Mode A — Primary Store)*
Uses your Obsidian Vault (or plain Markdown folder) as the **Single Source of Truth**, backed by a sidecar SQLite index (`db/migrations/003_init_obsidian_sidecar.sql`) with SHA-256 change detection, FTS5, and cached embeddings.

```json
{
  "Vaultra": {
    "Storage": {
      "Provider": "obsidian",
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

- External edits made inside Obsidian are detected via SHA-256 content diff and incrementally re-indexed on query/watcher.
- All file writes use canonical path traversal guards and atomic temp-file replacement.

---

## 2. Optional One-Way Mirror (`Vaultra.Mirror.Obsidian`) *(Mode B)*

Keep **`sqlite`** or **`qdrant`** as your primary backend while projecting every stored/updated/deleted memory into clean Markdown files with YAML frontmatter and `[[wikilinks]]` — without two-way sync conflicts.

```json
{
  "Vaultra": {
    "Mirror": {
      "Obsidian": {
        "Enabled": true,
        "TargetPath": "/path/to/ObsidianVault/VaultraMirror",
        "Preset": "obsidian",
        "IncludeWikilinks": true,
        "DeleteRemovedFiles": true
      }
    }
  }
}
```

- Trigger full reconciliation anytime via the Dashboard (**Providers & Setup → Sync Now**) or CLI:
  ```bash
  vaultra mirror-sync --namespace default
  ```
- Non-Vaultra `.md` files (without a Vaultra YAML frontmatter `id:`) are never modified or pruned.

---

## 3. Embedding Providers (`Vaultra.Embedding.Provider`)

Use `Preset` as a shorthand (`bge-small-en-v1.5`, `nomic-embed-text`, `gemini-embedding-001`, `text-embedding-3-small`, `none`) or customize per provider:

| Provider | Config Value | Endpoint / Engine | Purpose Support (`Document` / `Query`) |
| :--- | :--- | :--- | :--- |
| **None (Lexical)** | `none` | SQLite/Obsidian FTS5 BM25 | N/A (returns `null` vector) |
| **ONNX Local** | `onnx` | `Microsoft.ML.OnnxRuntime` INT8 (`bge-small-en-v1.5`, 384d) | Optional `QueryPrefix` / `DocumentPrefix` (empty by default for BGE parity) |
| **Ollama** | `ollama` | `POST {BaseUrl}/api/embed` (default `nomic-embed-text`, 768d) | Optional `QueryPrefix` / `DocumentPrefix` |
| **OpenAI-Compatible** | `openai` | `POST {BaseUrl}/embeddings` (OpenAI, OpenRouter, LM Studio, vLLM, LiteLLM, Jina, Together) | Optional `QueryPrefix` / `DocumentPrefix` + `SendDimensionsParameter` |
| **Google Gemini** | `gemini` | `POST {BaseUrl}/v1beta/models/{Model}:embedContent` (`x-goog-api-key` header) | Native `RETRIEVAL_DOCUMENT` & `RETRIEVAL_QUERY` + optional `OutputDimensionality` |

---

## 4. Building a Custom Community Provider

Reference `VaultraMcp.Abstractions` (zero ASP.NET Core or EF Core dependencies) and implement:
- `IMemoryStore` (declare exact capabilities via `MemoryStoreCapabilities`, including `BrowseAsync`, `GetByIdAsync`, `DeleteAsync`, `DeleteManyAsync`, `ListNamespacesAsync`, `GetNamespaceInfoAsync`, and `EnsureNamespaceAsync`)
- `IEmbeddingProvider` (implement `EmbedAsync(string text, EmbeddingPurpose purpose, CancellationToken ct)`)
- `IMemoryMirror` (hook `OnStoredAsync`, `OnDeletedAsync`, `OnDeletedManyAsync`, `FullSyncAsync`)

Register your provider in `src/VaultraMcp.Server/ServiceCollectionExtensions.cs` and add xUnit coverage in `tests/VaultraMcp.Tests/`.
