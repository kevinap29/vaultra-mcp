# Vaultra MCP — Repository Guidelines

## Stack & Architecture (Locked)
- **Backend:** `.NET 10` (`net10.0`, `global.json` pinned to `10.0.404`), ASP.NET Core Minimal APIs + Kestrel (default `127.0.0.1:8100`) AND local `--stdio` MCP transport.
- **Pattern:** Modular solution (`VaultraMcp.slnx`) with Vertical Slice Architecture (VSA), custom lightweight `IMediator`, `FluentValidation`, and public plugin contracts in `VaultraMcp.Abstractions`.
- **MCP SDK:** `ModelContextProtocol.AspNetCore` `1.4.2` (Stateless Streamable HTTP `/mcp` + `--stdio` local mode with logs strictly to `stderr`; 9 tools w/ JSON Schema 2020-12 constraints, `outputSchema` & `StructuredContent`).
- **Persistence (DB-First Strict):** SQLite WAL initialized from `db/migrations/*.sql` (`001_init_control_plane.sql`, `002_init_sqlite_store.sql`, `003_init_obsidian_sidecar.sql`) via `DbFirstSchemaInitializer` + `SqlitePragmaConnectionInterceptor`. **FORBIDDEN:** EF Core Code-First migrations (`dotnet ef migrations` / `database update`) or direct DB CLI execution (`sqlite3`).
- **Pluggable Storage (`IMemoryStore`):** `sqlite` (default zero-dep Hybrid FTS5 + Vector RRF + `memory_links`), `qdrant` (`standard` + `legacy-qdrant-flat` compat for `agent_hub_memory` unnamed 384d Cosine + RFC 4122 UUIDv5), `obsidian` (Mode A Primary Store `.md` + YAML frontmatter + `[[wikilinks]]` + SQLite sidecar index).
- **Optional Mirror (`IMemoryMirror`):** `obsidian` Mode B one-way `.md` projection sharing `MarkdownMemoryCodec`.
- **Pluggable Embeddings (`IEmbeddingProvider` w/ `EmbeddingPurpose`):** `onnx` (`bge-small-en-v1.5` INT8, CLS index 0 + L2 norm, `EnableCpuMemArena=false`, `EnableMemoryPattern=false`, `SemaphoreSlim(1,1)`, Linux `libc!malloc_trim(0)`), `ollama`, `openai` (OpenAI-compatible), `gemini` (`embedContent`), `none` (FTS-only).
- **Frontend:** `frontend/` SvelteKit 3.7+ / Svelte 5.63+ / Tailwind CSS v4 (`@sveltejs/adapter-static` -> `src/VaultraMcp.Server/wwwroot/`, config in `vite.config.ts`, `#lib/*` subpath imports) + SSE `/admin/api/events`. Brand: **Vaultra MCP** (`Constellation V` V3 logo, Obsidian Zinc + Indigo + Amber).
- **Docs Website:** `website/` isolated SvelteKit 3.7+ / Vite 8 / Svelte 5.63+ / Tailwind CSS v4 static bilingual EN/ID docs & changelog site deployed to GitHub Pages (`https://kevinap29.github.io/vaultra`).
- **CLI & Installers:** Binary `vaultra` (`<AssemblyName>vaultra</AssemblyName>`, `vaultra update` self-updater) + SHA-256 verified one-liner installers `scripts/install.{ps1,sh}` (`kevinap29/vaultra`).

## Security & OAuth 2.1 Invariants
- Built-in OAuth 2.1 Authorization Code + PKCE (`S256`) + Static Bearer PAT (`vlt_live_*`, configurable `AcceptedPatPrefixes` e.g. `cmm_live_*`).
- Dual RFC 9728 (`/.well-known/oauth-protected-resource{,/mcp}`) + RFC 8414 (`/.well-known/oauth-authorization-server`); `client_secret_basic` (`Uri.UnescapeDataString`) & `client_secret_post`; empty scope normalizes to `"mcp:tools"`.
- `DirectPeerLoopbackMiddleware` before `UseForwardedHeaders`; never `UseHttpsRedirection()`. `Referrer-Policy: same-origin` on `GET /oauth/authorize`; `SameSite=Strict` cookies; `IsSameOriginRequest` on state-changing routes; dynamic SHA-256 CSP in `SecurityHeadersMiddleware`.
- SHA-256 hashes only in SQLite; zero raw `ex.Message` in HTTP/MCP/health/audit outputs.
- `SecretGuard` blocks credentials before embed/write; `memory_forget` & `memory_forget_batch` enforce `allow_remote_delete = true`, `browse_only` guard, and `confirm = true`.
- Anchor runtime dirs as `/data/` and `/models/` in `.gitignore` & `.antigravityignore`.

## Build & Test Commands
```powershell
npm --prefix frontend run check
npm --prefix frontend run build
npm --prefix website run check
npm --prefix website run build
dotnet build VaultraMcp.slnx
dotnet test VaultraMcp.slnx --no-build
```
