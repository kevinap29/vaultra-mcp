---
slug: cli-troubleshooting
group: reference
title: "CLI Reference & Troubleshooting"
lead: Full vaultra CLI command reference, environment variables matrix, vaultra doctor diagnostics, and step-by-step fixes for common local and VPS issues.
keywords:
  - cli
  - vaultra
  - vaultra doctor
  - vaultra update
  - environment variables
  - troubleshooting
headings:
  - id: cli-subcommands
    text: CLI Subcommands Reference
    level: 2
  - id: vaultra-doctor-output
    text: Interpreting vaultra doctor Output
    level: 2
  - id: env-vars-reference
    text: Environment Variables Reference
    level: 2
  - id: troubleshooting-guide
    text: Troubleshooting Common Issues
    level: 2
  - id: issue-onnx-missing
    text: ONNX Model Missing or SHA-256 Mismatch
    level: 3
  - id: issue-dashboard-login-csrf
    text: Dashboard Login Disabled or 403 CSRF Errors
    level: 3
  - id: issue-stdio-jsonrpc
    text: Local stdio Client Fails to Parse JSON-RPC
    level: 3
  - id: issue-oauth-redirect
    text: OAuth 2.1 Redirect Rejected or Cross-Site Consent Prompt
    level: 3
  - id: issue-remote-delete
    text: memory_forget Returns REMOTE_DELETE_DISABLED
    level: 3
  - id: issue-obsidian-guard
    text: Obsidian Notes Skipped by VaultPathGuard
    level: 3
  - id: issue-private-repo-404
    text: HTTP 404 on install.ps1, install.sh, or vaultra update
    level: 3
---

## CLI Subcommands Reference {#cli-subcommands}

All server modes and operator maintenance commands live under a single binary (`vaultra`):

| Command | Options | Purpose |
| :--- | :--- | :--- |
| `vaultra` | `[--config <path>]` | Start HTTP server (`127.0.0.1:8100`), Streamable HTTP `/mcp`, and embedded `/dashboard`. |
| `vaultra --stdio` | `[--config <path>]` | Start local stdio MCP transport (all logs routed strictly to `stderr`). |
| `vaultra init` | `--provider <sqlite\|qdrant\|obsidian>` `--embedding <none\|onnx\|ollama\|openai\|gemini>` `--output <path>` `--force` (`-f`) | Generate a starter `vaultra.json` configuration file. |
| `vaultra hash-passphrase` | `[--stdin]` | Generate a PBKDF2-SHA256 `OwnerPassphraseHash` via masked interactive prompt or stdin pipe. |
| `vaultra doctor` | `[--config <path>]` | Verify Control Plane SQLite, storage health, namespaces, embedding readiness, mirror, RAM limit, and auth hash. |
| `vaultra download-model` | `--preset bge-small-en-v1.5` `--dir <path>` `--force` (`-f`) | Download and SHA-256 verify `model_optimized.onnx` and `vocab.txt` over HTTPS. |
| `vaultra mirror-sync` | `[--namespace <ns>]` `[--config <path>]` | Run full one-way Obsidian/Markdown mirror reconciliation for the target namespace. |
| `vaultra update` | `--check` `--version <vX.Y.Z>` `--yes` (`-y`) `--help` (`-h`) | Check for or atomically install GitHub Releases with fail-closed `SHA256SUMS.txt` verification. |
| `vaultra --version` | `-v`, `version` | Print `vaultra v1.0.2` and exit. |
| `vaultra --help` | `-h`, `help` | Display CLI usage summary. |

Configuration file resolution order:

1. Explicit `--config <path>` (or `--config=<path>`) — fails fast if the file does not exist.
2. `./vaultra.json` in the current working directory (if present).
3. `appsettings.json` (if present).
4. Environment variables (`Vaultra__*` and `AllowedHosts`) override JSON values.

## Interpreting vaultra doctor Output {#vaultra-doctor-output}

Run `vaultra doctor --config vaultra.json` after changing providers or deploying to a new host:

```text
Vaultra MCP Doctor Diagnostics
------------------------------
[PASS] Control Plane SQLite: data/vaultra-control.db
[PASS] Storage (sqlite): SQLite store healthy (WAL mode).
       Namespaces (1): default(42)
[PASS] Embedding (onnx/BAAI/bge-small-en-v1.5, 384d, semantic): Ready
[INFO] Mirror (obsidian): Enabled -> /home/ubuntu/vault/VaultraMirror
[INFO] Memory: 128.4 MB working set / 448 MB limit
[PASS] Owner Passphrase Hash: Configured
```

Exit codes and status badges:

- **`[PASS]` / `[INFO]`:** Component healthy. Exit code `0` when no `[FAIL]` checks occur.
- **`[WARN]`:** Non-fatal warning — for example, `OwnerPassphraseHash` unset (Dashboard login disabled in Production, harmless for `--stdio` only) or embedding model not ready while running SQLite/Obsidian (lexical FTS5 fallback remains active).
- **`[FAIL]`:** Fatal issue (exit code `1`) — control plane unreachable, storage backend down, or embedding model missing on a vector-only store like Qdrant.

## Environment Variables Reference {#env-vars-reference}

| Environment Variable | Default | Description |
| :--- | :--- | :--- |
| `AllowedHosts` | `localhost;127.0.0.1` | Semicolon-delimited allowed `Host` headers; include your public domain behind reverse proxies. |
| `Vaultra__PublicBaseUrl` | `http://127.0.0.1:8100` | Canonical external origin used in OAuth discovery, CSRF checks, and client snippets. |
| `Vaultra__ListenHost` | `127.0.0.1` | Kestrel bind address (`0.0.0.0` inside Docker containers). |
| `Vaultra__ListenPort` | `8100` | Kestrel HTTP port. |
| `Vaultra__TrustProxyHeaders` | `false` | Trust `X-Forwarded-For` and `X-Forwarded-Proto` when direct TCP peer is loopback. |
| `Vaultra__TrustCloudflareHeaders` | `false` | Trust `CF-Connecting-IP` (enable **only** behind Cloudflare Tunnel/Proxy on loopback). |
| `Vaultra__AllowStdioDelete` | `false` | Allow `memory_forget` & `memory_forget_batch` over local `--stdio` even when `allow_remote_delete` is `OFF`. |
| `Vaultra__ControlPlaneSqlitePath` | `data/vaultra-control.db` | Path to control-plane SQLite DB (OAuth, PATs, sessions, settings, audit logs). |
| `Vaultra__AuditLogRetentionDays` | `30` | Audit log retention window enforced hourly by `ControlPlaneCleanupService`. |
| `Vaultra__AuditLogMaxRows` | `100000` | Maximum retained audit log rows. |
| `Vaultra__Storage__Provider` | `sqlite` | Primary store: `sqlite`, `qdrant`, or `obsidian`. |
| `Vaultra__Storage__DefaultNamespace` | `default` | Default memory namespace (or primary Qdrant collection). |
| `Vaultra__Storage__StrictCategories` | `false` | Reject categories outside `AllowedCategories` (always `true` for `legacy-qdrant-flat`). |
| `Vaultra__Storage__Sqlite__DbPath` | `data/vaultra-store.db` | SQLite memory store file path. |
| `Vaultra__Storage__Qdrant__Url` | `http://127.0.0.1:6333` | Qdrant REST base URL. |
| `Vaultra__Storage__Qdrant__ApiKey` | *(empty)* | Qdrant `api-key` header credential. |
| `Vaultra__Storage__Qdrant__Profile` | `standard` | `standard` or `legacy-qdrant-flat`. |
| `Vaultra__Storage__Obsidian__VaultPath` | *(empty)* | Absolute path to Obsidian vault (Mode A Primary Store). |
| `Vaultra__Mirror__Obsidian__Enabled` | `false` | Enable one-way Markdown mirror (Mode B). |
| `Vaultra__Mirror__Obsidian__TargetPath` | *(empty)* | Destination folder for Mode B mirrored `.md` notes. |
| `Vaultra__Embedding__Provider` | `onnx` | Embedding engine: `onnx`, `ollama`, `openai`, `gemini`, or `none`. |
| `Vaultra__Embedding__Preset` | *(empty)* | Shorthand preset: `bge-small-en-v1.5`, `nomic-embed-text`, `gemini-embedding-001`, `text-embedding-3-small`, `none`. |
| `Vaultra__Embedding__Onnx__ModelDir` | `models/bge-small-en-v1.5-onnx-q` | Folder containing `model_optimized.onnx` and `vocab.txt`. |
| `Vaultra__Auth__OwnerPassphraseHash` | *(empty)* | PBKDF2-SHA256 hash generated by `vaultra hash-passphrase`. |
| `Vaultra__Auth__TokenPrefix` | `vlt_live_` | Prefix used when issuing new Static Bearer PATs. |
| `Vaultra__Auth__AcceptedPatPrefixes__0` | `vlt_live_` | Accepted PAT prefixes (add `__1=cmm_live_` during migration). |
| `VAULTRA_GITHUB_TOKEN` | *(unset)* | Optional GitHub Fine-Grained PAT (`Contents: Read-only`) for installers and `vaultra update` (fallback: `GITHUB_TOKEN`, `GH_TOKEN`). |

## Troubleshooting Common Issues {#troubleshooting-guide}

### ONNX Model Missing or SHA-256 Mismatch {#issue-onnx-missing}

**Symptom:** `vaultra doctor` reports `[WARN]` or `[FAIL]` for `Embedding (onnx)` with a missing model hint, or `download-model` fails integrity verification.

**Fix:** Re-download and verify both files cleanly:

```bash
vaultra download-model --preset bge-small-en-v1.5 --dir models/bge-small-en-v1.5-onnx-q --force
```

Ensure `Vaultra__Embedding__Onnx__ModelDir` points to the exact directory containing `model_optimized.onnx` and `vocab.txt`.

### Dashboard Login Disabled or 403 CSRF Errors {#issue-dashboard-login-csrf}

**Symptom:** Login returns `401`/`403` behind a reverse proxy or reports that Owner Passphrase is not configured.

**Fix:**
1. Generate and set `Vaultra__Auth__OwnerPassphraseHash` via `vaultra hash-passphrase`. If sourcing `.env` in Bash, wrap `pbkdf2-sha256$...` in **single quotes** (`'...'`) so `$` signs are not expanded as shell variables. (In `systemd` `EnvironmentFile`, unquoted works cleanly.)
2. Set `Vaultra__PublicBaseUrl` to the exact external origin you open in the browser (for example `https://memory.yourdomain.com`, with no trailing slash mismatch), include your domain in `AllowedHosts`, and set `Vaultra__TrustProxyHeaders=true`.

### Local stdio Client Fails to Parse JSON-RPC {#issue-stdio-jsonrpc}

**Symptom:** Claude Desktop or Cursor disconnects immediately when launching `vaultra --stdio`.

**Fix:**
1. Always pass an **absolute path** to `--config` because desktop IDEs often start child processes with `/` or the application bundle directory as their working directory.
2. Verify `db/migrations/` exists next to the `vaultra` binary (the one-liner installers handle this automatically via the `~/.local/bin/vaultra` wrapper).
3. Test interactively in a terminal: `vaultra doctor --config /absolute/path/to/vaultra.json`.

### OAuth 2.1 Redirect Rejected or Cross-Site Consent Prompt {#issue-oauth-redirect}

**Symptom:** `/oauth/authorize` rejects `redirect_uri` or prompts for your Owner Passphrase even though you are already signed into `/dashboard`.

**Fix:**
- **Rejected `redirect_uri`:** Add the client's exact callback pattern to `Vaultra.Auth.AllowedRedirectUriPatterns` in `vaultra.json` and restart Vaultra.
- **Passphrase prompt on consent page:** This is expected `SameSite=Strict` cookie hardening when redirected from an external domain like Google. Either enter your Owner Passphrase directly on `/oauth/authorize` or click **Approve** on the live SSE banner in your open `/dashboard` tab.

### memory_forget Returns REMOTE_DELETE_DISABLED {#issue-remote-delete}

**Symptom:** An AI agent receives `REMOTE_DELETE_DISABLED` (`HTTP 403`) when attempting to preview or delete a memory.

**Fix:** Remote deletion is intentionally `OFF` by default. Open **Dashboard → Providers & Setup** and toggle **AllowRemoteDelete Guardrail** ON (or set `Vaultra.AllowStdioDelete: true` for local `--stdio` clients). Remind the agent that `memory_forget` and `memory_forget_batch` still require a preview (`confirm: false`) followed by explicit confirmation (`confirm: true`).

### Obsidian Notes Skipped by VaultPathGuard {#issue-obsidian-guard}

**Symptom:** Certain Markdown files inside your Obsidian vault do not appear in Mode A search results.

**Fix:** Check three `VaultPathGuard` rules:
- Files inside dot-prefixed directories (`.obsidian/`, `.trash/`, `.git/`) are intentionally ignored.
- Symlinks, NTFS junctions, and reparse points inside the vault root are blocked for security. Copy real `.md` files into the vault rather than symlinking external paths.
- Individual `.md` files larger than **2 MiB** are skipped to protect RAM limits.

### HTTP 404 on install.ps1, install.sh, or vaultra update {#issue-private-repo-404}

**Symptom:** Installer or `vaultra update` exits with `HTTP 404` or `HTTP 403` rate limit from `api.github.com`.

**Fix:** If pulling from a private fork or hitting unauthenticated GitHub API rate limits (60 req/hr), export a Fine-Grained GitHub PAT with **`Contents: Read-only`** permission using the supported precedence chain:

```bash
export VAULTRA_GITHUB_TOKEN="<YOUR_FINE_GRAINED_PAT>"
vaultra update --check
```
