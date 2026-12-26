import { NAMESPACE_MODE_FULL } from './constants.ts';
import type { MemorySearchHitDto, MemoryStoreCapabilitiesDto } from './types.ts';

export type SemanticTone = 'sky' | 'rose' | 'violet' | 'emerald' | 'amber' | 'indigo' | 'zinc';

export interface SecretScanResult {
	blocked: boolean;
	rule?: string;
	message?: string;
}

const SECRET_RULES: readonly { rule: string; label: string; regex: RegExp }[] = [
	{
		rule: 'private_key_block',
		label: 'Private key PEM block',
		regex: /-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----/
	},
	{
		rule: 'github_token',
		label: 'GitHub token prefix',
		regex: /\b(?:ghp|gho|ghu|ghs)_[A-Za-z0-9]{16,}\b|\bgithub_pat_[A-Za-z0-9_]{20,}\b/
	},
	{
		rule: 'gitlab_token',
		label: 'GitLab PAT prefix',
		regex: /\bglpat-[A-Za-z0-9_-]{12,}\b/
	},
	{
		rule: 'openai_anthropic_key',
		label: 'AI provider secret key',
		regex: /\bsk-(?:proj-|ant-)?[A-Za-z0-9_-]{20,}\b/
	},
	{
		rule: 'stripe_key',
		label: 'Stripe live API key',
		regex: /\b(?:sk|rk)_live_[0-9A-Za-z]{16,}\b/
	},
	{
		rule: 'slack_token',
		label: 'Slack token',
		regex: /\bxox[baprs]-[0-9A-Za-z-]{10,}\b/
	},
	{
		rule: 'huggingface_token',
		label: 'Hugging Face access token',
		regex: /\bhf_[A-Za-z0-9]{20,}\b/
	},
	{
		rule: 'npm_token',
		label: 'npm access token',
		regex: /\bnpm_[A-Za-z0-9]{20,}\b/
	},
	{
		rule: 'aws_access_key',
		label: 'AWS access key ID',
		regex: /\b(?:AKIA|ASIA)[0-9A-Z]{16}\b/
	},
	{
		rule: 'google_api_key',
		label: 'Google API key',
		regex: /\bAIza[0-9A-Za-z\-_]{35}\b/
	},
	{
		rule: 'mcp_internal_token',
		label: 'Vaultra / Central Memory / Haspra token prefix',
		regex: /\b(?:vlt_(?:live|at|rt|sec|code|sess|poll)|cmm_(?:live|at|rt|sec|code|sess|poll)|haspra_(?:live|at|rt|secret|code|poll))_[A-Za-z0-9_-]{10,}\b/
	},
	{
		rule: 'inline_credential_assignment',
		label: 'Inline credential assignment',
		regex: /\b(?:api_key|apikey|secret_key|access_token|refresh_token|client_secret|qdrant_api_key|gemini_api_key|openai_api_key|owner_passphrase|password|passwd)\s*[:=]\s*['"]?[^\s'"]{8,}/i
	},
	{
		rule: 'bearer_token_header',
		label: 'Authorization Bearer header',
		regex: /\bAuthorization\s*:\s*Bearer\s+[A-Za-z0-9._~+/=-]{16,}/i
	},
	{
		rule: 'raw_jwt',
		label: 'Raw JSON Web Token (JWT)',
		regex: /\beyJ[A-Za-z0-9_-]{10,}\.eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b/
	},
	{
		rule: 'url_credentials',
		label: 'URL with embedded credentials',
		regex: /\bhttps?:\/\/[^/\s:@]+:[^/\s@]+@/i
	}
];

export function scanForSecrets(content: string): SecretScanResult {
	if (!content.trim()) return { blocked: false };
	for (const entry of SECRET_RULES) {
		if (entry.regex.test(content)) {
			return {
				blocked: true,
				rule: entry.rule,
				message: `SecretGuard Triggered: matches ${entry.label} (${entry.rule}). Remove raw credentials before saving.`
			};
		}
	}
	return { blocked: false };
}

export function badgeClasses(tone: SemanticTone): string {
	switch (tone) {
		case 'sky':
			return 'inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] font-mono font-medium border whitespace-nowrap shrink-0 bg-sky-500/15 text-sky-700 dark:text-sky-300 border-sky-500/30';
		case 'rose':
			return 'inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] font-mono font-medium border whitespace-nowrap shrink-0 bg-rose-500/15 text-rose-700 dark:text-rose-300 border-rose-500/30';
		case 'violet':
			return 'inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] font-mono font-medium border whitespace-nowrap shrink-0 bg-violet-500/15 text-violet-700 dark:text-violet-300 border-violet-500/30';
		case 'emerald':
			return 'inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] font-mono font-medium border whitespace-nowrap shrink-0 bg-emerald-500/15 text-emerald-700 dark:text-emerald-300 border-emerald-500/30';
		case 'amber':
			return 'inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] font-mono font-medium border whitespace-nowrap shrink-0 bg-amber-500/15 text-amber-700 dark:text-amber-300 border-amber-500/30';
		case 'indigo':
			return 'inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] font-mono font-medium border whitespace-nowrap shrink-0 bg-indigo-500/15 text-indigo-700 dark:text-indigo-300 border-indigo-500/30';
		default:
			return 'inline-flex items-center gap-1 px-2 py-0.5 rounded-md text-[11px] font-mono font-medium border whitespace-nowrap shrink-0 bg-zinc-500/10 text-zinc-700 dark:text-zinc-300 border-zinc-500/25';
	}
}

export function storageProviderTone(providerId: string | null | undefined): SemanticTone {
	switch ((providerId ?? '').toLowerCase()) {
		case 'sqlite':
			return 'sky';
		case 'qdrant':
			return 'rose';
		case 'obsidian':
			return 'violet';
		default:
			return 'indigo';
	}
}

export function storageProviderLabel(providerId: string | null | undefined): string {
	switch ((providerId ?? '').toLowerCase()) {
		case 'sqlite':
			return 'SQLite';
		case 'qdrant':
			return 'Qdrant';
		case 'obsidian':
			return 'Obsidian';
		default:
			return providerId ? providerId.toUpperCase() : 'Storage';
	}
}

export function namespaceEntityLabel(providerId: string | null | undefined): string {
	switch ((providerId ?? '').toLowerCase()) {
		case 'qdrant':
			return 'Collection';
		case 'obsidian':
			return 'Vault Folder';
		default:
			return 'Namespace';
	}
}

export function embeddingProviderTone(providerId: string | null | undefined): SemanticTone {
	switch ((providerId ?? '').toLowerCase()) {
		case 'onnx':
			return 'emerald';
		case 'ollama':
		case 'openai':
		case 'gemini':
			return 'amber';
		case 'none':
			return 'sky';
		default:
			return 'zinc';
	}
}

export function embeddingProviderLabel(providerId: string | null | undefined): string {
	switch ((providerId ?? '').toLowerCase()) {
		case 'onnx':
			return 'ONNX';
		case 'ollama':
			return 'Ollama';
		case 'openai':
			return 'OpenAI-Compat';
		case 'gemini':
			return 'Gemini';
		case 'none':
			return 'None (FTS)';
		default:
			return providerId ? providerId.toUpperCase() : 'Embed';
	}
}

export function namespaceModeLabel(mode: string | null | undefined, badge?: string | null): string {
	if (badge && badge.trim().length > 0) return badge.trim();
	return mode === NAMESPACE_MODE_FULL ? 'Full' : 'Browse Only';
}

export function namespaceModeTone(
	mode: string | null | undefined,
	badge?: string | null
): SemanticTone {
	const b = (badge ?? '').toLowerCase();
	if (mode !== NAMESPACE_MODE_FULL || b.includes('browse')) return 'amber';
	if (b.includes('markdown') || b.includes('obsidian')) return 'violet';
	if (b.includes('legacy') || b.includes('compat')) return 'rose';
	if (b.includes('hybrid') || b.includes('fts')) return 'sky';
	return 'indigo';
}

export function categoryTone(category: string | null | undefined): SemanticTone {
	switch ((category ?? '').toLowerCase()) {
		case 'blueprint':
		case 'architecture':
			return 'indigo';
		case 'decision':
			return 'violet';
		case 'pattern':
			return 'sky';
		case 'reference':
			return 'emerald';
		case 'security':
		case 'migration':
			return 'amber';
		default:
			return 'zinc';
	}
}

export function categoryBadgeClasses(category: string | null | undefined): string {
	return badgeClasses(categoryTone(category));
}

export function outcomeTone(outcome: string | null | undefined): SemanticTone {
	const v = (outcome ?? '').toLowerCase();
	if (v === 'success' || v === 'active' || v === 'ok' || v === 'approved' || v === 'synced') {
		return 'emerald';
	}
	if (v === 'pending' || v === 'warning' || v === 'confirmation_required') {
		return 'amber';
	}
	if (v === 'denied' || v === 'blocked' || v === 'error' || v === 'failed') {
		return 'rose';
	}
	return 'zinc';
}

export function outcomeBadgeClasses(outcome: string | null | undefined): string {
	return badgeClasses(outcomeTone(outcome));
}

export function capabilityBadges(
	caps: MemoryStoreCapabilitiesDto | null | undefined,
	embeddingDimensions?: number
): { label: string; tone: SemanticTone }[] {
	if (!caps) return [];
	const items: { label: string; tone: SemanticTone }[] = [];
	if (caps.supportsHybridSearch) items.push({ label: 'Hybrid RRF', tone: 'indigo' });
	if (caps.supportsFullTextSearch) items.push({ label: 'FTS5', tone: 'sky' });
	if (caps.supportsVectorSearch) {
		items.push({
			label:
				embeddingDimensions && embeddingDimensions > 0
					? `Vector ${embeddingDimensions}d`
					: 'Vector',
			tone: 'emerald'
		});
	}
	if (caps.supportsMarkdownSource) items.push({ label: 'Markdown SoT', tone: 'violet' });
	if (caps.supportsLinks) items.push({ label: '[[Wikilinks]]', tone: 'violet' });
	if (caps.legacyQdrantFlatCompatible) items.push({ label: 'Legacy Compat', tone: 'rose' });
	if (caps.supportsMultipleNamespaces) items.push({ label: 'Multi-NS', tone: 'zinc' });
	return items;
}

export function formatUtcTimestamp(iso: string | null | undefined): string {
	if (!iso) return '—';
	const d = new Date(iso);
	if (Number.isNaN(d.getTime())) return iso;
	return d.toLocaleString(undefined, {
		year: 'numeric',
		month: '2-digit',
		day: '2-digit',
		hour: '2-digit',
		minute: '2-digit',
		second: '2-digit',
		hour12: false
	});
}

export function formatTimeShort(iso: string | null | undefined): string {
	if (!iso) return '—';
	const d = new Date(iso);
	if (Number.isNaN(d.getTime())) return iso;
	return d.toLocaleTimeString(undefined, {
		hour: '2-digit',
		minute: '2-digit',
		second: '2-digit',
		hour12: false
	});
}

export function formatUnixEpoch(seconds: number | null | undefined): string {
	if (seconds == null || Number.isNaN(seconds)) return '—';
	return formatUtcTimestamp(new Date(seconds * 1000).toISOString());
}

export function formatRelativeTime(iso: string | null | undefined): string {
	if (!iso) return 'Never';
	const d = new Date(iso);
	if (Number.isNaN(d.getTime())) return iso;
	const diffSec = Math.round((Date.now() - d.getTime()) / 1000);
	if (diffSec < 15) return 'Just now';
	if (diffSec < 60) return `${Math.max(0, diffSec)}s ago`;
	if (diffSec < 3600) return `${Math.floor(diffSec / 60)}m ago`;
	if (diffSec < 86400) return `${Math.floor(diffSec / 3600)}h ago`;
	return `${Math.floor(diffSec / 86400)}d ago`;
}

export function formatUnixEpochRelative(seconds: number | null | undefined): string {
	if (seconds == null || Number.isNaN(seconds)) return '—';
	return formatRelativeTime(new Date(seconds * 1000).toISOString());
}

export function dedupeStrings(items: readonly string[] | null | undefined): string[] {
	if (!items || items.length === 0) return [];
	const seen = new Set<string>();
	const result: string[] = [];
	for (const raw of items) {
		const trimmed = raw?.trim();
		if (!trimmed) continue;
		const key = trimmed.toLowerCase();
		if (seen.has(key)) continue;
		seen.add(key);
		result.push(trimmed);
	}
	return result;
}

export function deriveMemoryHeadline(hit: MemorySearchHitDto): string {
	const firstNonEmpty = hit.document
		.split(/\r?\n/)
		.map((l) => l.trim().replace(/^#+\s*/, ''))
		.find((l) => l.length > 0);
	if (firstNonEmpty) {
		return firstNonEmpty.length > 96 ? `${firstNonEmpty.slice(0, 96)}…` : firstNonEmpty;
	}
	return hit.topicKey || hit.pointId.slice(0, 12);
}

export function buildMarkdownPreview(hit: MemorySearchHitDto, namespace: string): string {
	if (hit.markdownPreview && hit.markdownPreview.trim().length > 0) {
		return hit.markdownPreview;
	}
	const tags = dedupeStrings(hit.tags);
	const links = dedupeStrings(hit.links);
	const lines: string[] = [
		'---',
		`id: "${hit.pointId}"`,
		`namespace: "${namespace}"`,
		`category: "${hit.category ?? 'note'}"`,
		`repo_name: "${hit.repoName ?? 'global'}"`,
		`subdir: "${hit.subdir ?? '.'}"`,
		...(hit.topicKey ? [`topic_key: "${hit.topicKey}"`] : []),
		`tags: [${tags.map((t) => `"${t}"`).join(', ')}]`,
		...(hit.storedAt != null ? [`stored_at: ${hit.storedAt}`] : []),
		...(hit.storedBy ? [`stored_by: "${hit.storedBy}"`] : []),
		'---',
		'',
		hit.document
	];
	if (links.length > 0) {
		lines.push('', '## Related', ...links.map((l) => `- [[${l}]]`));
	}
	return lines.join('\n');
}

export function formatSemVerTag(
	version: string | null | undefined,
	fallback = '1.0.2'
): string {
	const raw = (version?.trim() || fallback.trim() || '1.0.2').replace(/^v+/i, '');
	return `v${raw || '1.0.2'}`;
}
