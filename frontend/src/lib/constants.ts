import type {
	AuditSortMode,
	ClientSnippetTab,
	MemorySearchMode,
	MemorySortMode
} from './types.ts';

export const APP_VERSION: string =
	typeof __APP_VERSION__ === 'string' && __APP_VERSION__.trim().length > 0
		? __APP_VERSION__.trim()
		: '1.0.2';

export const THEME_STORAGE_KEY = 'vaultra_theme';
export const DEFAULT_PRIMARY_NAMESPACE = 'default';
export const NAMESPACE_MODE_FULL = 'full';
export const NAMESPACE_MODE_BROWSE_ONLY = 'browse_only';

export const DEFAULT_ALLOWED_CATEGORIES = [
	'blueprint',
	'decision',
	'pattern',
	'note',
	'reference'
] as const;

export const AUDIT_FILTER_CATEGORIES = [
	'All',
	'MCP Tools',
	'OAuth',
	'Admin',
	'Mirror',
	'Denied/Error'
] as const;

export const MEMORY_SORT_OPTIONS: readonly { value: MemorySortMode; label: string }[] = [
	{ value: 'newest', label: 'Sort: Newest' },
	{ value: 'oldest', label: 'Sort: Oldest' },
	{ value: 'score_desc', label: 'Sort: Relevance' },
	{ value: 'repo_asc', label: 'Sort: Repo (A–Z)' }
];

export const SEARCH_MODE_OPTIONS: readonly { value: MemorySearchMode; label: string }[] = [
	{ value: 'auto', label: 'Auto' },
	{ value: 'hybrid', label: 'Hybrid RRF' },
	{ value: 'semantic', label: 'Semantic' },
	{ value: 'lexical', label: 'Lexical FTS' }
];

export const AUDIT_SORT_OPTIONS: readonly { value: AuditSortMode; label: string }[] = [
	{ value: 'newest', label: 'Sort: Newest' },
	{ value: 'oldest', label: 'Sort: Oldest' },
	{ value: 'latency_desc', label: 'Sort: Slowest (ms ↓)' },
	{ value: 'latency_asc', label: 'Sort: Fastest (ms ↑)' }
];

export const CLIENT_SNIPPET_TABS: readonly { id: ClientSnippetTab; label: string }[] = [
	{ id: 'claudeDesktopStdio', label: 'Claude Desktop (stdio)' },
	{ id: 'cursorStdio', label: 'Cursor (stdio)' },
	{ id: 'cursorHttp', label: 'Cursor (HTTP)' },
	{ id: 'antigravityPat', label: 'Antigravity (PAT)' },
	{ id: 'geminiWebOAuthSummary', label: 'Gemini Web (OAuth 2.1)' },
	{ id: 'dockerCompose', label: 'Docker Compose' }
];

export const DEBOUNCE_MS = 260;

export const SSE_EVENTS = [
	'connected',
	'memory_changed',
	'oauth_consent_pending',
	'oauth_consent_resolved',
	'tokens_changed',
	'settings_changed',
	'mirror_synced',
	'audit_entry'
] as const;

export type NavTab = 'overview' | 'explorer' | 'providers' | 'auth' | 'audit';

export const NAV_TABS: readonly { id: NavTab; label: string; shortLabel: string; pill?: string }[] =
	[
		{ id: 'overview', label: 'Overview', shortLabel: 'Overview' },
		{ id: 'explorer', label: 'Memory Explorer', shortLabel: 'Explorer' },
		{ id: 'providers', label: 'Providers & Setup', shortLabel: 'Providers', pill: 'OSS' },
		{ id: 'auth', label: 'Auth & Connectors', shortLabel: 'Auth' },
		{ id: 'audit', label: 'Audit Log', shortLabel: 'Audit' }
	];
