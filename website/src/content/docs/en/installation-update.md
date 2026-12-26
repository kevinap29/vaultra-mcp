---
slug: installation-update
group: getting-started
title: "Installation, Self-Update & VPS"
lead: Complete guide to installing Vaultra MCP via one-liner scripts, manual archives, Docker Compose profiles, Ubuntu systemd VPS, source builds, and SHA-256 verified self-updates.
keywords:
  - installation
  - self-update
  - vaultra update
  - docker compose
  - systemd
  - ubuntu vps
  - reverse proxy
headings:
  - id: one-liner-installer
    text: One-Liner CLI Installer
    level: 2
  - id: installer-env-options
    text: Installer Environment Variables & Private Repos
    level: 3
  - id: manual-archive-install
    text: Manual Archive Installation (Offline / Air-Gapped)
    level: 2
  - id: self-update
    text: Self-Updating with vaultra update
    level: 2
  - id: docker-compose
    text: Docker & Docker Compose Profiles
    level: 2
  - id: docker-image-tags
    text: "Image Tags (:latest vs Pinned Versions)"
    level: 3
  - id: ubuntu-vps-systemd
    text: Production Ubuntu VPS (systemd --user & Reverse Proxy)
    level: 2
  - id: reverse-proxy-config
    text: Reverse Proxy Configuration (Cloudflare Tunnel, Caddy, Nginx)
    level: 3
  - id: build-from-source
    text: Building from Source
    level: 2
---

## One-Liner CLI Installer {#one-liner-installer}

Vaultra MCP publishes standalone single-file binaries for **`win-x64`**, **`linux-x64`**, **`linux-arm64`**, and **`osx-arm64`** on GitHub Releases (`https://github.com/kevinap29/vaultra`). Both installers enforce HTTPS-only GitHub host allowlists, strip `Authorization` headers across CDN redirects, reject Zip-Slip/symlink archive entries, and verify `SHA256SUMS.txt` fail-closed.

**Windows (PowerShell 5.1 / PowerShell 7+):**

```powershell
irm https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.ps1 | iex
```

- Installs `vaultra.exe` and `db\migrations\*.sql` to `%LOCALAPPDATA%\Vaultra\bin`.
- Automatically appends `%LOCALAPPDATA%\Vaultra\bin` to your User `PATH`.
- Performs an atomic bundle swap using `.vaultra-bundle-manifest.json` so partial upgrades never leave broken binaries.

**macOS (Apple Silicon) & Linux (`x86_64` / `arm64`):**

```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
```

- Installs `vaultra` and `db/migrations/*.sql` to `~/.local/share/vaultra/bin`.
- Creates a lightweight `exec` wrapper at `~/.local/bin/vaultra` so `AppContext.BaseDirectory` always resolves sibling `db/migrations/*.sql` files reliably.
- On macOS (`Darwin`), clears `com.apple.quarantine` and applies an ad-hoc `codesign --force --sign -` signature automatically.

### Installer Environment Variables & Private Repos {#installer-env-options}

Customize installation paths, target versions, or authenticate against private mirrors/rate-limited GitHub APIs using environment variables:

| Variable | Default | Purpose |
| :--- | :--- | :--- |
| `VAULTRA_VERSION` | `latest` | Pin a specific release tag (for example `v1.0.2`). |
| `VAULTRA_INSTALL_DIR` | `%LOCALAPPDATA%\Vaultra\bin` (Win) / `~/.local/share/vaultra/bin` (Unix) | Directory containing the `vaultra` binary and `db/migrations/`. |
| `VAULTRA_BIN_DIR` | `~/.local/bin` (Unix only) | Directory where the `vaultra` `exec` wrapper is placed. |
| `VAULTRA_REPO` | `kevinap29/vaultra` | Override `owner/repo` for private forks or mirrors. |
| `VAULTRA_GITHUB_TOKEN` | *(unset)* | Highest-precedence Fine-Grained GitHub PAT (`Contents: Read-only`). |
| `GITHUB_TOKEN` | *(unset)* | Fallback GitHub token if `VAULTRA_GITHUB_TOKEN` is unset. |
| `GH_TOKEN` | *(unset)* | Secondary fallback GitHub token (matches GitHub CLI convention). |

Token precedence across `install.ps1`, `install.sh`, and `vaultra update` is strictly:

```text
VAULTRA_GITHUB_TOKEN -> GITHUB_TOKEN -> GH_TOKEN
```

**Example (installing a pinned version with a GitHub token on Linux/macOS):**

```bash
export VAULTRA_VERSION="v1.0.2"
export VAULTRA_GITHUB_TOKEN="<YOUR_FINE_GRAINED_PAT>"
curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
```

> **Security:** In `install.sh`, the token is streamed to `curl -K -` via stdin rather than CLI arguments so it is never exposed in `ps` process listings.

## Manual Archive Installation (Offline / Air-Gapped) {#manual-archive-install}

1. Download the archive for your platform from `https://github.com/kevinap29/vaultra/releases` alongside `SHA256SUMS.txt`:
   - `vaultra-v1.0.2-win-x64.zip`
   - `vaultra-v1.0.2-linux-x64.tar.gz`
   - `vaultra-v1.0.2-linux-arm64.tar.gz`
   - `vaultra-v1.0.2-osx-arm64.tar.gz`
2. Verify the archive checksum before extraction:

```bash
# Linux / macOS
sha256sum -c SHA256SUMS.txt --ignore-missing
```

```powershell
# Windows PowerShell
Get-FileHash .\vaultra-v1.0.2-win-x64.zip -Algorithm SHA256
```

3. Extract the archive into a dedicated folder and keep the bundled `db/migrations/` directory next to the `vaultra` binary.
4. Add the extracted directory to your `PATH`, then run `vaultra init` and `vaultra doctor`.

## Self-Updating with vaultra update {#self-update}

Standalone binaries installed via the one-liner scripts or manual archives include a hardened built-in self-updater:

```bash
# Check whether a newer GitHub Release is available (no download)
vaultra update --check

# Interactive upgrade to the latest release
vaultra update

# Non-interactive upgrade (skips [y/N] confirmation prompt)
vaultra update --yes

# Install or pin a specific SemVer release tag
vaultra update --version v1.0.2 --yes
```

How `vaultra update` protects your installation:

- **Fail-Closed SHA-256 Verification:** Aborts immediately if `SHA256SUMS.txt` is missing or if constant-time hash comparison (`CryptographicOperations.FixedTimeEquals`) fails.
- **Host-Scoped Auth & Redirect Stripping:** Sends `VAULTRA_GITHUB_TOKEN` / `GITHUB_TOKEN` / `GH_TOKEN` only to `api.github.com` and strips `Authorization` when following redirects to `objects.githubusercontent.com` or `release-assets.githubusercontent.com`. Passing tokens via `--token` is intentionally rejected.
- **Atomic Swap & Rollback:** Stages the updated `vaultra` binary and `db/migrations/*.sql` files together and rolls both back if any filesystem error occurs. Stale `.old` Windows binaries are cleaned automatically on the next startup.

> **Note:** `vaultra update` applies to standalone published binaries. If you run Vaultra via Docker or `dotnet run`, update your container image tag or pull from Git instead.

## Docker & Docker Compose Profiles {#docker-compose}

The repository ships a hardened 3-stage `deploy/Dockerfile` (read-only `/app` binaries, writable `/app/data`, `/app/models`, `/app/vault`) and `deploy/docker-compose.yml` enforcing `cap_drop: [ALL]`, `no-new-privileges:true`, and `mem_limit: 448m`.

```bash
# 1. Create local env file and persistent host directories
cp deploy/env.example deploy/.env
mkdir -p deploy/data deploy/models deploy/vault

# 2. Generate OwnerPassphraseHash inside the container (masked prompt)
docker compose -f deploy/docker-compose.yml run --rm -it vaultra hash-passphrase

# Or pipe via stdin for non-interactive automation:
# printf '%s' "$OWNER_PASSPHRASE" | docker compose -f deploy/docker-compose.yml run --rm -T vaultra hash-passphrase --stdin
```

Paste the generated hash into `Vaultra__Auth__OwnerPassphraseHash` inside `deploy/.env`, then start your preferred Compose profile:

```bash
# Default zero-dependency SQLite profile (binds 127.0.0.1:8100)
docker compose -f deploy/docker-compose.yml up -d

# With Qdrant vector database (qdrant/qdrant:v1.21.0, 300 MB limit)
docker compose -f deploy/docker-compose.yml --profile qdrant up -d

# With local Ollama embeddings (2048 MB limit)
docker compose -f deploy/docker-compose.yml --profile ollama up -d
```

Verify container health:

```bash
curl -fsS http://127.0.0.1:8100/healthz
```

### Image Tags (:latest vs Pinned Versions) {#docker-image-tags}

- **Production deployments:** Always pin immutable SemVer tags such as `ghcr.io/kevinap29/vaultra:1.0.2` (the default in `deploy/docker-compose.yml`) and `qdrant/qdrant:v1.21.0`, or an exact `@sha256:...` digest, for deterministic rollouts.
- **Local onboarding & Ollama:** The Dashboard's quick-start Docker snippet displays `ghcr.io/kevinap29/vaultra:latest` for frictionless trials, and the optional `ollama` profile uses `ollama/ollama:latest` so developers receive newly released embedding models without editing Compose files.

## Production Ubuntu VPS (systemd --user & Reverse Proxy) {#ubuntu-vps-systemd}

`deploy/systemd/vaultra.service` is tuned for 2 GB RAM Ubuntu Linux VPS hosts using workstation GC, glibc arena caps, and cgroup v2 memory guardrails (`MemoryHigh=384M`, `MemoryMax=448M`, `MemorySwapMax=64M`).

1. Install the `.NET 10` ASP.NET Core Runtime and enable `systemd --user` lingering:

```bash
sudo apt-get update && sudo apt-get install -y aspnetcore-runtime-10.0
sudo loginctl enable-linger "$USER"
```

2. Create runtime directories with restricted permissions:

```bash
mkdir -p ~/vaultra/current ~/vaultra/shared/data ~/vaultra/shared/models
chmod 700 ~/vaultra/shared/data
```

3. Copy published artifacts (`vaultra.dll`, `wwwroot/`, and `db/migrations/`) into `~/vaultra/current/`.
4. *(Optional)* Download the SHA-256 verified ONNX model:

```bash
chmod +x deploy/scripts/download-onnx-model.sh
./deploy/scripts/download-onnx-model.sh ~/vaultra/shared/models/bge-small-en-v1.5-onnx-q
```

5. Create `~/vaultra/shared/.env` (`chmod 600 ~/vaultra/shared/.env`) from `deploy/env.example`:

```ini
AllowedHosts=memory.yourdomain.com;127.0.0.1;localhost
Vaultra__PublicBaseUrl=https://memory.yourdomain.com
Vaultra__ListenHost=127.0.0.1
Vaultra__ListenPort=8100
Vaultra__TrustProxyHeaders=true
Vaultra__TrustCloudflareHeaders=true
Vaultra__ControlPlaneSqlitePath=/home/ubuntu/vaultra/shared/data/vaultra-control.db
Vaultra__Storage__Provider=sqlite
Vaultra__Storage__Sqlite__DbPath=/home/ubuntu/vaultra/shared/data/vaultra-store.db
Vaultra__Embedding__Provider=onnx
Vaultra__Embedding__Onnx__ModelDir=/home/ubuntu/vaultra/shared/models/bge-small-en-v1.5-onnx-q
Vaultra__Auth__OwnerPassphraseHash=pbkdf2-sha256$<ITERATIONS>$<SALT>$<HASH>
```

> **Warning:** Set `Vaultra__TrustCloudflareHeaders=true` **only** when traffic arrives through Cloudflare Tunnel or Cloudflare Proxy on loopback. Leave it `false` behind Nginx or Caddy alone.

6. Install and start `deploy/systemd/vaultra.service`:

```bash
mkdir -p ~/.config/systemd/user
cp deploy/systemd/vaultra.service ~/.config/systemd/user/vaultra.service
systemctl --user daemon-reload
systemctl --user enable --now vaultra.service
systemctl --user status vaultra.service
curl -fsS http://127.0.0.1:8100/healthz
```

Key directives inside `deploy/systemd/vaultra.service`:

```ini
[Service]
WorkingDirectory=%h/vaultra/current
EnvironmentFile=%h/vaultra/shared/.env
Environment=DOTNET_gcServer=0
Environment=DOTNET_GCHeapHardLimit=0xC000000
Environment=MALLOC_ARENA_MAX=2
Environment=MALLOC_MMAP_THRESHOLD_=131072
Environment=MALLOC_TRIM_THRESHOLD_=131072
ExecStart=/usr/bin/dotnet %h/vaultra/current/vaultra.dll
UMask=0077
NoNewPrivileges=true
MemoryHigh=384M
MemoryMax=448M
MemorySwapMax=64M
SyslogIdentifier=vaultra
```

### Reverse Proxy Configuration (Cloudflare Tunnel, Caddy, Nginx) {#reverse-proxy-config}

Keep Kestrel bound strictly to `127.0.0.1:8100`. Vaultra intentionally disables `UseHttpsRedirection()` so reverse proxies handle TLS termination cleanly without redirect loops on `/mcp` or OAuth discovery endpoints.

**Caddy (`Caddyfile`):**

```text
memory.yourdomain.com {
    reverse_proxy 127.0.0.1:8100 {
        flush_interval -1
    }
}
```

**Nginx (with SSE buffering disabled for `/admin/api/events`):**

```text
server {
    listen 443 ssl http2;
    server_name memory.yourdomain.com;

    location / {
        proxy_pass http://127.0.0.1:8100;
        proxy_http_version 1.1;
        proxy_set_header Host $host;
        proxy_set_header X-Forwarded-For $proxy_add_x_forwarded_for;
        proxy_set_header X-Forwarded-Proto $scheme;
        proxy_buffering off;
        proxy_read_timeout 3600s;
    }
}
```

**Cloudflare Tunnel (`config.yml`):**

```yaml
ingress:
  - hostname: memory.yourdomain.com
    service: http://127.0.0.1:8100
  - service: http_status:404
```

## Building from Source {#build-from-source}

Prerequisites:

- **.NET 10 SDK** (`10.0.404`+, pinned in `global.json`)
- **Node.js 22+**

```powershell
# 1. Clone the repository
git clone https://github.com/kevinap29/vaultra.git
cd vaultra

# 2. Build embedded SvelteKit Operator Dashboard -> src/VaultraMcp.Server/wwwroot/
npm --prefix frontend ci
npm --prefix frontend run check
npm --prefix frontend run build

# 3. Build & run the full .NET 10 test suite (85/85 passing)
dotnet build VaultraMcp.slnx -c Release
dotnet test VaultraMcp.slnx -c Release --no-build

# 4. Run locally
dotnet run --project src/VaultraMcp.Server -c Release -- init
dotnet run --project src/VaultraMcp.Server -c Release -- doctor
dotnet run --project src/VaultraMcp.Server -c Release
```
