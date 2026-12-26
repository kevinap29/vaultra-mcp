import { EXTERNAL_LINKS, TEST_COUNT_RATIO } from './constants.ts';
import type { Lang } from './i18n.ts';

export type ChangelogCategory = 'added' | 'changed' | 'fixed' | 'security';
export type ChangelogFilter = 'all' | ChangelogCategory;
export type ReleaseBadge = 'latest' | 'security' | 'public';

export interface InlineTextPart {
	text: string;
	isCode: boolean;
}

export interface ChangelogItem {
	lead: Record<Lang, string>;
	text: Record<Lang, string>;
	subItems?: Record<Lang, string>[];
}

export interface ChangelogGroup {
	category: ChangelogCategory;
	items: ChangelogItem[];
}

export interface ChangelogRelease {
	id: string;
	version: string;
	date: string;
	tests: string;
	badges: ReleaseBadge[];
	releaseUrl: string;
	compareUrl: string | null;
	compareLabel?: string;
	shaUrl: string;
	hasUpgradeBlock: boolean;
	summary: Record<Lang, string>;
	groups: ChangelogGroup[];
}

export interface RoadmapItem {
	id: string;
	title: Record<Lang, string>;
	desc: Record<Lang, string>;
}

export const CHANGELOG_CATEGORY_STYLES: Record<
	ChangelogCategory,
	{ pillClass: string; dotClass: string }
> = {
	added: { pillClass: 'pill-emerald', dotClass: 'bg-emerald-400' },
	changed: { pillClass: 'pill-indigo', dotClass: 'bg-indigo-400' },
	fixed: { pillClass: 'pill-amber', dotClass: 'bg-amber-400' },
	security: { pillClass: 'pill-rose', dotClass: 'bg-rose-400' }
};

export const PLANNED_ROADMAP: readonly RoadmapItem[] = [
	{
		id: 'pgvector',
		title: {
			en: 'PostgreSQL (`pgvector`) Provider (`VaultraMcp.Providers.PgVector`)',
			id: 'Provider PostgreSQL (`pgvector`) (`VaultraMcp.Providers.PgVector`)'
		},
		desc: {
			en: 'Team-scale shared PostgreSQL memory store with native `vector` similarity indexing and transactional WAL durability.',
			id: 'Penyimpanan memori PostgreSQL skala tim dengan indeks kemiripan `vector` native dan durabilitas transaksional.'
		}
	},
	{
		id: 'chroma',
		title: {
			en: 'Chroma REST Provider (`VaultraMcp.Providers.Chroma`)',
			id: 'Provider Chroma REST (`VaultraMcp.Providers.Chroma`)'
		},
		desc: {
			en: 'Drop-in adapter for existing Chroma vector databases via `IMemoryStore`.',
			id: 'Adaptor siap pakai untuk basis data vektor Chroma melalui kontrak `IMemoryStore`.'
		}
	},
	{
		id: 'voyage-cohere',
		title: {
			en: 'Voyage AI & Cohere Embedding Adapters',
			id: 'Adaptor Embedding Voyage AI & Cohere'
		},
		desc: {
			en: 'Additional asymmetric retrieval providers implementing `IEmbeddingProvider` (`Document` vs `Query`).',
			id: 'Provider retrieval asimetris tambahan yang mengimplementasikan `IEmbeddingProvider` (`Document` vs `Query`).'
		}
	},
	{
		id: 'notion-kg',
		title: {
			en: 'Optional Notion & Knowledge Graph Backend Plugins',
			id: 'Plugin Backend Notion & Knowledge Graph Opsional'
		},
		desc: {
			en: 'Community-extensible mirrors and entity-graph backends built on `VaultraMcp.Abstractions`.',
			id: 'Mirror dan backend graf entitas berbasis komunitas di atas `VaultraMcp.Abstractions`.'
		}
	}
];

export const CHANGELOG_RELEASES: ChangelogRelease[] = [
	{
		id: 'v1.0.2',
		version: 'v1.0.2',
		date: '2026-12-26',
		tests: TEST_COUNT_RATIO,
		badges: ['latest', 'security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.2`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.1...v1.0.2`,
		compareLabel: 'v1.0.1...v1.0.2',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.2/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Full 9-Tool MCP Lifecycle, JSON Schema 2020-12 + `outputSchema` Precision, Batch Delete & Linux Installer Tar-Root Fix',
			id: 'Siklus Hidup 9 Tool MCP Lengkap, Presisi JSON Schema 2020-12 + `outputSchema`, Hapus Batch & Perbaikan Tar-Root Installer Linux'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: '5 New MCP Lifecycle Tools (9 Tools Total):',
							id: '5 Tool Siklus Hidup MCP Baru (Total 9 Tool):'
						},
						text: {
							en: 'Expanded Vaultra MCP to a complete 9-tool memory and namespace lifecycle across `--stdio` and Streamable HTTP `/mcp`:',
							id: 'Memperluas Vaultra MCP menjadi siklus hidup memori dan namespace lengkap berisi 9 tool pada `--stdio` maupun Streamable HTTP `/mcp`:'
						},
						subItems: [
							{
								en: '`memory_list`: Read-only paginated enumeration without requiring semantic queries (`namespace`, `category`, `repo_name`, `include_global`, substring `query`, `sort`: `newest|oldest|repo_asc`, `limit: 1..100`, cursor `offset`).',
								id: '`memory_list`: Enumerasi berhalaman read-only tanpa query semantik (`namespace`, `category`, `repo_name`, `include_global`, filter substring `query`, `sort`: `newest|oldest|repo_asc`, `limit: 1..100`, kursor `offset`).'
							},
							{
								en: '`memory_get`: Exact read-only single-record lookup by `point_id` returning full document text, metadata, links, and `source_path`.',
								id: '`memory_get`: Pencarian tepat satu catatan read-only berdasarkan `point_id` dengan isi dokumen lengkap, metadata, link, dan `source_path`.'
							},
							{
								en: '`memory_forget_batch`: 4-layer guarded bulk deletion for `1..50` `point_ids` (`allow_remote_delete`/`AllowStdioDelete`, `browse_only` rejection, ID validation + deduplication, two-step `confirm=false` preview `confirmation_required` -> `confirm=true` `deleted`).',
								id: '`memory_forget_batch`: Penghapusan massal terjaga 4 lapis untuk `1..50` `point_ids` (`allow_remote_delete`/`AllowStdioDelete`, penolakan `browse_only`, validasi + deduplikasi ID, pratinjau 2 tahap `confirm=false` `confirmation_required` -> `confirm=true` `deleted`).'
							},
							{
								en: '`memory_namespaces` & `memory_namespace_create`: Read-only discovery/single-namespace inspection plus idempotent namespace creation (`^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$`, `SecretGuard` scanned, rejects `browse_only` and single-namespace providers with `UNSUPPORTED_OPERATION`).',
								id: '`memory_namespaces` & `memory_namespace_create`: Discovery/inspeksi namespace read-only serta pembuatan namespace idempoten (`^[a-zA-Z0-9][a-zA-Z0-9._-]{0,63}$`, dipindai `SecretGuard`, menolak `browse_only` dan provider single-namespace dengan `UNSUPPORTED_OPERATION`).'
							}
						]
					},
					{
						lead: {
							en: 'JSON Schema 2020-12 Input Constraints & Typed `outputSchema` + `StructuredContent`:',
							id: 'Batasan Input JSON Schema 2020-12 & `outputSchema` + `StructuredContent` Bertipe:'
						},
						text: {
							en: 'All 9 MCP tools now expose formal JSON Schema 2020-12 input constraints (`enum`, `minimum`, `maximum`, `minLength`, `maxLength`, `minItems`, `maxItems`), strongly typed `outputSchema`, and dual `TextContentBlock` + `StructuredContent` responses verified by `85/85` automated tests.',
							id: 'Seluruh 9 tool MCP kini mengekspos batasan input formal JSON Schema 2020-12 (`enum`, `minimum`, `maximum`, `minLength`, `maxLength`, `minItems`, `maxItems`), `outputSchema` bertipe ketat, serta respons ganda `TextContentBlock` + `StructuredContent` terverifikasi `85/85` tes otomatis.'
						}
					},
					{
						lead: {
							en: 'Caller-Aware `delete_enabled` & Provider Batch Deletion (`DeleteManyAsync` / `OnDeletedManyAsync`):',
							id: '`delete_enabled` Sadar Pemanggil & Hapus Batch Provider (`DeleteManyAsync` / `OnDeletedManyAsync`):'
						},
						text: {
							en: 'Added `delete_enabled` to `memory_status` plus transactional `IMemoryStore.DeleteManyAsync` across SQLite, Qdrant, and Obsidian providers and `IMemoryMirror.OnDeletedManyAsync` preserving Obsidian Mode B managed-frontmatter protection (`id:` + `stored_by:`/`stored_at:`) so human notes are never deleted.',
							id: 'Menambahkan `delete_enabled` pada `memory_status` serta `IMemoryStore.DeleteManyAsync` lintas SQLite, Qdrant, dan Obsidian bersama `IMemoryMirror.OnDeletedManyAsync` yang menjaga proteksi frontmatter terkelola Obsidian Mode B agar catatan manusia tidak pernah terhapus.'
						}
					}
				]
			},
			{
				category: 'fixed',
				items: [
					{
						lead: {
							en: 'Linux/macOS Installer & `vaultra update` Tar Root `.` Entry Fix:',
							id: 'Perbaikan Entri Root Tar `.` pada Installer Linux/macOS & `vaultra update`:'
						},
						text: {
							en: 'Fixed `scripts/install.sh` (both Python `tarfile` and POSIX `awk` paths), `scripts/install.ps1`, and `vaultra update` (`SelfUpdateCommand`) rejecting valid GNU/BSD `.tar.gz` release archives containing a leading root `.` directory entry (`invalid path segment in \'.\'`) while keeping all Tar-Slip, Zip-Slip, non-directory `.`, nested `.`/`..`, and symlink rejection guards intact.',
							id: 'Memperbaiki `scripts/install.sh` (jalur Python `tarfile` maupun POSIX `awk`), `scripts/install.ps1`, dan `vaultra update` (`SelfUpdateCommand`) yang sebelumnya menolak arsip rilis `.tar.gz` GNU/BSD valid dengan entri direktori root `.` (`invalid path segment in \'.\'`) tanpa melemahkan proteksi Tar-Slip, Zip-Slip, non-direktori `.`, nested `.`/`..`, maupun symlink.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.1',
		version: 'v1.0.1',
		date: '2026-12-26',
		tests: '79/79',
		badges: ['security'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.1`,
		compareUrl: `${EXTERNAL_LINKS.github}/compare/v1.0.0...v1.0.1`,
		compareLabel: 'v1.0.0...v1.0.1',
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.1/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'MCP Tool Annotations & Rich TDQS Descriptions, CodeQL SAST, Glama.ai Ownership & GitHub Sponsors',
			id: 'Anotasi Tool MCP & Deskripsi TDQS Kaya, CodeQL SAST, Verifikasi Glama.ai & GitHub Sponsors'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'MCP Tool Annotations & Rich TDQS Descriptions:',
							id: 'Anotasi Tool MCP & Deskripsi TDQS Lengkap:'
						},
						text: {
							en: 'Added MCP behavioral annotations (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`), rich agent-facing tool/parameter descriptions, and shared `ServerInstructions` verified by automated stdio contract coverage (`79/79` tests passing).',
							id: 'Menambahkan anotasi perilaku MCP (`ReadOnly`, `Destructive`, `Idempotent`, `OpenWorld`), deskripsi tool/parameter yang jelas untuk agen, serta `ServerInstructions` bersama yang terverifikasi tes kontrak stdio (`79/79` tes lolos).'
						}
					},
					{
						lead: {
							en: 'CodeQL SAST Workflow, Glama.ai Verification & GitHub Sponsors:',
							id: 'Workflow CodeQL SAST, Verifikasi Glama.ai & GitHub Sponsors:'
						},
						text: {
							en: 'Added automated GitHub CodeQL security analysis workflow, `glama.json` ownership verification with the Glama MCP directory badge, GitHub Sponsors support UI, and visual README dashboard previews.',
							id: 'Menambahkan workflow analisis keamanan otomatis GitHub CodeQL, verifikasi kepemilikan `glama.json` beserta lencana direktori Glama MCP, UI dukungan GitHub Sponsors, dan pratinjau visual Dasbor di README.'
						}
					}
				]
			},
			{
				category: 'changed',
				items: [
					{
						lead: {
							en: 'Dependabot Dependency Updates & Major-Bump Guard:',
							id: 'Pembaruan Dependensi Dependabot & Pengaman Major-Bump:'
						},
						text: {
							en: 'Updated `FluentValidation` and GitHub Actions dependencies via Dependabot and added SemVer-major ignore rules to keep `.NET 10` and SvelteKit builds predictable.',
							id: 'Memperbarui `FluentValidation` serta dependensi GitHub Actions melalui Dependabot dan menambahkan aturan abaikan major SemVer agar build `.NET 10` dan SvelteKit tetap stabil.'
						}
					}
				]
			}
		]
	},
	{
		id: 'v1.0.0',
		version: 'v1.0.0',
		date: '2026-12-25',
		tests: '78/78',
		badges: ['security', 'public'],
		releaseUrl: `${EXTERNAL_LINKS.github}/releases/tag/v1.0.0`,
		compareUrl: null,
		shaUrl: `${EXTERNAL_LINKS.github}/releases/download/v1.0.0/SHA256SUMS.txt`,
		hasUpgradeBlock: true,
		summary: {
			en: 'Initial Public Release — Modular .NET 10 Memory Vault, `vaultra` CLI & Self-Updater, OAuth 2.1, SecretGuard & Bilingual Docs Website',
			id: 'Rilis Publik Perdana — Brankas Memori .NET 10 Modular, CLI `vaultra` & Self-Updater, OAuth 2.1, SecretGuard & Situs Dokumentasi Dwibahasa'
		},
		groups: [
			{
				category: 'added',
				items: [
					{
						lead: {
							en: 'Modular Plugin Architecture (`VaultraMcp.Abstractions`):',
							id: 'Arsitektur Plugin Modular (`VaultraMcp.Abstractions`):'
						},
						text: {
							en: 'Public zero-framework contracts (`IMemoryStore`, `IMemoryMirror`, `IEmbeddingProvider` with `EmbeddingPurpose.Document | Query`, `MemoryStoreCapabilities`) backed by Vertical Slice Architecture and a lightweight custom `IMediator`.',
							id: 'Kontrak publik tanpa dependensi framework (`IMemoryStore`, `IMemoryMirror`, `IEmbeddingProvider` dengan `EmbeddingPurpose.Document | Query`, `MemoryStoreCapabilities`) di atas Vertical Slice Architecture dan `IMediator` ringan.'
						}
					},
					{
						lead: {
							en: 'Pluggable Storage Providers (`IMemoryStore`) & One-Way Mirror (`IMemoryMirror`):',
							id: 'Provider Storage Pluggable (`IMemoryStore`) & Mirror Satu Arah (`IMemoryMirror`):'
						},
						text: {
							en: 'Switch storage engines cleanly without changing MCP client configuration:',
							id: 'Ganti mesin penyimpanan tanpa mengubah konfigurasi klien MCP:'
						},
						subItems: [
							{
								en: '`sqlite` (Default — Zero Dependency): SQLite WAL + FTS5 BM25 + float32 BLOB cosine vector + Hybrid Reciprocal Rank Fusion (RRF) + `memory_links` (`db/migrations/002_init_sqlite_store.sql`).',
								id: '`sqlite` (Default — Tanpa Dependensi): SQLite WAL + FTS5 BM25 + vektor kosinus float32 BLOB + Hybrid RRF + `memory_links` (`db/migrations/002_init_sqlite_store.sql`).'
							},
							{
								en: '`qdrant`: Qdrant REST backend supporting `standard` and `legacy-qdrant-flat` (`agent_hub_memory` unnamed 384d Cosine, RFC 4122 UUIDv5 dedup, secondary `browse_only` collections).',
								id: '`qdrant`: Backend REST Qdrant mendukung `standard` dan `legacy-qdrant-flat` (`agent_hub_memory` 384d Cosine, dedup RFC 4122 UUIDv5, koleksi sekunder `browse_only`).'
							},
							{
								en: '`obsidian` (Mode A Primary Store & Mode B One-Way Mirror): Markdown `.md` notes with YAML frontmatter and `[[wikilinks]]`, incremental SHA-256 SQLite sidecar (`003_init_obsidian_sidecar.sql`), shared `MarkdownMemoryCodec`, and strict managed-frontmatter protection (`id:` + `stored_by:`/`stored_at:`).',
								id: '`obsidian` (Mode A Penyimpanan Utama & Mode B Mirror Satu Arah): Catatan `.md` dengan YAML frontmatter & `[[wikilinks]]`, sidecar SQLite SHA-256 (`003_init_obsidian_sidecar.sql`), `MarkdownMemoryCodec`, dan proteksi frontmatter terkelola.'
							}
						]
					},
					{
						lead: {
							en: '5 Pluggable Embedding Providers (`IEmbeddingProvider`):',
							id: '5 Provider Embedding Pluggable (`IEmbeddingProvider`):'
						},
						text: {
							en: 'Supports `none` (lexical FTS5 instant start), `onnx` (local INT8 `BAAI/bge-small-en-v1.5`, CLS index 0 + L2 norm, `EnableCpuMemArena=false`, `EnableMemoryPattern=false`, `SemaphoreSlim(1,1)`, Linux `libc!malloc_trim(0)`), `ollama` (`/api/embed`), `openai` (OpenAI-compatible `/embeddings`), and `gemini` (`embedContent` with `RETRIEVAL_DOCUMENT`/`RETRIEVAL_QUERY` and `x-goog-api-key`).',
							id: 'Mendukung `none` (FTS5 leksikal instan), `onnx` (`BAAI/bge-small-en-v1.5` INT8 lokal dengan `EnableCpuMemArena=false`, `SemaphoreSlim(1,1)`, dan `libc!malloc_trim(0)` di Linux), `ollama` (`/api/embed`), `openai` (`/embeddings`), serta `gemini` (`embedContent` via header `x-goog-api-key`).'
						}
					},
					{
						lead: {
							en: 'Friendly `vaultra` CLI, One-Liner Installers & `vaultra update` Self-Updater:',
							id: 'CLI `vaultra`, Skrip Instalasi Satu Baris & Self-Updater `vaultra update`:'
						},
						text: {
							en: 'Dual MCP transport (Stateless Streamable HTTP `/mcp` + local `--stdio` routing logs strictly to `stderr`), 4 MCP tools (`memory_search`, `memory_store`, `memory_forget`, `memory_status`), CLI commands (`init`, `hash-passphrase`, `doctor`, `download-model`, `mirror-sync`, `update`, `--version`), and SHA-256 verified installers (`scripts/install.ps1` & `scripts/install.sh`) with automatic `db/migrations/*.sql` bundling.',
							id: 'Transport MCP ganda (Streamable HTTP `/mcp` + `--stdio` lokal ke `stderr`), 4 tool MCP (`memory_search`, `memory_store`, `memory_forget`, `memory_status`), subperintah CLI (`init`, `hash-passphrase`, `doctor`, `download-model`, `mirror-sync`, `update`, `--version`), serta installer terverifikasi SHA-256 (`scripts/install.ps1` & `scripts/install.sh`).'
						}
					},
					{
						lead: {
							en: 'Operator Dashboard (`frontend/`) & Bilingual Docs Website (`website/`):',
							id: 'Dasbor Operator (`frontend/`) & Situs Dokumentasi Dwibahasa (`website/`):'
						},
						text: {
							en: 'Embedded 5-tab SvelteKit 3.7 / Svelte 5.63 / Tailwind v4 Operator Dashboard (`Overview`, `Explorer`, `Providers & Setup` with 6-client snippet generator, `Auth & Connectors`, `Audit Log` via SSE `/admin/api/events`) plus standalone bilingual EN/ID docs, interactive `/changelog`, and `/demo` site deployed to GitHub Pages.',
							id: 'Dasbor Operator 5 tab tertanam berbasis SvelteKit 3.7 / Svelte 5.63 / Tailwind v4 (`Overview`, `Explorer`, `Providers & Setup`, `Auth & Connectors`, `Audit Log` via SSE `/admin/api/events`) ditambah situs dokumentasi dwibahasa EN/ID, `/changelog` interaktif, dan `/demo` di GitHub Pages.'
						}
					},
					{
						lead: {
							en: 'Hardened Open-Source Packaging & CI/CD:',
							id: 'Pemaketan Open-Source & CI/CD Terverifikasi:'
						},
						text: {
							en: '3-stage `deploy/Dockerfile`, `deploy/docker-compose.yml` (`cap_drop: [ALL]`, `no-new-privileges:true`, `sqlite`/`qdrant`/`ollama` profiles), `deploy/systemd/vaultra.service`, 40-char SHA-pinned `.github/workflows/{ci,release,pages}.yml`, `.github/FUNDING.yml`, Apache-2.0 License, and `78/78` automated tests.',
							id: '`deploy/Dockerfile` 3 tahap, `deploy/docker-compose.yml` (`cap_drop: [ALL]`, `no-new-privileges:true`), `deploy/systemd/vaultra.service`, workflow GitHub Actions tersemat SHA-40, `.github/FUNDING.yml`, lisensi Apache-2.0, serta `78/78` tes otomatis lolos.'
						}
					}
				]
			},
			{
				category: 'security',
				items: [
					{
						lead: {
							en: 'Built-in OAuth 2.1 + PKCE (`S256`) & Static Bearer PAT:',
							id: 'OAuth 2.1 + PKCE (`S256`) Bawaan & Bearer PAT Statis:'
						},
						text: {
							en: 'Dual RFC 9728 + RFC 8414 discovery, `client_secret_basic` (`Uri.UnescapeDataString`) & `client_secret_post`, rotating refresh token families (`BEGIN IMMEDIATE`), narrowed Option A `AllowedRedirectUriPatterns` with canonicalized redirect URI persistence, SHA-256-hashed PATs (`vlt_live_*` + configurable `AcceptedPatPrefixes` e.g. `cmm_live_*`), and per-IP rate limiting + sanitized failure auditing on `/mcp`.',
							id: 'Discovery ganda RFC 9728 + RFC 8414, `client_secret_basic/post`, rotasi refresh token (`BEGIN IMMEDIATE`), kanonisasi redirect URI Option A, PAT ter-hash SHA-256 (`vlt_live_*` + `AcceptedPatPrefixes`), serta pembatasan laju per-IP pada `/mcp`.'
						}
					},
					{
						lead: {
							en: '`SecretGuard` (15 Rules + Custom Prefix) & `VaultPathGuard`:',
							id: '`SecretGuard` (15 Aturan + Prefix Kustom) & `VaultPathGuard`:'
						},
						text: {
							en: 'Scans `Content`, `TopicKey`, `Tags`, `Links`, `Namespace`, `RepoName`, and `Subdir` before embedding or upsert (1:1 parity across backend & dashboard). `VaultPathGuard` blocks symlink/reparse-point escapes and enforces a 2 MiB file-size cap in Obsidian vaults.',
							id: 'Memindai `Content`, `TopicKey`, `Tags`, `Links`, `Namespace`, `RepoName`, dan `Subdir` sebelum embed/upsert (paritas 1:1 backend & dashboard). `VaultPathGuard` memblokir escape symlink/reparse-point dan membatasi ukuran berkas 2 MiB di vault Obsidian.'
						}
					},
					{
						lead: {
							en: '4-Layer `memory_forget`, Loopback Isolation & Dynamic SHA-256 CSP:',
							id: '`memory_forget` 4 Lapis, Isolasi Loopback & CSP SHA-256 Dinamis:'
						},
						text: {
							en: 'Requires `allow_remote_delete = true` and `confirm = true`, enforces `DirectPeerLoopbackMiddleware` with fail-closed `IsSameOriginRequest` & `/mcp` `Origin` validation, `AllowAutoRedirect = false` on outbound provider HTTP clients, SSE logout revocation & subscriber caps, `Referrer-Policy: same-origin`, `SameSite=Strict` cookies, and zero raw `ex.Message` leaks.',
							id: 'Mewajibkan `allow_remote_delete = true` & `confirm = true`, menegakkan `DirectPeerLoopbackMiddleware` + `IsSameOriginRequest` fail-closed, `AllowAutoRedirect = false` di klien HTTP provider, pencabutan sesi SSE saat logout, cookie `SameSite=Strict`, serta nol kebocoran `ex.Message` mentah.'
						}
					}
				]
			}
		]
	}
];

/**
 * Safely splits backtick-delimited inline code segments into structured tokens
 * so Svelte can render `<code>` without `{@html}`.
 */
export function parseInlineCode(rawText: string): InlineTextPart[] {
	const parts = rawText.split('`');
	if (parts.length <= 1) {
		return rawText ? [{ text: rawText, isCode: false }] : [];
	}

	const tokens: InlineTextPart[] = [];
	const hasUnmatchedTrailing = parts.length % 2 === 0;

	for (let i = 0; i < parts.length; i++) {
		const segment = parts[i];
		if (!segment) continue;
		const isTrailingLiteral = hasUnmatchedTrailing && i === parts.length - 1;
		const isCode = i % 2 === 1 && !isTrailingLiteral;
		tokens.push({
			text: isTrailingLiteral ? '`' + segment : segment,
			isCode
		});
	}

	return tokens;
}

export function countChangelogCategories(
	releases: readonly ChangelogRelease[]
): Record<ChangelogFilter, number> {
	const counts: Record<ChangelogFilter, number> = {
		all: 0,
		added: 0,
		changed: 0,
		fixed: 0,
		security: 0
	};

	for (const rel of releases) {
		for (const grp of rel.groups) {
			const count = grp.items.length;
			counts.all += count;
			counts[grp.category] += count;
		}
	}

	return counts;
}

export function itemMatchesQuery(item: ChangelogItem, normalizedQuery: string): boolean {
	if (!normalizedQuery) return true;
	const haystack = [
		item.lead.en,
		item.lead.id,
		item.text.en,
		item.text.id,
		...(item.subItems ? item.subItems.flatMap((sub) => [sub.en, sub.id]) : [])
	]
		.join(' ')
		.toLowerCase();
	return haystack.includes(normalizedQuery);
}

export function filterChangelogReleases(
	releases: readonly ChangelogRelease[],
	category: ChangelogFilter,
	rawQuery: string
): ChangelogRelease[] {
	const q = rawQuery.trim().toLowerCase();
	const filtered: ChangelogRelease[] = [];

	for (const rel of releases) {
		const releaseHit =
			q.length > 0 &&
			(rel.version.toLowerCase().includes(q) ||
				rel.date.toLowerCase().includes(q) ||
				rel.summary.en.toLowerCase().includes(q) ||
				rel.summary.id.toLowerCase().includes(q));

		const groups: ChangelogGroup[] = [];
		for (const grp of rel.groups) {
			if (category !== 'all' && grp.category !== category) continue;
			const items = grp.items.filter((item) => releaseHit || itemMatchesQuery(item, q));
			if (items.length > 0) {
				groups.push({ category: grp.category, items });
			}
		}

		if (groups.length > 0) {
			filtered.push({ ...rel, groups });
		}
	}

	return filtered;
}
