#!/usr/bin/env bash
set -euo pipefail

VERSION="${VAULTRA_VERSION:-latest}"
REPO="${VAULTRA_REPO:-kevinap29/vaultra}"
CUSTOM_INSTALL_DIR="${VAULTRA_INSTALL_DIR:-}"
if [ -n "$CUSTOM_INSTALL_DIR" ]; then
    INSTALL_DIR="$CUSTOM_INSTALL_DIR"
else
    INSTALL_DIR="$HOME/.local/share/vaultra/bin"
fi
BIN_DIR="${VAULTRA_BIN_DIR:-$HOME/.local/bin}"

MANIFEST_FILE_NAME=".vaultra-bundle-manifest.json"
MAX_BUNDLE_ENTRIES=2000
MAX_BUNDLE_BYTES=536870912

redact_url_query() {
    local url="${1:-}"
    url="${url%%#*}"
    url="${url%%\?*}"
    printf '%s' "$url"
}

escape_posix_single_quote() {
    printf '%s' "$1" | sed "s/'/'\\\\''/g"
}

resolve_github_token() {
    local candidate
    for candidate in "${VAULTRA_GITHUB_TOKEN:-}" "${GITHUB_TOKEN:-}" "${GH_TOKEN:-}"; do
        if [ -z "$candidate" ]; then
            continue
        fi

        local raw_len sanitized_len
        raw_len="$(printf '%s' "$candidate" | wc -c)"
        sanitized_len="$(printf '%s' "$candidate" | LC_ALL=C tr -d '[:cntrl:]' | wc -c)"
        if [ "$sanitized_len" -ne "$raw_len" ]; then
            echo "Error: GitHub token contains invalid control characters." >&2
            return 1
        fi

        local trimmed="$candidate"
        trimmed="${trimmed#"${trimmed%%[! ]*}"}"
        trimmed="${trimmed%"${trimmed##*[! ]}"}"
        if [ -z "$trimmed" ]; then
            continue
        fi

        local invalid_chars
        invalid_chars="$(printf '%s' "$trimmed" | LC_ALL=C tr -d '[:graph:]')"
        if [ -n "$invalid_chars" ]; then
            echo "Error: GitHub token contains invalid whitespace or non-ASCII characters." >&2
            return 1
        fi

        printf '%s' "$trimmed"
        return 0
    done

    printf ''
}

escape_curl_config_value() {
    local val="$1"
    local bs='\' dq='"'
    val="${val//"$bs"/$bs$bs}"
    val="${val//"$dq"/$bs$dq}"
    printf '%s' "$val"
}

validate_https_host() {
    local url="$1"
    local mode="$2"
    local redacted_url
    redacted_url="$(redact_url_query "$url")"

    case "$url" in
        https://*)
            ;;
        *)
            echo "Error: Untrusted URL scheme (HTTPS required): ${redacted_url}" >&2
            return 1
            ;;
    esac

    local rest="${url#https://}"
    local authority="${rest%%/*}"
    case "$authority" in
        ""|*@*|*:*)
            echo "Error: Untrusted URL authority: ${redacted_url}" >&2
            return 1
            ;;
    esac

    local host_lower
    host_lower="$(printf '%s' "$authority" | tr '[:upper:]' '[:lower:]')"
    case "${mode}:${host_lower}" in
        api:api.github.com)
            return 0
            ;;
        github:github.com|github:api.github.com|github:objects.githubusercontent.com|github:release-assets.githubusercontent.com)
            return 0
            ;;
        cdn:github.com|cdn:objects.githubusercontent.com|cdn:release-assets.githubusercontent.com)
            return 0
            ;;
        *)
            echo "Error: Untrusted download host '$authority' for URL: ${redacted_url}" >&2
            return 1
            ;;
    esac
}

validate_api_url() {
    validate_https_host "$1" "api"
}

validate_github_url() {
    validate_https_host "$1" "github"
}

validate_cdn_url() {
    validate_https_host "$1" "cdn"
}

normalize_dir_path() {
    local p="$1"
    while [ "${#p}" -gt 1 ] && [ "${p%/}" != "$p" ]; do
        p="${p%/}"
    done
    printf '%s' "$p"
}

assert_safe_install_dir() {
    local target_dir="$1"
    local bin_dir="$2"

    if [ -z "$target_dir" ]; then
        echo "Error: INSTALL_DIR cannot be empty." >&2
        exit 1
    fi
    if [ -z "$bin_dir" ]; then
        echo "Error: BIN_DIR cannot be empty." >&2
        exit 1
    fi

    local norm_target norm_bin norm_home
    norm_target="$(normalize_dir_path "$target_dir")"
    norm_bin="$(normalize_dir_path "$bin_dir")"
    norm_home="$(normalize_dir_path "${HOME:-}")"

    case "$norm_target" in
        /|/bin|/sbin|/usr|/usr/bin|/usr/sbin|/usr/local|/usr/local/bin|/usr/local/sbin|/etc|/var|/opt|/tmp|/root|/System|/System/*|/Applications|/Library|/Users|/home)
            echo "Error: Refusing to install Vaultra bundle into protected directory '${target_dir}'. Use a dedicated subdirectory such as '\$HOME/.local/share/vaultra/bin'." >&2
            exit 1
            ;;
    esac

    if [ -n "$norm_home" ] && [ "$norm_target" = "$norm_home" ]; then
        echo "Error: Refusing to install Vaultra bundle directly into HOME directory '${target_dir}'. Use a dedicated subdirectory such as '\$HOME/.local/share/vaultra/bin'." >&2
        exit 1
    fi

    if [ "$norm_target" = "$norm_bin" ]; then
        echo "Error: INSTALL_DIR ('${target_dir}') must differ from BIN_DIR ('${bin_dir}') so the wrapper does not overwrite the binary." >&2
        exit 1
    fi

    if [ "$norm_bin" = "/" ]; then
        echo "Error: Refusing to place wrapper in root directory '/'." >&2
        exit 1
    fi
}

extract_release_fields() {
    local json_file="$1"
    local rid="$2"
    local sums_name="$3"

    if command -v python3 >/dev/null 2>&1; then
        python3 - "$json_file" "$rid" "$sums_name" <<'PY'
import json
import sys

with open(sys.argv[1], "r", encoding="utf-8") as f:
    data = json.load(f)

rid = sys.argv[2]
sums_name = sys.argv[3]
tag_name = data.get("tag_name") or ""
archive_name = f"vaultra-{tag_name}-{rid}.tar.gz" if tag_name else ""
assets = data.get("assets") or []

def find_asset(target):
    if not target:
        return ("", "")
    for item in assets:
        if isinstance(item, dict) and item.get("name") == target:
            return (item.get("url") or "", item.get("browser_download_url") or "")
    return ("", "")

a_url, a_burl = find_asset(archive_name)
s_url, s_burl = find_asset(sums_name)

print(tag_name)
print(archive_name)
print(a_url)
print(a_burl)
print(s_url)
print(s_burl)
PY
        return 0
    fi

    if command -v jq >/dev/null 2>&1; then
        jq -r --arg rid "$rid" --arg sums "$sums_name" '
            (.tag_name // "") as $tag |
            (if $tag != "" then "vaultra-" + $tag + "-" + $rid + ".tar.gz" else "" end) as $arch |
            $tag,
            $arch,
            ((.assets // [] | map(select(.name == $arch)) | .[0].url) // ""),
            ((.assets // [] | map(select(.name == $arch)) | .[0].browser_download_url) // ""),
            ((.assets // [] | map(select(.name == $sums)) | .[0].url) // ""),
            ((.assets // [] | map(select(.name == $sums)) | .[0].browser_download_url) // "")
        ' "$json_file"
        return 0
    fi

    awk -v json_file="$json_file" -v rid="$rid" -v sums_name="$sums_name" '
        BEGIN {
            raw = ""
            while ((getline line < json_file) > 0) {
                raw = raw line "\n"
            }
            close(json_file)

            n = length(raw)
            i = 1
            obj_depth = 0
            arr_depth = 0
            in_assets = 0
            assets_arr_depth = 0
            asset_obj_depth = 0
            expect_val = 0
            pending_key = ""

            tag_name = ""
            cur_url = ""; cur_name = ""; cur_burl = ""

            while (i <= n) {
                ch = substr(raw, i, 1)
                if (ch == " " || ch == "\t" || ch == "\n" || ch == "\r") {
                    i++
                    continue
                }
                if (ch == "\"") {
                    i++
                    str = ""
                    while (i <= n) {
                        c = substr(raw, i, 1)
                        if (c == "\\") {
                            i++
                            if (i <= n) {
                                esc = substr(raw, i, 1)
                                if (esc == "\"" || esc == "\\" || esc == "/") str = str esc
                                else if (esc == "n") str = str "\n"
                                else if (esc == "r") str = str "\r"
                                else if (esc == "t") str = str "\t"
                                else str = str esc
                            }
                            i++
                            continue
                        }
                        if (c == "\"") {
                            i++
                            break
                        }
                        str = str c
                        i++
                    }
                    if (expect_val) {
                        if (obj_depth == 1 && arr_depth == 0 && pending_key == "tag_name" && tag_name == "") {
                            tag_name = str
                        } else if (in_assets && obj_depth == asset_obj_depth && arr_depth == assets_arr_depth) {
                            if (pending_key == "url") cur_url = str
                            else if (pending_key == "name") cur_name = str
                            else if (pending_key == "browser_download_url") cur_burl = str
                        }
                        expect_val = 0
                        pending_key = ""
                    } else {
                        pending_key = str
                    }
                    continue
                }
                if (ch == ":") {
                    expect_val = 1
                    i++
                    continue
                }
                if (ch == ",") {
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                if (ch == "{") {
                    obj_depth++
                    if (in_assets && arr_depth == assets_arr_depth && obj_depth == asset_obj_depth) {
                        cur_url = ""; cur_name = ""; cur_burl = ""
                    }
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                if (ch == "}") {
                    if (in_assets && arr_depth == assets_arr_depth && obj_depth == asset_obj_depth) {
                        if (cur_name != "") {
                            asset_urls[cur_name] = cur_url
                            asset_burls[cur_name] = cur_burl
                        }
                        cur_url = ""; cur_name = ""; cur_burl = ""
                    }
                    obj_depth--
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                if (ch == "[") {
                    arr_depth++
                    if (expect_val && obj_depth == 1 && arr_depth == 1 && pending_key == "assets") {
                        in_assets = 1
                        assets_arr_depth = 1
                        asset_obj_depth = 2
                    }
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                if (ch == "]") {
                    if (in_assets && arr_depth == assets_arr_depth && obj_depth == 1) {
                        in_assets = 0
                    }
                    arr_depth--
                    expect_val = 0
                    pending_key = ""
                    i++
                    continue
                }
                while (i <= n) {
                    c = substr(raw, i, 1)
                    if (c == "," || c == "}" || c == "]" || c == " " || c == "\t" || c == "\n" || c == "\r") break
                    i++
                }
                expect_val = 0
                pending_key = ""
            }

            archive_name = (tag_name != "") ? ("vaultra-" tag_name "-" rid ".tar.gz") : ""
            a_url = (archive_name != "" && (archive_name in asset_urls)) ? asset_urls[archive_name] : ""
            a_burl = (archive_name != "" && (archive_name in asset_burls)) ? asset_burls[archive_name] : ""
            s_url = (sums_name in asset_urls) ? asset_urls[sums_name] : ""
            s_burl = (sums_name in asset_burls) ? asset_burls[sums_name] : ""

            print tag_name
            print archive_name
            print a_url
            print a_burl
            print s_url
            print s_burl
        }
    '
}

fetch_cdn_no_redirect() {
    local cdn_url="$1"
    local out_file="$2"
    local redacted_cdn
    redacted_cdn="$(redact_url_query "$cdn_url")"

    validate_cdn_url "$cdn_url"

    local hdr_file body_file http_code
    hdr_file="$(mktemp "$WORK_DIR/cdn_hdr.XXXXXX")"
    body_file="$(mktemp "$WORK_DIR/cdn_body.XXXXXX")"

    http_code="$(
        curl -sS --proto '=https' --tlsv1.2 \
            -H "User-Agent: vaultra-installer" \
            -D "$hdr_file" -o "$body_file" -w '%{http_code}' "$cdn_url"
    )" || {
        rm -f "$hdr_file" "$body_file"
        echo "Error: Failed to download from CDN (${redacted_cdn})." >&2
        return 1
    }

    if [ "$http_code" = "200" ]; then
        mv -f "$body_file" "$out_file"
        rm -f "$hdr_file"
        return 0
    fi

    rm -f "$hdr_file" "$body_file"
    echo "Error: CDN returned HTTP ${http_code} for ${redacted_cdn}." >&2
    return 1
}

download_release_asset() {
    local api_url="$1"
    local browser_url="$2"
    local out_file="$3"

    if [ -z "$GITHUB_TOKEN_VAL" ]; then
        validate_github_url "$browser_url"
        local hdr_file body_file http_code
        hdr_file="$(mktemp "$WORK_DIR/pub_hdr.XXXXXX")"
        body_file="$(mktemp "$WORK_DIR/pub_body.XXXXXX")"

        http_code="$(
            curl -sS --proto '=https' --tlsv1.2 \
                -H "User-Agent: vaultra-installer" \
                -D "$hdr_file" -o "$body_file" -w '%{http_code}' "$browser_url"
        )" || {
            rm -f "$hdr_file" "$body_file"
            echo "Error: Failed to download asset from $(redact_url_query "$browser_url")." >&2
            return 1
        }

        case "$http_code" in
            301|302|303|307|308)
                local redirect_url
                redirect_url="$(awk 'tolower($0) ~ /^location:[ \t]*/ { sub(/^[^:]*:[ \t]*/, ""); sub(/\r$/, ""); sub(/[ \t]+$/, ""); print; exit }' "$hdr_file" | tr -d '\r')"
                rm -f "$hdr_file" "$body_file"
                if [ -z "$redirect_url" ]; then
                    echo "Error: GitHub returned HTTP ${http_code} without a Location header." >&2
                    return 1
                fi
                fetch_cdn_no_redirect "$redirect_url" "$out_file"
                return 0
                ;;
            200)
                mv -f "$body_file" "$out_file"
                rm -f "$hdr_file"
                return 0
                ;;
            *)
                rm -f "$hdr_file" "$body_file"
                echo "Error: Failed to download release asset from $(redact_url_query "$browser_url") (HTTP ${http_code})." >&2
                return 1
                ;;
        esac
    fi

    if [ -z "$api_url" ]; then
        echo "Error: Release asset API URL is missing for authenticated download." >&2
        return 1
    fi
    validate_api_url "$api_url"

    local hdr_file body_file http_code
    hdr_file="$(mktemp "$WORK_DIR/hdr.XXXXXX")"
    body_file="$(mktemp "$WORK_DIR/body.XXXXXX")"

    http_code="$(
        {
            printf 'header = "User-Agent: vaultra-installer"\n'
            printf 'header = "Accept: application/octet-stream"\n'
            printf 'header = "X-GitHub-Api-Version: 2022-11-28"\n'
            printf 'header = "Authorization: Bearer %s"\n' "$ESCAPED_TOKEN"
        } | curl -sS --proto '=https' --tlsv1.2 -K - -D "$hdr_file" -o "$body_file" -w '%{http_code}' "$api_url"
    )" || {
        rm -f "$hdr_file" "$body_file"
        echo "Error: Failed to request asset from GitHub API (${api_url})." >&2
        return 1
    }

    case "$http_code" in
        301|302|303|307|308)
            local redirect_url
            redirect_url="$(awk 'tolower($0) ~ /^location:[ \t]*/ { sub(/^[^:]*:[ \t]*/, ""); sub(/\r$/, ""); sub(/[ \t]+$/, ""); print; exit }' "$hdr_file" | tr -d '\r')"
            rm -f "$hdr_file" "$body_file"
            if [ -z "$redirect_url" ]; then
                echo "Error: GitHub API returned HTTP ${http_code} without a Location header." >&2
                return 1
            fi
            # Strip Authorization & API headers on CDN hop
            fetch_cdn_no_redirect "$redirect_url" "$out_file"
            ;;
        200)
            mv -f "$body_file" "$out_file"
            rm -f "$hdr_file"
            ;;
        404)
            rm -f "$hdr_file" "$body_file"
            echo "Error: Release asset not found (HTTP 404) at ${api_url}. Hint: Verify that your GitHub token has access to '${REPO}' with 'Contents: Read-only' permission and that a release is published." >&2
            return 1
            ;;
        401|403)
            rm -f "$hdr_file" "$body_file"
            echo "Error: GitHub API rejected authentication while downloading release asset (HTTP ${http_code}). Verify your VAULTRA_GITHUB_TOKEN / GITHUB_TOKEN / GH_TOKEN is valid and has 'Contents: Read-only' permission on '${REPO}'." >&2
            return 1
            ;;
        *)
            rm -f "$hdr_file" "$body_file"
            echo "Error: Failed to download release asset from GitHub API (HTTP ${http_code})." >&2
            return 1
            ;;
    esac
}

validate_and_extract_bundle() {
    local archive_path="$1"
    local extract_dir="$2"
    local manifest_list_file="$3"
    local manifest_json_file="$4"

    mkdir -p "$extract_dir"

    if command -v python3 >/dev/null 2>&1; then
        python3 - "$archive_path" "$extract_dir" "$manifest_list_file" "$manifest_json_file" "$MANIFEST_FILE_NAME" "$MAX_BUNDLE_ENTRIES" "$MAX_BUNDLE_BYTES" <<'PY'
import json
import os
import re
import shutil
import sys
import tarfile

archive_path = sys.argv[1]
extract_dir = os.path.abspath(sys.argv[2])
manifest_list_file = sys.argv[3]
manifest_json_file = sys.argv[4]
manifest_name = sys.argv[5]
max_entries = int(sys.argv[6])
max_bytes = int(sys.argv[7])

def is_unsafe_name(raw_name):
    if not raw_name or not raw_name.strip():
        return True
    if any(ord(c) < 32 or ord(c) == 127 for c in raw_name):
        return True
    if raw_name.startswith("/") or raw_name.startswith("\\") or ":" in raw_name:
        return True
    return False

migration_re = re.compile(r"^db/migrations/[^/]+\.sql$")
seen = set()
file_members = []
entry_count = 0
declared_bytes = 0
has_cli = False
has_migrations = False

with tarfile.open(archive_path, "r:gz") as tf:
    for member in tf.getmembers():
        entry_count += 1
        if entry_count > max_entries:
            raise SystemExit(f"Error: Bundle archive rejected: entry count exceeds limit ({max_entries}).")

        if member.issym() or member.islnk() or member.ischr() or member.isblk() or member.isfifo() or member.isdev():
            raise SystemExit(f"Error: Bundle archive rejected: unsupported link/special entry '{member.name}'.")

        if not (member.isreg() or member.isdir()):
            raise SystemExit(f"Error: Bundle archive rejected: unsupported entry type for '{member.name}'.")

        if is_unsafe_name(member.name):
            raise SystemExit(f"Error: Bundle archive rejected by Tar-Slip guard: unsafe entry '{member.name}'.")

        norm = member.name.replace("\\", "/")
        while norm.startswith("./"):
            norm = norm[2:]
        norm = norm.rstrip("/")

        if not norm or norm == ".":
            if member.isdir():
                continue
            raise SystemExit(f"Error: Bundle archive rejected: invalid entry '{member.name}'.")

        segments = norm.split("/")
        first_seg = segments[0]
        if norm == manifest_name or first_seg.startswith(".old-") or first_seg.startswith(".staging-"):
            raise SystemExit(f"Error: Bundle archive rejected: reserved entry '{member.name}'.")

        for seg in segments:
            if not seg or seg in (".", ".."):
                raise SystemExit(f"Error: Bundle archive rejected: invalid path segment in '{member.name}'.")

        if member.isdir():
            if norm == "vaultra":
                raise SystemExit(f"Error: Bundle archive entry '{member.name}' is a directory, expected executable.")
            continue

        if norm in seen:
            raise SystemExit(f"Error: Bundle archive contains duplicate entry '{norm}'.")
        seen.add(norm)

        if member.size < 0 or (declared_bytes + member.size) > max_bytes:
            raise SystemExit(f"Error: Bundle archive rejected: uncompressed size exceeds limit ({max_bytes} bytes).")
        declared_bytes += member.size

        if norm == "vaultra":
            has_cli = True
        elif migration_re.match(norm):
            has_migrations = True

        file_members.append((norm, member))

    if not has_cli:
        raise SystemExit("Error: Extracted bundle archive did not contain required 'vaultra' binary.")
    if not has_migrations:
        raise SystemExit("Error: Extracted bundle archive did not contain required 'db/migrations/*.sql' files.")

    written_bytes = 0
    written_files = []
    extract_prefix = extract_dir if extract_dir.endswith(os.sep) else extract_dir + os.sep

    for norm, member in file_members:
        dest_path = os.path.abspath(os.path.join(extract_dir, *norm.split("/")))
        if not dest_path.startswith(extract_prefix):
            raise SystemExit(f"Error: Bundle archive rejected by Tar-Slip guard: '{norm}' escapes staging directory.")
        parent = os.path.dirname(dest_path)
        os.makedirs(parent, exist_ok=True)
        src = tf.extractfile(member)
        if src is None:
            raise SystemExit(f"Error: Failed to read archive entry '{norm}'.")
        with src, open(dest_path, "wb") as dst:
            while True:
                chunk = src.read(65536)
                if not chunk:
                    break
                written_bytes += len(chunk)
                if written_bytes > max_bytes:
                    raise SystemExit(f"Error: Bundle archive rejected: extracted bytes exceed limit ({max_bytes} bytes).")
                dst.write(chunk)
        mode = 0o755 if norm == "vaultra" or (member.mode & 0o111) else 0o644
        os.chmod(dest_path, mode)
        written_files.append(norm)

sorted_files = sorted(written_files)
with open(manifest_list_file, "w", encoding="utf-8", newline="\n") as ml:
    for f in sorted_files:
        ml.write(f + "\n")

with open(manifest_json_file, "w", encoding="utf-8", newline="\n") as mj:
    json.dump({"schemaVersion": 1, "files": sorted_files}, mj, indent=2)
    mj.write("\n")
PY
        return $?
    fi

    # POSIX tar fallback when python3 is absent
    local verbose_list="$WORK_DIR/tar_verbose.txt"
    local names_list="$WORK_DIR/tar_names.txt"
    tar -tvzf "$archive_path" > "$verbose_list"
    tar -tzf "$archive_path" > "$names_list"

    awk -v max_entries="$MAX_BUNDLE_ENTRIES" -v max_bytes="$MAX_BUNDLE_BYTES" '
        BEGIN { count = 0; total = 0 }
        {
            count++
            if (count > max_entries) {
                printf("Error: Bundle archive rejected: entry count exceeds limit (%d).\n", max_entries) > "/dev/stderr"
                exit 1
            }
            ftype = substr($1, 1, 1)
            if (ftype != "-" && ftype != "d") {
                printf("Error: Bundle archive rejected: unsupported link/special entry (%s).\n", $0) > "/dev/stderr"
                exit 1
            }
            sz = 0
            if ($4 ~ /^[0-9]{4}-[0-9]{2}-[0-9]{2}$/ && $3 ~ /^[0-9]+$/) {
                sz = $3 + 0
            } else if ($6 ~ /^[A-Z][a-z][a-z]$/ && $5 ~ /^[0-9]+$/) {
                sz = $5 + 0
            } else if ($3 ~ /^[0-9]+$/) {
                sz = $3 + 0
            } else if ($5 ~ /^[0-9]+$/) {
                sz = $5 + 0
            }
            total += sz
            if (total > max_bytes) {
                printf("Error: Bundle archive rejected: uncompressed size exceeds limit (%d bytes).\n", max_bytes) > "/dev/stderr"
                exit 1
            }
        }
    ' "$verbose_list"

    awk -v manifest_name="$MANIFEST_FILE_NAME" '
        BEGIN { vcount = 0; ncount = 0; failed = 0 }
        NR == FNR {
            ftypes[NR] = substr($1, 1, 1)
            vcount = NR
            next
        }
        {
            ncount++
            ftype = ftypes[ncount]
            raw = $0
            if (raw ~ /[\001-\037\177]/ || raw ~ /^\// || raw ~ /^\\/ || raw ~ /:/) {
                printf("Error: Bundle archive rejected by Tar-Slip guard: unsafe entry '\''%s'\''.\n", raw) > "/dev/stderr"
                failed = 1
                exit 1
            }
            norm = raw
            gsub(/\\/, "/", norm)
            while (substr(norm, 1, 2) == "./") {
                norm = substr(norm, 3)
            }
            sub(/\/+$/, "", norm)
            if (norm == "" || norm == ".") {
                if (ftype == "d") next
                printf("Error: Bundle archive rejected: invalid entry '\''%s'\''.\n", raw) > "/dev/stderr"
                failed = 1
                exit 1
            }
            n = split(norm, segs, "/")
            if (norm == manifest_name || segs[1] ~ /^\.old-/ || segs[1] ~ /^\.staging-/) {
                printf("Error: Bundle archive rejected: reserved entry '\''%s'\''.\n", raw) > "/dev/stderr"
                failed = 1
                exit 1
            }
            for (k = 1; k <= n; k++) {
                if (segs[k] == "" || segs[k] == "." || segs[k] == "..") {
                    printf("Error: Bundle archive rejected: invalid path segment in '\''%s'\''.\n", raw) > "/dev/stderr"
                    failed = 1
                    exit 1
                }
            }
        }
        END {
            if (!failed && vcount != ncount) {
                printf("Error: Bundle archive rejected: entry count mismatch.\n") > "/dev/stderr"
                exit 1
            }
        }
    ' "$verbose_list" "$names_list"

    tar -xzf "$archive_path" -C "$extract_dir"

    if [ -n "$(find "$extract_dir" -type l 2>/dev/null)" ]; then
        echo "Error: Extracted archive contains forbidden symbolic link." >&2
        return 1
    fi

    if [ ! -f "$extract_dir/vaultra" ] || [ -L "$extract_dir/vaultra" ]; then
        echo "Error: Extracted archive did not contain regular 'vaultra' binary." >&2
        return 1
    fi

    local has_sql=0
    local sql_file
    for sql_file in "$extract_dir"/db/migrations/*.sql; do
        if [ -f "$sql_file" ] && [ ! -L "$sql_file" ]; then
            has_sql=1
            break
        fi
    done
    if [ "$has_sql" -ne 1 ]; then
        echo "Error: Extracted archive did not contain 'db/migrations/*.sql' files." >&2
        return 1
    fi

    (cd "$extract_dir" && find . -type f | sed 's|^\./||' | LC_ALL=C sort) > "$manifest_list_file"

    awk '
        BEGIN {
            print "{"
            print "  \"schemaVersion\": 1,"
            print "  \"files\": ["
            n = 0
        }
        {
            gsub(/\\/, "\\\\")
            gsub(/"/, "\\\"")
            lines[++n] = $0
        }
        END {
            for (i = 1; i <= n; i++) {
                comma = (i < n) ? "," : ""
                printf "    \"%s\"%s\n", lines[i], comma
            }
            print "  ]"
            print "}"
        }
    ' "$manifest_list_file" > "$manifest_json_file"
}

read_prev_manifest_files() {
    local manifest_path="$1"
    local out_file="$2"
    : > "$out_file"

    if [ ! -f "$manifest_path" ] || [ -L "$manifest_path" ]; then
        return 0
    fi

    local raw_list="$WORK_DIR/prev_manifest_raw.txt"
    if command -v python3 >/dev/null 2>&1; then
        python3 - "$manifest_path" > "$raw_list" 2>/dev/null <<'PY' || true
import json
import sys

with open(sys.argv[1], "r", encoding="utf-8") as f:
    data = json.load(f)
files = data.get("files") if isinstance(data, dict) else None
if isinstance(files, list):
    for item in files:
        if item is not None:
            print(str(item))
PY
    elif command -v jq >/dev/null 2>&1; then
        jq -r '.files[]? // empty' "$manifest_path" > "$raw_list" 2>/dev/null || true
    else
        awk -v mf="$manifest_path" '
            BEGIN {
                raw = ""
                while ((getline line < mf) > 0) raw = raw line "\n"
                close(mf)
                n = length(raw); i = 1; in_files = 0; expect_val = 0; pending = ""
                while (i <= n) {
                    ch = substr(raw, i, 1)
                    if (ch == " " || ch == "\t" || ch == "\n" || ch == "\r") { i++; continue }
                    if (ch == "\"") {
                        i++; s = ""
                        while (i <= n) {
                            c = substr(raw, i, 1)
                            if (c == "\\") {
                                i++
                                if (i <= n) {
                                    e = substr(raw, i, 1)
                                    if (e == "\"" || e == "\\" || e == "/") s = s e
                                    else s = s e
                                }
                                i++; continue
                            }
                            if (c == "\"") { i++; break }
                            s = s c; i++
                        }
                        if (in_files) {
                            print s
                        } else if (!expect_val) {
                            pending = s
                        } else {
                            expect_val = 0; pending = ""
                        }
                        continue
                    }
                    if (ch == ":") { expect_val = 1; i++; continue }
                    if (ch == "[") {
                        if (expect_val && pending == "files") in_files = 1
                        expect_val = 0; pending = ""; i++; continue
                    }
                    if (ch == "]") { in_files = 0; expect_val = 0; pending = ""; i++; continue }
                    i++
                }
            }
        ' > "$raw_list"
    fi

    awk -v manifest_name="$MANIFEST_FILE_NAME" '
        {
            raw = $0
            gsub(/^[ \t]+|[ \t]+$/, "", raw)
            if (raw == "" || raw ~ /[\001-\037\177]/ || raw ~ /^\// || raw ~ /^\\/ || raw ~ /:/) next
            norm = raw
            gsub(/\\/, "/", norm)
            while (substr(norm, 1, 2) == "./") norm = substr(norm, 3)
            sub(/\/+$/, "", norm)
            if (norm == "") next
            n = split(norm, segs, "/")
            if (norm == manifest_name || segs[1] ~ /^\.old-/ || segs[1] ~ /^\.staging-/) next
            bad = 0
            for (k = 1; k <= n; k++) {
                if (segs[k] == "" || segs[k] == "." || segs[k] == "..") { bad = 1; break }
            }
            if (!bad && !seen[norm]++) print norm
        }
    ' "$raw_list" > "$out_file"
}

remove_empty_parent_dirs() {
    local root_dir="$1"
    local rel_list_file="$2"
    local norm_root
    norm_root="$(normalize_dir_path "$root_dir")"

    if [ ! -s "$rel_list_file" ]; then
        return 0
    fi

    local rel dir
    while IFS= read -r rel; do
        [ -z "$rel" ] && continue
        dir="$(dirname "${norm_root}/${rel}")"
        while [ "$dir" != "$norm_root" ] && [ "$dir" != "/" ]; do
            case "$dir" in
                "${norm_root}/"*)
                    if [ -d "$dir" ] && [ ! -L "$dir" ]; then
                        rmdir "$dir" 2>/dev/null || break
                    else
                        break
                    fi
                    dir="$(dirname "$dir")"
                    ;;
                *)
                    break
                    ;;
            esac
        done
    done < "$rel_list_file"
}

invoke_atomic_bundle_swap() {
    local extract_dir="$1"
    local target_dir="$2"
    local manifest_list_file="$3"
    local manifest_json_file="$4"

    mkdir -p "$target_dir"

    local norm_target
    norm_target="$(normalize_dir_path "$target_dir")"

    # Clean up stale temporary directories from interrupted installs (unlink symlinks without following)
    local stale
    for stale in "$norm_target"/.old-* "$norm_target"/.staging-*; do
        if [ -L "$stale" ]; then
            rm -f "$stale" 2>/dev/null || true
        elif [ -d "$stale" ]; then
            rm -rf "$stale" 2>/dev/null || true
        fi
    done

    local swap_id="$$-$(awk 'BEGIN{srand(); printf "%06d", int(rand()*1000000)}')"
    local local_staging="${norm_target}/.staging-${swap_id}"
    local backup_dir="${norm_target}/.old-${swap_id}"
    mkdir -p "$local_staging" "$backup_dir"

    local prev_files="$WORK_DIR/prev_files.txt"
    local owned_files="$WORK_DIR/owned_files.txt"
    local staged_entries="$WORK_DIR/staged_entries.txt"
    local moved_to_backup="$WORK_DIR/moved_to_backup.txt"
    local moved_to_target="$WORK_DIR/moved_to_target.txt"
    : > "$moved_to_backup"
    : > "$moved_to_target"

    read_prev_manifest_files "${norm_target}/${MANIFEST_FILE_NAME}" "$prev_files"

    cp "$manifest_list_file" "$staged_entries"
    printf '%s\n' "$MANIFEST_FILE_NAME" >> "$staged_entries"

    {
        printf 'vaultra\n'
        printf '%s\n' "$MANIFEST_FILE_NAME"
        cat "$prev_files"
        cat "$manifest_list_file"
    } | awk '!seen[$0]++' > "$owned_files"

    local rel src dst dst_dir
    while IFS= read -r rel; do
        [ -z "$rel" ] && continue
        if [ "$rel" = "$MANIFEST_FILE_NAME" ]; then
            src="$manifest_json_file"
        else
            src="${extract_dir}/${rel}"
        fi
        dst="${local_staging}/${rel}"
        dst_dir="$(dirname "$dst")"
        mkdir -p "$dst_dir"
        cp -p "$src" "$dst" || {
            rm -rf "$local_staging" "$backup_dir" 2>/dev/null || true
            echo "Error: Failed to stage bundle file '${rel}'." >&2
            return 1
        }
    done < "$staged_entries"

    local swap_failed=0
    while IFS= read -r rel; do
        [ -z "$rel" ] && continue
        local t_file="${norm_target}/${rel}"
        if [ -e "$t_file" ] || [ -L "$t_file" ]; then
            local b_file="${backup_dir}/${rel}"
            mkdir -p "$(dirname "$b_file")"
            if mv -f "$t_file" "$b_file"; then
                printf '%s\n' "$rel" >> "$moved_to_backup"
            else
                swap_failed=1
                break
            fi
        fi
    done < "$owned_files"

    if [ "$swap_failed" -eq 0 ]; then
        while IFS= read -r rel; do
            [ -z "$rel" ] && continue
            local s_file="${local_staging}/${rel}"
            local t_file="${norm_target}/${rel}"
            mkdir -p "$(dirname "$t_file")"
            if mv -f "$s_file" "$t_file"; then
                printf '%s\n' "$rel" >> "$moved_to_target"
            else
                swap_failed=1
                break
            fi
        done < "$staged_entries"
    fi

    if [ "$swap_failed" -ne 0 ]; then
        # Rollback in reverse order
        if [ -s "$moved_to_target" ]; then
            local rev_target="$WORK_DIR/rev_target.txt"
            awk '{ a[NR]=$0 } END { for (i=NR; i>=1; i--) print a[i] }' "$moved_to_target" > "$rev_target"
            while IFS= read -r rel; do
                [ -z "$rel" ] && continue
                if [ -e "${norm_target}/${rel}" ] || [ -L "${norm_target}/${rel}" ]; then
                    mkdir -p "$(dirname "${local_staging}/${rel}")"
                    mv -f "${norm_target}/${rel}" "${local_staging}/${rel}" 2>/dev/null || rm -f "${norm_target}/${rel}" 2>/dev/null || true
                fi
            done < "$rev_target"
        fi
        if [ -s "$moved_to_backup" ]; then
            local rev_backup="$WORK_DIR/rev_backup.txt"
            awk '{ a[NR]=$0 } END { for (i=NR; i>=1; i--) print a[i] }' "$moved_to_backup" > "$rev_backup"
            while IFS= read -r rel; do
                [ -z "$rel" ] && continue
                if [ -e "${backup_dir}/${rel}" ] || [ -L "${backup_dir}/${rel}" ]; then
                    mkdir -p "$(dirname "${norm_target}/${rel}")"
                    mv -f "${backup_dir}/${rel}" "${norm_target}/${rel}" 2>/dev/null || true
                fi
            done < "$rev_backup"
        fi
        remove_empty_parent_dirs "$norm_target" "$moved_to_target"
        rm -rf "$local_staging" 2>/dev/null || true
        rmdir "$backup_dir" 2>/dev/null || true
        echo "Error: Atomic bundle swap into '${norm_target}' failed and was rolled back." >&2
        return 1
    fi

    remove_empty_parent_dirs "$norm_target" "$moved_to_backup"
    rm -rf "$local_staging" "$backup_dir" 2>/dev/null || true
    chmod 0755 "${norm_target}/vaultra"

    if [ "$OS" = "Darwin" ]; then
        xattr -dr com.apple.quarantine "$norm_target" 2>/dev/null || true
        if command -v codesign >/dev/null 2>&1; then
            codesign --force --sign - "${norm_target}/vaultra" 2>/dev/null || true
            local dylib_file
            while IFS= read -r dylib_file; do
                [ -z "$dylib_file" ] && continue
                codesign --force --sign - "$dylib_file" 2>/dev/null || true
            done <<EOF
$(find "$norm_target" -type f -name '*.dylib' 2>/dev/null || true)
EOF
        fi
    fi
}

assert_safe_install_dir "$INSTALL_DIR" "$BIN_DIR"

GITHUB_TOKEN_VAL="$(resolve_github_token)"
ESCAPED_TOKEN=""
if [ -n "$GITHUB_TOKEN_VAL" ]; then
    ESCAPED_TOKEN="$(escape_curl_config_value "$GITHUB_TOKEN_VAL")"
fi

OS="$(uname -s)"
ARCH="$(uname -m)"

case "${OS}:${ARCH}" in
    Linux:x86_64|Linux:amd64)
        RID="linux-x64"
        ;;
    Linux:aarch64|Linux:arm64)
        RID="linux-arm64"
        ;;
    Darwin:arm64|Darwin:aarch64)
        RID="osx-arm64"
        ;;
    *)
        echo "Error: Unsupported OS/architecture (${OS}/${ARCH}). Supported: Linux x86_64/arm64, macOS arm64." >&2
        exit 1
        ;;
esac

if [ "$VERSION" = "latest" ]; then
    API_URL="https://api.github.com/repos/${REPO}/releases/latest"
else
    API_URL="https://api.github.com/repos/${REPO}/releases/tags/${VERSION}"
fi
validate_api_url "$API_URL"

SUMS_NAME="SHA256SUMS.txt"

WORK_DIR="$(mktemp -d)"
trap 'rm -rf "$WORK_DIR"' EXIT

echo "Fetching release metadata from ${API_URL}..."
RELEASE_JSON="$WORK_DIR/release.json"
META_HDR="$WORK_DIR/meta_hdr"
META_HTTP_CODE="$(
    {
        printf 'header = "User-Agent: vaultra-installer"\n'
        printf 'header = "Accept: application/vnd.github+json"\n'
        printf 'header = "X-GitHub-Api-Version: 2022-11-28"\n'
        if [ -n "$GITHUB_TOKEN_VAL" ]; then
            printf 'header = "Authorization: Bearer %s"\n' "$ESCAPED_TOKEN"
        fi
    } | curl -sS --proto '=https' --tlsv1.2 -K - -D "$META_HDR" -o "$RELEASE_JSON" -w '%{http_code}' "$API_URL"
)" || {
    echo "Error: Failed to connect to GitHub API at ${API_URL}." >&2
    exit 1
}

if [ "$META_HTTP_CODE" = "301" ] || [ "$META_HTTP_CODE" = "302" ] || [ "$META_HTTP_CODE" = "307" ] || [ "$META_HTTP_CODE" = "308" ]; then
    META_REDIRECT="$(awk 'tolower($0) ~ /^location:[ \t]*/ { sub(/^[^:]*:[ \t]*/, ""); sub(/\r$/, ""); sub(/[ \t]+$/, ""); print; exit }' "$META_HDR" | tr -d '\r')"
    validate_api_url "$META_REDIRECT"
    META_HTTP_CODE="$(
        {
            printf 'header = "User-Agent: vaultra-installer"\n'
            printf 'header = "Accept: application/vnd.github+json"\n'
            printf 'header = "X-GitHub-Api-Version: 2022-11-28"\n'
            if [ -n "$GITHUB_TOKEN_VAL" ]; then
                printf 'header = "Authorization: Bearer %s"\n' "$ESCAPED_TOKEN"
            fi
        } | curl -sS --proto '=https' --tlsv1.2 -K - -o "$RELEASE_JSON" -w '%{http_code}' "$META_REDIRECT"
    )" || {
        echo "Error: Failed to connect to redirected GitHub API at ${META_REDIRECT}." >&2
        exit 1
    }
fi

if [ "$META_HTTP_CODE" = "404" ] && [ -z "$GITHUB_TOKEN_VAL" ]; then
    echo "Error: Release not found (HTTP 404) at ${API_URL}. If '${REPO}' is a private repository, set VAULTRA_GITHUB_TOKEN, GITHUB_TOKEN, or GH_TOKEN (Fine-Grained PAT with Contents: Read-only)." >&2
    exit 1
fi
if [ "$META_HTTP_CODE" = "404" ] && [ -n "$GITHUB_TOKEN_VAL" ]; then
    echo "Error: Release not found (HTTP 404) at ${API_URL}. Hint: Verify that your GitHub token has access to '${REPO}' with 'Contents: Read-only' permission and that a release is published." >&2
    exit 1
fi
if [ \( "$META_HTTP_CODE" = "401" -o "$META_HTTP_CODE" = "403" \) ] && [ -n "$GITHUB_TOKEN_VAL" ]; then
    echo "Error: GitHub API rejected authentication (HTTP ${META_HTTP_CODE}). Verify your VAULTRA_GITHUB_TOKEN / GITHUB_TOKEN / GH_TOKEN is valid and has 'Contents: Read-only' permission on '${REPO}'." >&2
    exit 1
fi
if [ "$META_HTTP_CODE" -lt 200 ] || [ "$META_HTTP_CODE" -ge 300 ]; then
    echo "Error: GitHub API returned HTTP ${META_HTTP_CODE} for ${API_URL}." >&2
    exit 1
fi

RELEASE_FIELDS="$(extract_release_fields "$RELEASE_JSON" "$RID" "$SUMS_NAME")"
{
    IFS= read -r TAG_NAME || true
    IFS= read -r ARCHIVE_NAME || true
    IFS= read -r ARCHIVE_API_URL || true
    IFS= read -r ARCHIVE_BROWSER_URL || true
    IFS= read -r SUMS_API_URL || true
    IFS= read -r SUMS_BROWSER_URL || true
} <<EOF
$RELEASE_FIELDS
EOF

if [ -z "$TAG_NAME" ] || [ -z "$ARCHIVE_NAME" ]; then
    echo "Error: Could not determine release tag_name from ${API_URL}." >&2
    exit 1
fi

if [ -z "$ARCHIVE_API_URL" ] && [ -z "$ARCHIVE_BROWSER_URL" ]; then
    echo "Error: Release '${TAG_NAME}' does not contain '${ARCHIVE_NAME}'." >&2
    exit 1
fi
if [ -z "$SUMS_API_URL" ] && [ -z "$SUMS_BROWSER_URL" ]; then
    echo "Error: Release '${TAG_NAME}' does not contain '${SUMS_NAME}'." >&2
    exit 1
fi

echo "Downloading ${ARCHIVE_NAME} (${TAG_NAME})..."
download_release_asset "$ARCHIVE_API_URL" "$ARCHIVE_BROWSER_URL" "$WORK_DIR/$ARCHIVE_NAME"
download_release_asset "$SUMS_API_URL" "$SUMS_BROWSER_URL" "$WORK_DIR/$SUMS_NAME"

EXPECTED_HASH="$(awk -v target="$ARCHIVE_NAME" '
    NF >= 2 {
        file = $2
        sub(/^\*/, "", file)
        sub(/^\.\//, "", file)
        if (file == target) {
            print tolower($1)
            exit
        }
    }
' "$WORK_DIR/$SUMS_NAME")"

case "$EXPECTED_HASH" in
    [0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f][0-9a-f])
        ;;
    *)
        echo "Error: SHA-256 checksum for '${ARCHIVE_NAME}' not found or invalid in '${SUMS_NAME}'." >&2
        exit 1
        ;;
esac

if command -v sha256sum >/dev/null 2>&1; then
    ACTUAL_HASH="$(sha256sum "$WORK_DIR/$ARCHIVE_NAME" | awk '{print $1}' | tr '[:upper:]' '[:lower:]')"
elif command -v shasum >/dev/null 2>&1; then
    ACTUAL_HASH="$(shasum -a 256 "$WORK_DIR/$ARCHIVE_NAME" | awk '{print $1}' | tr '[:upper:]' '[:lower:]')"
else
    echo "Error: Neither 'sha256sum' nor 'shasum' is available for SHA-256 verification." >&2
    exit 1
fi

if [ "$ACTUAL_HASH" != "$EXPECTED_HASH" ]; then
    echo "Error: SHA-256 mismatch for '${ARCHIVE_NAME}'! Expected '${EXPECTED_HASH}', got '${ACTUAL_HASH}'." >&2
    exit 1
fi
echo "SHA-256 verified: ${ACTUAL_HASH}"

EXTRACT_DIR="$WORK_DIR/extract"
MANIFEST_LIST="$WORK_DIR/manifest_files.txt"
MANIFEST_JSON="$WORK_DIR/$MANIFEST_FILE_NAME"

validate_and_extract_bundle "$WORK_DIR/$ARCHIVE_NAME" "$EXTRACT_DIR" "$MANIFEST_LIST" "$MANIFEST_JSON"
invoke_atomic_bundle_swap "$EXTRACT_DIR" "$INSTALL_DIR" "$MANIFEST_LIST" "$MANIFEST_JSON"

mkdir -p "$BIN_DIR"
WRAPPER_TMP="$BIN_DIR/.vaultra-wrapper.tmp.$$"
if [ -n "$CUSTOM_INSTALL_DIR" ]; then
    QUOTED_INSTALL_DIR="$(escape_posix_single_quote "$(normalize_dir_path "$INSTALL_DIR")")"
    printf '#!/bin/sh\nexec '\''%s/vaultra'\'' "$@"\n' "$QUOTED_INSTALL_DIR" > "$WRAPPER_TMP"
else
    cat > "$WRAPPER_TMP" <<'EOF'
#!/bin/sh
exec "$HOME/.local/share/vaultra/bin/vaultra" "$@"
EOF
fi
chmod 0755 "$WRAPPER_TMP"
mv -f "$WRAPPER_TMP" "$BIN_DIR/vaultra"

echo ""
echo "Installed Vaultra ${TAG_NAME} bundle to ${INSTALL_DIR}"
echo "Migrations installed to ${INSTALL_DIR}/db/migrations"
echo "Wrapper created at ${BIN_DIR}/vaultra"

case ":${PATH}:" in
    *":${BIN_DIR}:"*)
        ;;
    *)
        echo "Note: '${BIN_DIR}' is not in your PATH. Add it with:"
        echo "  export PATH=\"${BIN_DIR}:\$PATH\""
        ;;
esac

echo "Next steps:"
echo "  vaultra --version"
echo "  vaultra init"
echo "  vaultra doctor"
echo "  vaultra update"
