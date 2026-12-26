---
slug: mcp-tools
group: reference
title: MCP Tools Reference
lead: Complete parameter schemas, MCP annotations, JSON Schema 2020-12 constraints, outputSchema & StructuredContent payloads, and standard error codes for all 9 Vaultra MCP tools.
keywords:
  - mcp tools
  - memory_search
  - memory_store
  - memory_list
  - memory_get
  - memory_forget
  - memory_forget_batch
  - memory_namespaces
  - memory_namespace_create
  - memory_status
  - outputSchema
  - json schema
  - error codes
  - uuidv5
headings:
  - id: tools-overview
    text: Tools Overview, Schema Precision & Error Envelope
    level: 2
  - id: memory-search
    text: memory_search
    level: 2
  - id: search-mode-resolution
    text: Search Mode Resolution & Fallback
    level: 3
  - id: memory-store
    text: memory_store
    level: 2
  - id: deduplication-and-validation
    text: Deterministic UUIDv5 & Validation Bounds
    level: 3
  - id: memory-list
    text: memory_list
    level: 2
  - id: memory-get
    text: memory_get
    level: 2
  - id: memory-forget
    text: memory_forget
    level: 2
  - id: memory-forget-batch
    text: memory_forget_batch
    level: 2
  - id: memory-namespaces
    text: memory_namespaces
    level: 2
  - id: memory-namespace-create
    text: memory_namespace_create
    level: 2
  - id: memory-status
    text: memory_status
    level: 2
  - id: error-codes-reference
    text: Standard Error Codes
    level: 2
---

## Tools Overview, Schema Precision & Error Envelope {#tools-overview}

Vaultra MCP exposes **9 focused MCP tools** across both `--stdio` and Streamable HTTP (`/mcp`) transports, covering the complete memory and namespace lifecycle:

| Tool | Role | Annotations | Key Guardrail |
| :--- | :--- | :--- | :--- |
| `memory_search` | Hybrid RRF, semantic vector, or lexical FTS5 recall | `ReadOnly`, `Idempotent` | Graceful FTS5 fallback when embeddings are unavailable |
| `memory_store` | Store or deterministically upsert memory via UUIDv5 | `Idempotent` | 15-rule **SecretGuard** before embedding or storage |
| `memory_list` | Paginated browse/enumeration without semantic query | `ReadOnly`, `Idempotent` | Cursor pagination (`limit: 1..100`, `sort`, `offset`) |
| `memory_get` | Exact single-record lookup by `point_id` | `ReadOnly`, `Idempotent` | Returns full document, metadata, links & `source_path` |
| `memory_forget` | 4-layer guarded single-record deletion | `Destructive`, `Idempotent` | `allow_remote_delete = true` + two-step `confirm = true` |
| `memory_forget_batch` | 4-layer guarded bulk deletion (`1..50` IDs) | `Destructive`, `Idempotent` | Two-step preview/confirm + managed-frontmatter mirror safety |
| `memory_namespaces` | Read-only namespace/collection discovery & inspect | `ReadOnly`, `Idempotent` | Empty lists all; explicit `namespace` inspects or `NOT_FOUND` |
| `memory_namespace_create` | Idempotent namespace/collection creation | `Idempotent` | Strict regex + **SecretGuard** + rejects `browse_only` |
| `memory_status` | Read-only provider, embedding & capability discovery | `ReadOnly`, `Idempotent` | Reports active stack, search modes & caller `delete_enabled` |

> **Note:** Starting in `v1.0.2`, every tool publishes formal **JSON Schema 2020-12** input constraints (`enum`, `minimum`/`maximum`, `minLength`/`maxLength`, `minItems`/`maxItems`), MCP behavioral annotations (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld=false`), and a strongly typed **`outputSchema`**. Successful responses populate **both** `content[0]` (`TextContentBlock` JSON for backward compatibility) and **`structuredContent`** (MCP 2025-06-18+).

When any tool returns an error (`isError: true`), the JSON payload uses a consistent sanitized envelope (zero raw stack traces or exception internals):

```json
{
  "errorCode": "SECRET_BLOCKED",
  "message": "Secret-Guard rejected content matching sensitive credential rule 'github_token'. Remove raw keys/tokens before storing memory.",
  "validationErrors": null
}
```

## memory_search {#memory-search}

**Annotations:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Searches memories using Hybrid RRF, semantic vector similarity, or lexical full-text BM25 matching.

**Parameters:**

| Parameter | Type | Default | Constraints & Description |
| :--- | :--- | :--- | :--- |
| `query` | `string` *(required)* | — | Search query text (`minLength: 1`, `maxLength: 4000`). |
| `category` | `string` | `"any"` | Filter category (`blueprint`, `decision`, `pattern`, `note`, `reference`, custom, or `"any"`; `maxLength: 64`). |
| `repo_name` | `string` | `""` | Optional repository filter (`maxLength: 128`); empty string searches all repositories. |
| `include_global` | `boolean` | `true` | Include `"global"` memories alongside `repo_name` matches. |
| `limit` | `integer` | `5` | Maximum hits returned (`minimum: 1`, `maximum: 20`). |
| `min_score` | `number` | `0.72` | Minimum similarity threshold (`minimum: 0.0`, `maximum: 1.0`). |
| `namespace` | `string` | `""` | Target namespace/collection (`maxLength: 64`; defaults to active primary namespace). |
| `search_mode` | `string` | `"auto"` | Enum: `auto`, `hybrid`, `semantic`, or `lexical`. |

**Example Call:**

```json
{
  "query": "SQLite WAL pragma and cgroup memory limit",
  "category": "decision",
  "repo_name": "vaultra",
  "include_global": true,
  "limit": 5,
  "min_score": 0.65,
  "search_mode": "auto"
}
```

**Example Response (`MemorySearchToolOutput`):**

```json
{
  "collection": "default",
  "namespace": "default",
  "provider": "sqlite",
  "search_mode": "hybrid",
  "hits": [
    {
      "point_id": "6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20",
      "score": 0.914,
      "document": "All SQLite databases run in WAL mode with busy_timeout=5000ms and strict DB-First migrations.",
      "category": "decision",
      "repo_name": "vaultra",
      "tags": ["sqlite", "persistence"],
      "topic_key": "storage-wal-mode",
      "links": ["architecture-overview"],
      "stored_at": 1766678400,
      "stored_by": "pat"
    }
  ]
}
```

### Search Mode Resolution & Fallback {#search-mode-resolution}

| Requested Mode | Active Store Supports Hybrid + Embedding Ready | Embedding Unavailable / `none` (SQLite or Obsidian) | Embedding Unavailable / `none` (Qdrant) |
| :--- | :--- | :--- | :--- |
| `auto` | `hybrid` (or `semantic` on Qdrant) | Falls back to `lexical` (FTS5) | `EMBEDDING_UNAVAILABLE` |
| `hybrid` | `hybrid` | Falls back to `lexical` (FTS5) | `EMBEDDING_UNAVAILABLE` |
| `semantic` | `semantic` | `EMBEDDING_UNAVAILABLE` (strict) | `EMBEDDING_UNAVAILABLE` |
| `lexical` | `lexical` (FTS5) | `lexical` (FTS5) | `VALIDATION_FAILED` (Qdrant has no FTS5) |

## memory_store {#memory-store}

**Annotations:** `ReadOnly = false`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Stores a new memory or deterministically overwrites an existing record via RFC 4122 UUIDv5. Runs **SecretGuard** across all fields before embedding or persisting, then triggers the optional **One-Way Obsidian Mirror** and broadcasts a `memory_changed` SSE event.

**Parameters:**

| Parameter | Type | Default | Constraints & Description |
| :--- | :--- | :--- | :--- |
| `content` | `string` *(required)* | — | Memory text to store (`minLength: 1`, `maxLength: 32000`). Must not contain secrets. |
| `category` | `string` *(required)* | — | Category label (`minLength: 1`, `maxLength: 64`; checked against `AllowedCategories` if `StrictCategories = true`). |
| `repo_name` | `string` | `"global"` | Repository identifier (`maxLength: 128`). |
| `subdir` | `string` | `"."` | Relative subdirectory inside the repository (`maxLength: 256`). |
| `tags` | `string[]` | `null` | Up to **50** tags (`maxItems: 50`), each `<= 64` chars (case-insensitive deduplicated). |
| `topic_key` | `string` | `""` | Stable slug (`maxLength: 128`) for deterministic upsert deduplication. |
| `links` | `string[]` | `null` | Up to **100** related note titles/links (`maxItems: 100`), each `<= 256` chars (strips `[[...]]` / aliases automatically). |
| `namespace` | `string` | `""` | Target namespace (`maxLength: 64`, `[A-Za-z0-9._-]+`, no `..`). |

**Example Call:**

```json
{
  "content": "Always run DirectPeerLoopbackMiddleware before UseForwardedHeaders so client IP resolution cannot be spoofed.",
  "category": "pattern",
  "repo_name": "vaultra",
  "subdir": "src/VaultraMcp.Server",
  "tags": ["security", "reverse-proxy"],
  "topic_key": "direct-peer-loopback-order",
  "links": ["security-oauth", "reverse-proxy-config"]
}
```

**Example Response (`MemoryStoreToolOutput`):**

```json
{
  "status": "stored",
  "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
  "collection": "default",
  "namespace": "default",
  "provider": "sqlite",
  "metadata": {
    "category": "pattern",
    "repo_name": "vaultra",
    "subdir": "src/VaultraMcp.Server",
    "tags": ["security", "reverse-proxy"],
    "topic_key": "direct-peer-loopback-order",
    "links": ["security-oauth", "reverse-proxy-config"],
    "stored_at": 1766678512,
    "stored_by": "pat"
  }
}
```

### Deterministic UUIDv5 & Validation Bounds {#deduplication-and-validation}

- Providing a stable `topic_key` (for example `"auth-cookie-policy"`) guarantees that calling `memory_store` again within the same `category`, `repo_name`, `subdir`, and `namespace` produces the **same `point_id`** and fully replaces the existing memory cleanly instead of creating duplicates.
- Writing to a `browse_only` namespace (such as secondary Qdrant collections under `legacy-qdrant-flat`) is rejected with `NAMESPACE_BROWSE_ONLY`.

## memory_list {#memory-list}

**Annotations:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Paginated enumeration and browsing of stored memories without requiring a semantic query or embedding call. Useful for auditing a repository's memories, exporting records, or finding obsolete IDs before cleanup.

**Parameters:**

| Parameter | Type | Default | Constraints & Description |
| :--- | :--- | :--- | :--- |
| `namespace` | `string` | `""` | Target namespace/collection (`maxLength: 64`; empty uses default namespace). |
| `category` | `string` | `"any"` | Filter category (`maxLength: 64`, or `"any"`). |
| `repo_name` | `string` | `""` | Optional repository filter (`maxLength: 128`; empty lists all repositories). |
| `include_global` | `boolean` | `false` | When `repo_name` is set, also include `"global"` memories (`false` by default for exact repo listing). |
| `query` | `string` | `""` | Optional case-insensitive substring filter across document, category, repo_name, topic_key, and tags (`maxLength: 256`). |
| `sort` | `string` | `"newest"` | Enum: `newest` (`stored_at DESC`), `oldest` (`stored_at ASC`), or `repo_asc` (`repo_name ASC, stored_at DESC`). |
| `limit` | `integer` | `20` | Maximum records returned per page (`minimum: 1`, `maximum: 100`). |
| `offset` | `string` | `""` | Opaque pagination cursor returned as `next_offset` by a previous `memory_list` call (`maxLength: 64`). |

**Example Call:**

```json
{
  "namespace": "default",
  "category": "decision",
  "repo_name": "vaultra",
  "include_global": false,
  "sort": "newest",
  "limit": 20,
  "offset": ""
}
```

**Example Response (`MemoryListToolOutput`):**

```json
{
  "collection": "default",
  "namespace": "default",
  "provider": "sqlite",
  "total_returned": 1,
  "next_offset": "slice:20",
  "records": [
    {
      "point_id": "6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20",
      "document": "All SQLite databases run in WAL mode with busy_timeout=5000ms and strict DB-First migrations.",
      "category": "decision",
      "repo_name": "vaultra",
      "subdir": ".",
      "tags": ["sqlite", "persistence"],
      "topic_key": "storage-wal-mode",
      "links": ["architecture-overview"],
      "stored_at": 1766678400,
      "stored_by": "pat",
      "source_path": null
    }
  ]
}
```

## memory_get {#memory-get}

**Annotations:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Exact read-only lookup of a single memory record by `point_id`, returning the complete document text, metadata, `links`, and `source_path` (populated for Obsidian Mode A Markdown vaults).

**Parameters:**

| Parameter | Type | Default | Constraints & Description |
| :--- | :--- | :--- | :--- |
| `point_id` | `string` *(required)* | — | Target memory ID (`minLength: 1`, `maxLength: 128`; must be a valid UUID on Qdrant). |
| `namespace` | `string` | `""` | Target namespace/collection (`maxLength: 64`; defaults to primary namespace). |

**Example Call:**

```json
{
  "point_id": "6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20",
  "namespace": "default"
}
```

**Example Response (`MemoryGetToolOutput`):**

```json
{
  "collection": "default",
  "namespace": "default",
  "provider": "sqlite",
  "record": {
    "point_id": "6d9b3c4e-2a7d-5c11-9f31-42c6b0f91a20",
    "document": "All SQLite databases run in WAL mode with busy_timeout=5000ms and strict DB-First migrations.",
    "category": "decision",
    "repo_name": "vaultra",
    "subdir": ".",
    "tags": ["sqlite", "persistence"],
    "topic_key": "storage-wal-mode",
    "links": ["architecture-overview"],
    "stored_at": 1766678400,
    "stored_by": "pat",
    "source_path": null
  }
}
```

## memory_forget {#memory-forget}

**Annotations:** `ReadOnly = false`, `Destructive = true`, `Idempotent = true`, `OpenWorld = false`

Performs 4-layer guarded single-record deletion by `point_id`.

**Parameters:**

| Parameter | Type | Default | Constraints & Description |
| :--- | :--- | :--- | :--- |
| `point_id` | `string` *(required)* | — | Target memory ID (`minLength: 1`, `maxLength: 128`; UUID required if `RequiresUuidIds = true`). |
| `confirm` | `boolean` | `false` | `false` returns a safe read-only preview (`confirmation_required`); `true` permanently deletes the record. |
| `namespace` | `string` | `""` | Target namespace (`maxLength: 64`; defaults to primary namespace). |

**Step 1 — Preview (`confirm: false`):**

```json
{
  "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
  "confirm": false
}
```

```json
{
  "status": "confirmation_required",
  "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
  "document_preview": "Always run DirectPeerLoopbackMiddleware before UseForwardedHeaders so client IP resolution cannot be spoofed.",
  "category": "pattern",
  "repo_name": "vaultra",
  "stored_at": 1766678512,
  "message": "Preview only. Re-call memory_forget with confirm=true to permanently delete this memory."
}
```

**Step 2 — Permanent Delete (`confirm: true`):**

```json
{
  "status": "deleted",
  "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
  "document_preview": null,
  "category": null,
  "repo_name": null,
  "stored_at": null,
  "message": "Memory permanently deleted."
}
```

> **Warning:** If `allow_remote_delete` is `OFF` (the default) and the caller is not an explicitly allowed `--stdio` session (`Vaultra.AllowStdioDelete = true`), both preview and delete return `REMOTE_DELETE_DISABLED`.

## memory_forget_batch {#memory-forget-batch}

**Annotations:** `ReadOnly = false`, `Destructive = true`, `Idempotent = true`, `OpenWorld = false`

Performs 4-layer guarded bulk deletion of `1..50` memory records by explicit `point_ids`. Enforces the exact same safety layers as `memory_forget`:

1. **Master Switch (`allow_remote_delete` / `AllowStdioDelete`):** Returns `REMOTE_DELETE_DISABLED` if disabled for the caller.
2. **Writable Namespace Check:** Rejects `browse_only` namespaces with `NAMESPACE_BROWSE_ONLY`.
3. **ID Validation, Deduplication & Existence Check:** Deduplicates `point_ids` preserving order, validates UUID format when `RequiresUuidIds = true`, reports missing IDs in `not_found_ids`, and returns `NOT_FOUND` if zero requested IDs exist.
4. **Two-Step Preview -> Confirm Gate:** `confirm: false` returns `status: "confirmation_required"` with `deleted_count: 0` and previews of all matched records; `confirm: true` executes `IMemoryStore.DeleteManyAsync` and syncs Obsidian Mode B mirror via `IMemoryMirror.OnDeletedManyAsync` while protecting human-authored notes (only managed frontmatter with `id:` + `stored_by:`/`stored_at:` is pruned).

**Parameters:**

| Parameter | Type | Default | Constraints & Description |
| :--- | :--- | :--- | :--- |
| `point_ids` | `string[]` *(required)* | — | Explicit list of `1..50` target memory IDs (`minItems: 1`, `maxItems: 50`; duplicates deduplicated). |
| `confirm` | `boolean` | `false` | `false` returns a read-only preview (`deleted_count: 0`); `true` permanently deletes all matched records. |
| `namespace` | `string` | `""` | Target namespace/collection (`maxLength: 64`; defaults to primary namespace). |

**Step 1 — Preview (`confirm: false`):**

```json
{
  "point_ids": [
    "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
    "00000000-0000-0000-0000-000000000000"
  ],
  "confirm": false,
  "namespace": "default"
}
```

```json
{
  "status": "confirmation_required",
  "namespace": "default",
  "requested_count": 2,
  "matched_count": 1,
  "deleted_count": 0,
  "not_found_ids": ["00000000-0000-0000-0000-000000000000"],
  "items": [
    {
      "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
      "document_preview": "Always run DirectPeerLoopbackMiddleware before UseForwardedHeaders so client IP resolution cannot be spoofed.",
      "category": "pattern",
      "repo_name": "vaultra",
      "stored_at": 1766678512
    }
  ],
  "message": "Preview only. Re-call memory_forget_batch with confirm=true to permanently delete the matched memories."
}
```

**Step 2 — Permanent Batch Delete (`confirm: true`):**

```json
{
  "status": "deleted",
  "namespace": "default",
  "requested_count": 2,
  "matched_count": 1,
  "deleted_count": 1,
  "not_found_ids": ["00000000-0000-0000-0000-000000000000"],
  "items": [
    {
      "point_id": "2c8a71b0-6d54-51a8-9b7a-832d9c210f44",
      "document_preview": "Always run DirectPeerLoopbackMiddleware before UseForwardedHeaders so client IP resolution cannot be spoofed.",
      "category": "pattern",
      "repo_name": "vaultra",
      "stored_at": 1766678512
    }
  ],
  "message": "Permanently deleted 1 memory record(s)."
}
```

## memory_namespaces {#memory-namespaces}

**Annotations:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Read-only discovery and inspection of configured or existing namespaces/collections across the active storage provider. Leave `namespace` empty to list all namespaces, or provide a specific `namespace` to inspect it (returns `NOT_FOUND` if absent).

**Parameters:**

| Parameter | Type | Default | Constraints & Description |
| :--- | :--- | :--- | :--- |
| `namespace` | `string` | `""` | Optional namespace name to inspect (`maxLength: 64`; empty lists all namespaces). |

**Example Call:**

```json
{
  "namespace": ""
}
```

**Example Response (`MemoryNamespacesToolOutput`):**

```json
{
  "provider": "sqlite",
  "default_namespace": "default",
  "supports_multiple_namespaces": true,
  "total": 2,
  "namespaces": [
    {
      "name": "default",
      "mode": "full",
      "writable": true,
      "count": 42,
      "vector_size": 384,
      "vector_distance": "Cosine",
      "vector_name": null,
      "status": "green",
      "provider_id": "sqlite",
      "badge": "SQLite Hybrid"
    },
    {
      "name": "project-alpha",
      "mode": "full",
      "writable": true,
      "count": 7,
      "vector_size": 384,
      "vector_distance": "Cosine",
      "vector_name": null,
      "status": "green",
      "provider_id": "sqlite",
      "badge": "SQLite Hybrid"
    }
  ]
}
```

## memory_namespace_create {#memory-namespace-create}

**Annotations:** `ReadOnly = false`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Idempotently creates or ensures a named namespace/collection for isolating projects, teams, or environments.

**Validation & Guards:**

- Name must match `^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$` and must not contain `..` (`VALIDATION_FAILED`).
- Scanned by **SecretGuard** before creation (`SECRET_BLOCKED`).
- Rejects providers where `Capabilities.SupportsMultipleNamespaces = false` with `UNSUPPORTED_OPERATION`.
- Rejects `browse_only` targets and secondary collections under `legacy-qdrant-flat` with `NAMESPACE_BROWSE_ONLY`.

**Parameters:**

| Parameter | Type | Default | Constraints & Description |
| :--- | :--- | :--- | :--- |
| `namespace` | `string` *(required)* | — | Target namespace/collection name (`minLength: 1`, `maxLength: 64`, `^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$`, no `..`). |

**Example Call:**

```json
{
  "namespace": "project-alpha"
}
```

**Example Response (`MemoryNamespaceCreateToolOutput`):**

```json
{
  "status": "created",
  "provider": "sqlite",
  "namespace": {
    "name": "project-alpha",
    "mode": "full",
    "writable": true,
    "count": 0,
    "vector_size": null,
    "vector_distance": "Cosine",
    "vector_name": null,
    "status": "green",
    "provider_id": "sqlite",
    "badge": "SQLite Hybrid"
  }
}
```

If the namespace already exists and is writable, the call succeeds idempotently with `"status": "exists"`.

## memory_status {#memory-status}

**Annotations:** `ReadOnly = true`, `Destructive = false`, `Idempotent = true`, `OpenWorld = false`

Read-only capability discovery tool with no required parameters. AI agents can invoke `memory_status` at session start to inspect available search modes, default namespace, allowed categories, and whether delete tools are enabled for the active caller (`delete_enabled`).

**Example Response (`MemoryStatusToolOutput`):**

```json
{
  "version": "1.0.2",
  "provider": "sqlite",
  "embedding_provider": "onnx",
  "embedding_model": "BAAI/bge-small-en-v1.5",
  "search_modes": ["auto", "hybrid", "semantic", "lexical"],
  "default_namespace": "default",
  "allowed_categories": ["blueprint", "decision", "pattern", "note", "reference"],
  "mirror_enabled": true,
  "delete_enabled": false,
  "capabilities": {
    "supportsVectorSearch": true,
    "supportsFullTextSearch": true,
    "supportsHybridSearch": true,
    "supportsMultipleNamespaces": true,
    "supportsMarkdownSource": false,
    "supportsLinks": true,
    "requiresUuidIds": false,
    "legacyQdrantFlatCompatible": false
  }
}
```

## Standard Error Codes {#error-codes-reference}

| Error Code | Typical HTTP Status | Meaning |
| :--- | :---: | :--- |
| `VALIDATION_FAILED` | `400` | Invalid parameter length/range, bad `search_mode`/`sort`, invalid namespace name, or disallowed category |
| `SECRET_BLOCKED` | `400` | SecretGuard matched a credential rule or hit regex timeout |
| `NAMESPACE_BROWSE_ONLY` | `400` | Attempted write, delete, or namespace creation on a read-only / `browse_only` namespace |
| `UNSUPPORTED_OPERATION` | `400` | Active storage provider does not support the operation (for example `memory_namespace_create` when `SupportsMultipleNamespaces = false`) |
| `UNAUTHORIZED` | `401` | Missing, expired, or invalid Bearer token / admin session |
| `REMOTE_DELETE_DISABLED` | `403` | `memory_forget` or `memory_forget_batch` blocked because `allow_remote_delete` is `OFF` (and `AllowStdioDelete` is not active) |
| `FORBIDDEN` | `403` | Cross-origin state-changing request rejected by CSRF guard |
| `NOT_FOUND` | `404` | Target memory ID(s), namespace, or OAuth client was not found |
| `RATE_LIMITED` | `429` | Per-IP login or `/mcp` Bearer failure limit exceeded |
| `STORAGE_ERROR` | `502` | Primary storage backend returned an error |
| `MIRROR_ERROR` | `502` | Manual mirror full sync failed |
| `EMBEDDING_UNAVAILABLE` | `503` | Embedding model missing, `none` on Qdrant, or upstream HTTP error |
