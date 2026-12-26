---
slug: installation-update
group: getting-started
title: "Instalasi, Self-Update & VPS"
lead: Panduan lengkap memasang Vaultra MCP lewat skrip one-liner, arsip manual, profil Docker Compose, Ubuntu systemd VPS, build dari source, serta self-update terverifikasi SHA-256.
keywords:
  - instalasi
  - self-update
  - vaultra update
  - docker compose
  - systemd
  - ubuntu vps
  - reverse proxy
headings:
  - id: one-liner-installer
    text: Installer CLI Satu Baris (One-Liner)
    level: 2
  - id: installer-env-options
    text: Variabel Lingkungan Installer & Repositori Privat
    level: 3
  - id: manual-archive-install
    text: Instalasi Arsip Manual (Offline / Air-Gapped)
    level: 2
  - id: self-update
    text: Pembaruan Otomatis dengan vaultra update
    level: 2
  - id: docker-compose
    text: Profil Docker & Docker Compose
    level: 2
  - id: docker-image-tags
    text: "Tag Image Docker (:latest vs Pin Versi)"
    level: 3
  - id: ubuntu-vps-systemd
    text: VPS Ubuntu Produksi (systemd --user & Reverse Proxy)
    level: 2
  - id: reverse-proxy-config
    text: Konfigurasi Reverse Proxy (Cloudflare Tunnel, Caddy, Nginx)
    level: 3
  - id: build-from-source
    text: Build dari Source Code
    level: 2
---

## Installer CLI Satu Baris (One-Liner) {#one-liner-installer}

Vaultra MCP merilis binary mandiri *single-file* untuk **`win-x64`**, **`linux-x64`**, **`linux-arm64`**, dan **`osx-arm64`** di GitHub Releases (`https://github.com/kevinap29/vaultra`). Kedua skrip installer menerapkan daftar izin host HTTPS GitHub, menghapus header `Authorization` saat redirect ke CDN, menolak entri Zip-Slip/symlink, serta memverifikasi `SHA256SUMS.txt` secara *fail-closed*.

**Windows (PowerShell 5.1 / PowerShell 7+):**

```powershell
irm https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.ps1 | iex
```

- Memasang `vaultra.exe` dan `db\migrations\*.sql` ke `%LOCALAPPDATA%\Vaultra\bin`.
- Menambahkan `%LOCALAPPDATA%\Vaultra\bin` secara otomatis ke User `PATH`.
- Melakukan pertukaran bundel atomik menggunakan `.vaultra-bundle-manifest.json` sehingga upgrade yang terputus tidak pernah meninggalkan binary rusak.

**macOS (Apple Silicon) & Linux (`x86_64` / `arm64`):**

```bash
curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
```

- Memasang `vaultra` dan `db/migrations/*.sql` ke `~/.local/share/vaultra/bin`.
- Membuat wrapper `exec` ringan di `~/.local/bin/vaultra` agar `AppContext.BaseDirectory` selalu menemukan file `db/migrations/*.sql` di sebelahnya.
- Di macOS (`Darwin`), otomatis membersihkan atribut `com.apple.quarantine` dan menerapkan tanda tangan ad-hoc `codesign --force --sign -`.

### Variabel Lingkungan Installer & Repositori Privat {#installer-env-options}

Kamu bisa mengubah lokasi instalasi, mengunci versi tertentu, atau memasok token GitHub untuk repositori privat maupun batas rate GitHub API melalui variabel lingkungan:

| Variabel | Default | Fungsi |
| :--- | :--- | :--- |
| `VAULTRA_VERSION` | `latest` | Pin tag rilis spesifik (contoh: `v1.0.2`). |
| `VAULTRA_INSTALL_DIR` | `%LOCALAPPDATA%\Vaultra\bin` (Win) / `~/.local/share/vaultra/bin` (Unix) | Direktori tujuan binary `vaultra` dan `db/migrations/`. |
| `VAULTRA_BIN_DIR` | `~/.local/bin` (khusus Unix) | Direktori tempat wrapper `exec` `vaultra` dibuat. |
| `VAULTRA_REPO` | `kevinap29/vaultra` | Ganti `owner/repo` untuk fork atau mirror privat. |
| `VAULTRA_GITHUB_TOKEN` | *(kosong)* | Prioritas tertinggi Fine-Grained GitHub PAT (`Contents: Read-only`). |
| `GITHUB_TOKEN` | *(kosong)* | Fallback token GitHub jika `VAULTRA_GITHUB_TOKEN` tidak disetel. |
| `GH_TOKEN` | *(kosong)* | Fallback sekunder token GitHub (sesuai konvensi GitHub CLI). |

Urutan prioritas token pada `install.ps1`, `install.sh`, dan `vaultra update` adalah:

```text
VAULTRA_GITHUB_TOKEN -> GITHUB_TOKEN -> GH_TOKEN
```

**Contoh (memasang versi spesifik dengan token GitHub di Linux/macOS):**

```bash
export VAULTRA_VERSION="v1.0.2"
export VAULTRA_GITHUB_TOKEN="<FINE_GRAINED_PAT_KAMU>"
curl -fsSL https://raw.githubusercontent.com/kevinap29/vaultra/main/scripts/install.sh | bash
```

> **Keamanan:** Pada `install.sh`, token dialirkan ke `curl -K -` lewat stdin sehingga tidak pernah muncul di daftar argumen proses (`ps`).

## Instalasi Arsip Manual (Offline / Air-Gapped) {#manual-archive-install}

1. Unduh arsip sesuai platform dari `https://github.com/kevinap29/vaultra/releases` bersama `SHA256SUMS.txt`:
   - `vaultra-v1.0.2-win-x64.zip`
   - `vaultra-v1.0.2-linux-x64.tar.gz`
   - `vaultra-v1.0.2-linux-arm64.tar.gz`
   - `vaultra-v1.0.2-osx-arm64.tar.gz`
2. Verifikasi checksum sebelum mengekstrak:

```bash
# Linux / macOS
sha256sum -c SHA256SUMS.txt --ignore-missing
```

```powershell
# Windows PowerShell
Get-FileHash .\vaultra-v1.0.2-win-x64.zip -Algorithm SHA256
```

3. Ekstrak arsip ke folder khusus dan pastikan direktori `db/migrations/` tetap berdampingan dengan binary `vaultra`.
4. Tambahkan folder tersebut ke `PATH`, lalu jalankan `vaultra init` dan `vaultra doctor`.

## Pembaruan Otomatis dengan vaultra update {#self-update}

Binary mandiri yang dipasang lewat installer satu baris atau arsip manual sudah membawa fitur *self-updater* bawaan:

```bash
# Cek apakah tersedia rilis GitHub terbaru (tanpa mengunduh)
vaultra update --check

# Upgrade interaktif ke rilis terbaru
vaultra update

# Upgrade non-interaktif (lewati prompt konfirmasi [y/N])
vaultra update --yes

# Pasang atau pin tag rilis SemVer tertentu
vaultra update --version v1.0.2 --yes
```

Mekanisme keamanan di dalam `vaultra update`:

- **Verifikasi SHA-256 Fail-Closed:** Langsung membatalkan update jika `SHA256SUMS.txt` tidak ada atau perbandingan hash *constant-time* (`CryptographicOperations.FixedTimeEquals`) tidak cocok.
- **Token Terbatas Host & Pembersihan Redirect:** Hanya mengirim `VAULTRA_GITHUB_TOKEN` / `GITHUB_TOKEN` / `GH_TOKEN` ke `api.github.com` dan melepas header `Authorization` ketika dialihkan ke `objects.githubusercontent.com` atau `release-assets.githubusercontent.com`. Flag `--token` sengaja ditolak.
- **Pertukaran Atomik & Rollback:** Menyiapkan binary `vaultra` baru beserta `db/migrations/*.sql` terlebih dahulu lalu melakukan rollback otomatis jika terjadi galat I/O. File cadangan `.old` di Windows dibersihkan otomatis saat startup berikutnya.

> **Catatan:** `vaultra update` ditujukan untuk binary mandiri hasil rilis. Jika kamu menjalankan Vaultra melalui Docker atau `dotnet run`, perbarui tag container atau tarik kode terbaru dari Git.

## Profil Docker & Docker Compose {#docker-compose}

Repositori menyediakan `deploy/Dockerfile` 3-tahap yang diperkeras (binary `/app` bersifat read-only, sedangkan `/app/data`, `/app/models`, `/app/vault` writable) serta `deploy/docker-compose.yml` dengan `cap_drop: [ALL]`, `no-new-privileges:true`, dan `mem_limit: 448m`.

```bash
# 1. Siapkan file env lokal dan direktori volume persisten
cp deploy/env.example deploy/.env
mkdir -p deploy/data deploy/models deploy/vault

# 2. Buat OwnerPassphraseHash dari dalam container (prompt bermasker)
docker compose -f deploy/docker-compose.yml run --rm -it vaultra hash-passphrase

# Atau via stdin untuk skrip otomasi:
# printf '%s' "$OWNER_PASSPHRASE" | docker compose -f deploy/docker-compose.yml run --rm -T vaultra hash-passphrase --stdin
```

Tempelkan hash yang dihasilkan ke `Vaultra__Auth__OwnerPassphraseHash` di `deploy/.env`, lalu jalankan profil Compose yang kamu inginkan:

```bash
# Profil default SQLite tanpa dependensi eksternal (bind 127.0.0.1:8100)
docker compose -f deploy/docker-compose.yml up -d

# Dengan vector database Qdrant (qdrant/qdrant:v1.21.0, limit RAM 300 MB)
docker compose -f deploy/docker-compose.yml --profile qdrant up -d

# Dengan Ollama embedding lokal (limit RAM 2048 MB)
docker compose -f deploy/docker-compose.yml --profile ollama up -d
```

Pastikan container sehat:

```bash
curl -fsS http://127.0.0.1:8100/healthz
```

### Tag Image Docker (:latest vs Pin Versi) {#docker-image-tags}

- **Deployment produksi:** Selalu pin tag SemVer permanen seperti `ghcr.io/kevinap29/vaultra:1.0.2` (default di `deploy/docker-compose.yml`) dan `qdrant/qdrant:v1.21.0`, atau digest `@sha256:...` agar rollout konsisten dan *reproducible*.
- **Percobaan lokal & Ollama:** Snippet starter Docker di Dasbor menampilkan `ghcr.io/kevinap29/vaultra:latest` agar pengguna baru mudah mencoba rilis terbaru, sementara profil opsional `ollama` memakai `ollama/ollama:latest` untuk langsung mendukung model embedding terbaru.

## VPS Ubuntu Produksi (systemd --user & Reverse Proxy) {#ubuntu-vps-systemd}

Unit `deploy/systemd/vaultra.service` telah dioptimalkan untuk VPS Linux Ubuntu 2 GB RAM dengan workstation GC, batas glibc arena, dan batas memori cgroup v2 (`MemoryHigh=384M`, `MemoryMax=448M`, `MemorySwapMax=64M`).

1. Pasang `.NET 10` ASP.NET Core Runtime dan aktifkan *linger* untuk `systemd --user`:

```bash
sudo apt-get update && sudo apt-get install -y aspnetcore-runtime-10.0
sudo loginctl enable-linger "$USER"
```

2. Siapkan direktori runtime dengan izin ketat:

```bash
mkdir -p ~/vaultra/current ~/vaultra/shared/data ~/vaultra/shared/models
chmod 700 ~/vaultra/shared/data
```

3. Salin hasil publish (`vaultra.dll`, `wwwroot/`, dan `db/migrations/`) ke `~/vaultra/current/`.
4. *(Opsional)* Unduh model ONNX terverifikasi SHA-256:

```bash
chmod +x deploy/scripts/download-onnx-model.sh
./deploy/scripts/download-onnx-model.sh ~/vaultra/shared/models/bge-small-en-v1.5-onnx-q
```

5. Buat `~/vaultra/shared/.env` (`chmod 600 ~/vaultra/shared/.env`) dari `deploy/env.example`:

```ini
AllowedHosts=memory.domainkamu.com;127.0.0.1;localhost
Vaultra__PublicBaseUrl=https://memory.domainkamu.com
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

> **Peringatan:** Aktifkan `Vaultra__TrustCloudflareHeaders=true` **hanya** jika lalu lintas masuk melewati Cloudflare Tunnel atau Cloudflare Proxy di loopback. Biarkan `false` bila kamu hanya memakai Nginx atau Caddy.

6. Pasang dan jalankan `deploy/systemd/vaultra.service`:

```bash
mkdir -p ~/.config/systemd/user
cp deploy/systemd/vaultra.service ~/.config/systemd/user/vaultra.service
systemctl --user daemon-reload
systemctl --user enable --now vaultra.service
systemctl --user status vaultra.service
curl -fsS http://127.0.0.1:8100/healthz
```

Konfigurasi inti pada `deploy/systemd/vaultra.service`:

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

### Konfigurasi Reverse Proxy (Cloudflare Tunnel, Caddy, Nginx) {#reverse-proxy-config}

Biarkan Kestrel terikat khusus pada `127.0.0.1:8100`. Vaultra sengaja menonaktifkan `UseHttpsRedirection()` agar terminasi TLS ditangani bersih oleh reverse proxy tanpa redirect loop pada `/mcp` atau endpoint discovery OAuth.

**Caddy (`Caddyfile`):**

```text
memory.domainkamu.com {
    reverse_proxy 127.0.0.1:8100 {
        flush_interval -1
    }
}
```

**Nginx (matikan buffering agar SSE `/admin/api/events` mengalir real-time):**

```text
server {
    listen 443 ssl http2;
    server_name memory.domainkamu.com;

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
  - hostname: memory.domainkamu.com
    service: http://127.0.0.1:8100
  - service: http_status:404
```

## Build dari Source Code {#build-from-source}

Prasyarat:

- **.NET 10 SDK** (`10.0.404`+, dipin di `global.json`)
- **Node.js 22+**

```powershell
# 1. Clone repositori
git clone https://github.com/kevinap29/vaultra.git
cd vaultra

# 2. Build Dasbor Operator SvelteKit -> src/VaultraMcp.Server/wwwroot/
npm --prefix frontend ci
npm --prefix frontend run check
npm --prefix frontend run build

# 3. Build & jalankan seluruh suite pengujian .NET 10 (85/85 lulus)
dotnet build VaultraMcp.slnx -c Release
dotnet test VaultraMcp.slnx -c Release --no-build

# 4. Jalankan secara lokal
dotnet run --project src/VaultraMcp.Server -c Release -- init
dotnet run --project src/VaultraMcp.Server -c Release -- doctor
dotnet run --project src/VaultraMcp.Server -c Release
```
