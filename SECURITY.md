# Security Policy

## Supported Versions

| Version | Supported |
| :--- | :---: |
| `1.0.x` | :white_check_mark: |
| `< 1.0.0` | :x: |

## Reporting a Vulnerability

**Please do not report security vulnerabilities through public GitHub issues, discussions, or pull requests.**

Instead, please report them privately via **GitHub Security Advisories**:

- Go to **https://github.com/kevinap29/vaultra/security/advisories/new** and submit a private vulnerability report.

Include as much of the following as possible to help us reproduce and triage quickly:
- Affected component or endpoint (e.g., OAuth 2.1, `/mcp` Streamable HTTP, `--stdio`, Obsidian provider/mirror, SQLite store, Admin Dashboard, Docker/deployment)
- Vaultra MCP version / commit SHA and runtime environment (OS, `.NET` version, storage & embedding providers)
- Clear reproduction steps or proof-of-concept description
- Potential impact and any suggested remediation

### Response Timeline
- **Acknowledgment:** within **72 hours**
- **Triage & Severity Assessment:** within **7 days**
- **Fix & Coordinated Disclosure:** prioritized by severity (Critical/High targeted within 7–14 days). We follow responsible disclosure and will credit reporters in the security advisory and release notes unless you prefer to remain anonymous.

## Security Architecture & Deployment Recommendations

When exposing Vaultra MCP over a network:
1. **Reverse Proxy & TLS:** Keep Vaultra MCP bound to `127.0.0.1:8100` behind a TLS-terminating reverse proxy (Nginx, Caddy, Traefik, or Cloudflare Tunnel) and configure `AllowedHosts` + `Vaultra__PublicBaseUrl` explicitly.
2. **Passphrase Hygiene:** Generate `OwnerPassphraseHash` using the interactive prompt (`vaultra hash-passphrase`) or `--stdin` rather than passing secrets via command-line arguments.
3. **Least-Privilege Redirect URIs:** Keep `Vaultra.Auth.AllowedRedirectUriPatterns` scoped strictly to the OAuth client origins you actively use.
4. **Remote Deletion Guard:** Leave `allow_remote_delete` disabled (`OFF`, the default) unless intentionally needed; `memory_forget` and `memory_forget_batch` both enforce `browse_only` checks and a two-step `confirm = true` preview when enabled.
5. **Immutable Production Tags:** Pin container images to immutable semver tags (e.g., `ghcr.io/kevinap29/vaultra:1.0.2`) or `@sha256:` digests rather than `:latest`.
