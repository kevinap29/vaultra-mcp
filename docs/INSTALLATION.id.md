# Vaultra MCP — Panduan Instalasi Langkah demi Langkah

[English](INSTALLATION.md) · **Bahasa Indonesia**

Panduan ini membahas instalasi, konfigurasi awal, dan cara menyambungkan **Vaultra MCP** di laptop lokal, Docker, build dari source, maupun Ubuntu VPS produksi.

---

## Opsi 1 — One-Liner CLI Installer & Prebuilt Binary (Paling Cepat untuk Lokal)

Tidak butuh `.NET SDK` atau `Node.js`.

### Disarankan: One-Liner Installer (Auto Verifikasi SHA-256 + `PATH`)

- **Windows (PowerShell):**
  ```powershell
  irm https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.ps1 | iex
  ```
  Memasang `vaultra.exe` + `db\migrations\*.sql` ke `%LOCALAPPDATA%\Vaultra\bin` dan menambahkannya ke User `PATH`.
- **macOS / Linux:**
  ```bash
  curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
  ```
  Memasang `vaultra` + `db/migrations/*.sql` ke `~/.local/share/vaultra/bin` beserta wrapper `exec` di `~/.local/bin/vaultra`.

> **Self-Update Kapan Saja:** Jalankan `vaultra update --check` atau `vaultra update` (terverifikasi SHA-256 terhadap `SHA256SUMS.txt`).

### Unduh Manual (Offline / Air-Gapped)

1. **Unduh** arsip binary sesuai OS kamu dari **GitHub Releases** (`linux-x64`, `linux-arm64`, `win-x64`, `osx-arm64`) beserta `SHA256SUMS.txt`.
2. **Verifikasi checksum SHA-256 (disarankan):**
   - Linux/macOS:
     ```bash
     sha256sum -c SHA256SUMS.txt --ignore-missing
     ```
   - Windows PowerShell:
     ```powershell
     Get-FileHash .\vaultra-v1.0.2-win-x64.zip -Algorithm SHA256
     ```
3. **Ekstrak** arsip dan masukkan foldernya ke `PATH` (pastikan folder `db/migrations/` tetap berdampingan dengan binary `vaultra`).
4. **Buat konfigurasi starter (`vaultra.json`):**
   ```bash
   # Default tanpa dependensi (SQLite + FTS5 langsung jalan):
   vaultra init --provider sqlite --embedding none

   # Atau SQLite + ONNX lokal offline (semantic + hybrid RRF):
   vaultra init --provider sqlite --embedding onnx --force
   vaultra download-model --preset bge-small-en-v1.5

   # Atau Obsidian Vault sebagai Primary Store:
   vaultra init --provider obsidian --embedding onnx --force
   ```
5. **Buat hash Owner Passphrase** *(untuk login ke Operator Dashboard HTTP)*:
   ```bash
   # Prompt interaktif bermasker (disarankan — tidak masuk shell history):
   vaultra hash-passphrase

   # Atau pipe via stdin untuk skrip/otomasi:
   printf '%s' "$OWNER_PASSPHRASE" | vaultra hash-passphrase --stdin
   ```
   Salin hasil hash ke `Vaultra.Auth.OwnerPassphraseHash` di `vaultra.json` (atau env `Vaultra__Auth__OwnerPassphraseHash`).
6. **Cek diagnostik:**
   ```bash
   vaultra doctor --config vaultra.json
   ```
7. **Jalankan:**
   - HTTP + Dashboard (`http://127.0.0.1:8100/dashboard`): `vaultra --config vaultra.json`
   - Mode lokal `--stdio`: `vaultra --stdio --config vaultra.json`

---

## Opsi 2 — Docker & Docker Compose

### Langkah 1: Siapkan Environment
```bash
cp deploy/env.example deploy/.env
mkdir -p deploy/data deploy/models deploy/vault
```

Buat hash passphrase secara interaktif lewat container (tidak terekam di shell history):
```bash
docker compose -f deploy/docker-compose.yml run --rm -it vaultra hash-passphrase
# Atau via stdin:
# printf '%s' "$OWNER_PASSPHRASE" | docker compose -f deploy/docker-compose.yml run --rm -T vaultra hash-passphrase --stdin
```
Tempelkan hash ke `Vaultra__Auth__OwnerPassphraseHash` di `deploy/.env`.

### Langkah 2: Jalankan Sesuai Profil
```bash
# 1. Profil default SQLite tanpa DB eksternal (limit RAM 448 MB):
docker compose -f deploy/docker-compose.yml up -d

# 2. Dengan Qdrant vector database (pinned v1.21.0):
docker compose -f deploy/docker-compose.yml --profile qdrant up -d

# 3. Dengan Ollama lokal:
docker compose -f deploy/docker-compose.yml --profile ollama up -d
```

### Langkah 3: Verifikasi
```bash
curl -fsS http://127.0.0.1:8100/healthz
```
Buka `http://127.0.0.1:8100/dashboard` dan login memakai passphrase kamu.

### Kenapa `:latest` Dipakai di Profil Opsional Ollama & Snippet Starter?
- `deploy/docker-compose.yml` memakai `ollama/ollama:latest` pada profil lokal `ollama` supaya developer langsung mendapat dukungan model embedding baru tanpa harus rutin mengedit compose file.
- Tab **Providers & Setup → Docker Compose** di Dashboard menampilkan `ghcr.io/kevinap29/vaultra:latest` sebagai snippet starter agar pengguna baru mudah langsung mencoba rilis terbaru.
- **Praktik terbaik produksi:** Selalu ganti `:latest` dengan tag semver permanen atau digest (mis. `ghcr.io/kevinap29/vaultra:1.0.2`, `qdrant/qdrant:v1.21.0`, atau `ollama/ollama:<versi-spesifik>`) agar deployment selalu konsisten dan reproducible.

---

## Opsi 3 — Build dari Source

### Prasyarat
- `.NET 10 SDK` (`10.0.404`+, lihat `global.json`)
- `Node.js 22+`

### Langkah-Langkah
```powershell
# 1. Clone repo
git clone https://github.com/kevinap29/vaultra.git
cd vaultra

# 2. Build static SvelteKit Operator Dashboard -> src/VaultraMcp.Server/wwwroot/
npm --prefix frontend ci
npm --prefix frontend run check
npm --prefix frontend run build

# 3. Build & jalankan seluruh unit/integration test (.NET 10)
dotnet build VaultraMcp.slnx -c Release
dotnet test VaultraMcp.slnx -c Release --no-build

# 4. Jalankan lokal
dotnet run --project src/VaultraMcp.Server -c Release -- init
dotnet run --project src/VaultraMcp.Server -c Release -- doctor
dotnet run --project src/VaultraMcp.Server -c Release
```

---

## Opsi 4 — VPS Ubuntu Produksi (`systemd --user` + Reverse Proxy)

Dioptimalkan untuk VPS Linux Ubuntu RAM 2 GB dengan batas glibc arena dan cgroup v2 (`MemoryHigh=384M`, `MemoryMax=448M`, `MemorySwapMax=64M`).

1. **Install .NET 10 ASP.NET Core Runtime & aktifkan linger:**
   ```bash
   sudo apt-get update && sudo apt-get install -y aspnetcore-runtime-10.0
   sudo loginctl enable-linger "$USER"
   ```
2. **Siapkan direktori runtime:**
   ```bash
   mkdir -p ~/vaultra/current ~/vaultra/shared/data ~/vaultra/shared/models
   chmod 700 ~/vaultra/shared/data
   ```
3. **Salin hasil publish `vaultra`** ke `~/vaultra/current/` (beserta `wwwroot/` dan `db/migrations/`).
4. **(Opsional) Unduh model ONNX terverifikasi SHA-256:**
   ```bash
   chmod +x deploy/scripts/download-onnx-model.sh
   ./deploy/scripts/download-onnx-model.sh ~/vaultra/shared/models/bge-small-en-v1.5-onnx-q
   ```
5. **Buat `~/vaultra/shared/.env`** dari `deploy/env.example` (`chmod 600`):
   - Isi `AllowedHosts=memory.domainkamu.com;127.0.0.1;localhost`
   - Isi `Vaultra__PublicBaseUrl=https://memory.domainkamu.com`
   - Set `Vaultra__TrustProxyHeaders=true` (dan `Vaultra__TrustCloudflareHeaders=true` **hanya** jika berada di belakang Cloudflare Tunnel)
   - Isi `Vaultra__Auth__OwnerPassphraseHash=<hash>`
6. **Pasang & jalankan unit `systemd --user`:**
   ```bash
   mkdir -p ~/.config/systemd/user
   cp deploy/systemd/vaultra.service ~/.config/systemd/user/vaultra.service
   systemctl --user daemon-reload
   systemctl --user enable --now vaultra.service
   curl -fsS http://127.0.0.1:8100/healthz
   ```
7. **Arahkan reverse proxy (Cloudflare Tunnel / Caddy / Nginx)** ke `http://127.0.0.1:8100`.

---

## Menyambungkan AI Client & Obsidian

### 1. Claude Desktop (`--stdio`)
Tambahkan ke `claude_desktop_config.json`:
```json
{
  "mcpServers": {
    "vaultra": {
      "command": "vaultra",
      "args": ["--stdio", "--config", "/path/absolut/ke/vaultra.json"]
    }
  }
}
```

### 2. Cursor / Windsurf (`--stdio` atau Remote HTTP)
- **Lokal (`--stdio`):** Gunakan blok JSON yang sama dengan Claude Desktop di `.cursor/mcp.json`.
- **Remote HTTP (Static PAT):** Buka Dashboard → **Auth & Connectors** → buat Static Bearer PAT (`vlt_live_*`), lalu pasang:
  ```json
  {
    "mcpServers": {
      "vaultra": {
        "url": "https://memory.domainkamu.com/mcp",
        "headers": {
          "Authorization": "Bearer vlt_live_<PAT_KAMU>"
        }
      }
    }
  }
  ```

### 3. Gemini Web Custom MCP Connector (Built-in OAuth 2.1 + PKCE `S256`)
1. Buka `https://memory.domainkamu.com/dashboard` dan login.
2. Masuk tab **Auth & Connectors** → salin **MCP Server URL** (`.../mcp`), **Client ID**, dan klik **Rotate Secret** untuk mendapatkan **Client Secret** sekali tampil.
3. Masukkan ketiganya di **Gemini Web → Custom MCP Connector** lalu klik **Connect**.
4. Setujui consent di `/oauth/authorize` (masukkan Owner Passphrase saat redirect lintas-situs karena proteksi cookie `SameSite=Strict`, atau klik **Approve** langsung dari banner live di Dashboard).
5. **Custom OAuth Redirect URI:** Secara default, `Vaultra.Auth.AllowedRedirectUriPatterns` mengizinkan `https://*.google.com/*` dan callback loopback (`http://127.0.0.1:*/*`, `http://localhost:*/*`, `http://[::1]:*/*`). Jika kamu memakai web client OAuth hosted lain, tambahkan pola origin callback-nya secara eksplisit di `vaultra.json` (hindari wildcard multi-tenant yang terlalu luas seperti `*.googleusercontent.com`).

### 4. Integrasi Obsidian (Mode A Primary vs Mode B Mirror)
- **Mode A (Vault sebagai Primary Store):** Set `"Provider": "obsidian"` dan `"VaultPath": "/path/ke/VaultKamu"` di `vaultra.json`.
- **Mode B (One-Way Mirror bersama SQLite/Qdrant):** Tetap gunakan `"Provider": "sqlite"` (atau `"qdrant"`) dan aktifkan `"Mirror": { "Obsidian": { "Enabled": true, "TargetPath": "/path/ke/VaultKamu/VaultraMirror" } }`.
- Detail lengkap provider: [docs/PROVIDERS.md](PROVIDERS.md).
- Migrasi dari `central-memory-mcp`: [docs/MIGRATION-FROM-CENTRAL-MEMORY.md](MIGRATION-FROM-CENTRAL-MEMORY.md).
