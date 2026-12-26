# Vaultra MCP — Step-by-Step Installation Guide

**English** · [Bahasa Indonesia](INSTALLATION.id.md)

This guide walks you through installing, configuring, and connecting **Vaultra MCP** across local desktops, Docker, source builds, and Ubuntu Linux VPS deployments.

---

## Option 1 — One-Liner CLI Installer & Prebuilt Binary (Fastest for Local Use)

No `.NET SDK` or `Node.js` required.

### Recommended: One-Liner Installer (Auto SHA-256 Verify + `PATH`)

- **Windows (PowerShell):**
  ```powershell
  irm https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.ps1 | iex
  ```
  Installs `vaultra.exe` + `db\migrations\*.sql` to `%LOCALAPPDATA%\Vaultra\bin` and adds it to your User `PATH`.
- **macOS / Linux:**
  ```bash
  curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
  ```
  Installs `vaultra` + `db/migrations/*.sql` to `~/.local/share/vaultra/bin` and creates an `exec` wrapper at `~/.local/bin/vaultra`.

> **Self-Update Anytime:** Run `vaultra update --check` or `vaultra update` (SHA-256 verified against `SHA256SUMS.txt`).

### Manual Archive Download (Offline / Air-Gapped)

1. **Download** the archive for your platform from **GitHub Releases** (`linux-x64`, `linux-arm64`, `win-x64`, `osx-arm64`) along with `SHA256SUMS.txt`.
2. **Verify integrity (recommended):**
   - Linux/macOS:
     ```bash
     sha256sum -c SHA256SUMS.txt --ignore-missing
     ```
   - Windows PowerShell:
     ```powershell
     Get-FileHash .\vaultra-v1.0.2-win-x64.zip -Algorithm SHA256
     ```
3. **Extract** the archive and add the folder to your `PATH` (keep the `db/migrations/` directory next to the `vaultra` binary).
4. **Initialize your starter config:**
   ```bash
   # Zero-dependency SQLite + FTS5 (works immediately):
   vaultra init --provider sqlite --embedding none

   # Or SQLite + offline ONNX semantic search:
   vaultra init --provider sqlite --embedding onnx --force
   vaultra download-model --preset bge-small-en-v1.5

   # Or Obsidian Vault as Primary Store:
   vaultra init --provider obsidian --embedding onnx --force
   ```
5. **Set your Dashboard Owner Passphrase** *(required for HTTP Operator Dashboard login)*:
   ```bash
   # Interactive masked prompt (recommended — avoids shell history):
   vaultra hash-passphrase

   # Or pipe via stdin for scripts/CI:
   printf '%s' "$OWNER_PASSPHRASE" | vaultra hash-passphrase --stdin
   ```
   Copy the output string into `Vaultra.Auth.OwnerPassphraseHash` inside `vaultra.json` (or env var `Vaultra__Auth__OwnerPassphraseHash`).
6. **Verify your setup:**
   ```bash
   vaultra doctor --config vaultra.json
   ```
7. **Run:**
   - HTTP + Dashboard (`http://127.0.0.1:8100/dashboard`): `vaultra --config vaultra.json`
   - Local `--stdio` MCP mode: `vaultra --stdio --config vaultra.json`

---

## Option 2 — Docker & Docker Compose

### Step 1: Prepare Environment
```bash
cp deploy/env.example deploy/.env
mkdir -p deploy/data deploy/models deploy/vault
```

Generate an owner passphrase hash (using Docker interactively so the passphrase never appears in shell history):
```bash
docker compose -f deploy/docker-compose.yml run --rm -it vaultra hash-passphrase
# Or non-interactively via stdin:
# printf '%s' "$OWNER_PASSPHRASE" | docker compose -f deploy/docker-compose.yml run --rm -T vaultra hash-passphrase --stdin
```
Paste the resulting hash into `Vaultra__Auth__OwnerPassphraseHash` in `deploy/.env`.

### Step 2: Start With Your Chosen Profile
```bash
# 1. Default zero-dependency SQLite profile (448 MB RAM limit):
docker compose -f deploy/docker-compose.yml up -d

# 2. With Qdrant vector database (pinned v1.21.0):
docker compose -f deploy/docker-compose.yml --profile qdrant up -d

# 3. With Ollama local embeddings:
docker compose -f deploy/docker-compose.yml --profile ollama up -d
```

### Step 3: Verify Health
```bash
curl -fsS http://127.0.0.1:8100/healthz
```
Open `http://127.0.0.1:8100/dashboard` and log in with your passphrase.

### Why `:latest` Is Used in Optional Ollama Profile & Starter Snippets
- `deploy/docker-compose.yml` uses `ollama/ollama:latest` in the optional local `ollama` profile so developers immediately get support for newly released local embedding models without manual compose edits.
- The Dashboard's **Providers & Setup → Docker Compose** starter snippet shows `ghcr.io/kevinap29/vaultra:latest` so first-time users can copy-paste and try the newest release immediately.
- **Production best practice:** Always replace `:latest` with an immutable semver tag or digest (for example `ghcr.io/kevinap29/vaultra:1.0.2`, `qdrant/qdrant:v1.21.0`, or `ollama/ollama:<specific-version>`) so upgrades are intentional and reproducible.

---

## Option 3 — Build From Source

### Prerequisites
- `.NET 10 SDK` (`10.0.404`+, see `global.json`)
- `Node.js 22+`

### Steps
```powershell
# 1. Clone repository
git clone https://github.com/kevinap29/vaultra.git
cd vaultra

# 2. Build static SvelteKit Operator Dashboard -> src/VaultraMcp.Server/wwwroot/
npm --prefix frontend ci
npm --prefix frontend run check
npm --prefix frontend run build

# 3. Build & test .NET 10 solution
dotnet build VaultraMcp.slnx -c Release
dotnet test VaultraMcp.slnx -c Release --no-build

# 4. Run locally
dotnet run --project src/VaultraMcp.Server -c Release -- init
dotnet run --project src/VaultraMcp.Server -c Release -- doctor
dotnet run --project src/VaultraMcp.Server -c Release
```

---

## Option 4 — Production Ubuntu VPS (`systemd --user` + Reverse Proxy)

Tuned for low-RAM Ubuntu Linux VPS (2 GB RAM) with glibc arena limits and cgroup v2 guardrails (`MemoryHigh=384M`, `MemoryMax=448M`, `MemorySwapMax=64M`).

1. **Install .NET 10 ASP.NET Core Runtime & enable linger:**
   ```bash
   sudo apt-get update && sudo apt-get install -y aspnetcore-runtime-10.0
   sudo loginctl enable-linger "$USER"
   ```
2. **Prepare runtime directories:**
   ```bash
   mkdir -p ~/vaultra/current ~/vaultra/shared/data ~/vaultra/shared/models
   chmod 700 ~/vaultra/shared/data
   ```
3. **Publish/copy `vaultra` build artifacts** into `~/vaultra/current/` (including `wwwroot/` and `db/migrations/`).
4. **(Optional) Download SHA-256 verified ONNX model:**
   ```bash
   chmod +x deploy/scripts/download-onnx-model.sh
   ./deploy/scripts/download-onnx-model.sh ~/vaultra/shared/models/bge-small-en-v1.5-onnx-q
   ```
5. **Create `~/vaultra/shared/.env`** from `deploy/env.example` (`chmod 600`):
   - Set `AllowedHosts=memory.yourdomain.com;127.0.0.1;localhost`
   - Set `Vaultra__PublicBaseUrl=https://memory.yourdomain.com`
   - Set `Vaultra__TrustProxyHeaders=true` (and `Vaultra__TrustCloudflareHeaders=true` **only** if behind Cloudflare Tunnel)
   - Set `Vaultra__Auth__OwnerPassphraseHash=<hash>`
6. **Install and start systemd user unit:**
   ```bash
   mkdir -p ~/.config/systemd/user
   cp deploy/systemd/vaultra.service ~/.config/systemd/user/vaultra.service
   systemctl --user daemon-reload
   systemctl --user enable --now vaultra.service
   curl -fsS http://127.0.0.1:8100/healthz
   ```
7. **Point your reverse proxy (Cloudflare Tunnel / Caddy / Nginx)** to `http://127.0.0.1:8100`. Never enable HTTPS redirection inside Kestrel (`UseHttpsRedirection` is intentionally disabled).

---

## Connecting AI Clients & Obsidian

### 1. Claude Desktop (`--stdio`)
Add to `claude_desktop_config.json`:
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

### 2. Cursor / Windsurf (`--stdio` or Remote HTTP)
- **Local (`--stdio`):** Use the same JSON block as Claude Desktop in `.cursor/mcp.json`.
- **Remote HTTP (PAT):** Open Dashboard → **Auth & Connectors** → create a Static Bearer PAT (`vlt_live_*`) and configure:
  ```json
  {
    "mcpServers": {
      "vaultra": {
        "url": "https://memory.yourdomain.com/mcp",
        "headers": {
          "Authorization": "Bearer vlt_live_<YOUR_PAT>"
        }
      }
    }
  }
  ```

### 3. Gemini Web Custom MCP Connector (Built-in OAuth 2.1 + PKCE `S256`)
1. Open `https://memory.yourdomain.com/dashboard` and log in.
2. Go to **Auth & Connectors** → copy **MCP Server URL** (`.../mcp`), **Client ID**, and click **Rotate Secret** for a one-time **Client Secret**.
3. Paste them into **Gemini Web → Custom MCP Connector** and click **Connect**.
4. Approve the consent request on `/oauth/authorize` (enter your Owner Passphrase if redirected cross-site due to `SameSite=Strict`, or click **Approve** directly in the live Dashboard banner).
5. **Custom OAuth Redirect URIs:** By default, `Vaultra.Auth.AllowedRedirectUriPatterns` allows `https://*.google.com/*` plus loopback callbacks (`http://127.0.0.1:*/*`, `http://localhost:*/*`, `http://[::1]:*/*`). If you connect another hosted web OAuth client, add its exact callback origin pattern explicitly in `vaultra.json` (avoid broad multi-tenant wildcards such as `*.googleusercontent.com`).

### 4. Obsidian Integration (Mode A Primary vs Mode B Mirror)
- **Mode A (Vault as Primary Store):** Set `"Provider": "obsidian"` and `"VaultPath": "/path/to/YourVault"` in `vaultra.json`.
- **Mode B (One-Way Mirror alongside SQLite/Qdrant):** Keep `"Provider": "sqlite"` (or `"qdrant"`) and set `"Mirror": { "Obsidian": { "Enabled": true, "TargetPath": "/path/to/YourVault/VaultraMirror" } }`.
- Full provider details: [docs/PROVIDERS.md](PROVIDERS.md).
- Migrating from `central-memory-mcp`: [docs/MIGRATION-FROM-CENTRAL-MEMORY.md](MIGRATION-FROM-CENTRAL-MEMORY.md).
