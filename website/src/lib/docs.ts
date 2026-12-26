import { CHANGELOG_RELEASES } from './changelog.ts';
import { CLI_SEARCH_COMMANDS, MCP_TOOLS } from './constants.ts';
import type { Lang } from './i18n.ts';

export type DocGroupId =
	| 'getting-started'
	| 'storage-embeddings'
	| 'arch-sec'
	| 'clients-migration'
	| 'reference';

export interface DocHeading {
	id: string;
	text: string;
	level: 2 | 3;
}

export interface DocFrontmatter {
	slug: string;
	group: DocGroupId;
	title: string;
	lead: string;
	headings: DocHeading[];
	keywords?: string[];
}

interface DocModule {
	metadata: DocFrontmatter;
	html: string;
}

export interface DocGroupDef {
	id: DocGroupId;
	label: Record<Lang, string>;
	pages: string[];
}

export const DOCS_GROUPS: DocGroupDef[] = [
	{
		id: 'getting-started',
		label: { en: 'Getting Started', id: 'Memulai' },
		pages: ['quick-start', 'installation-update']
	},
	{
		id: 'storage-embeddings',
		label: { en: 'Storage & Embeddings', id: 'Penyimpanan & Embedding' },
		pages: ['storage-providers', 'embedding-providers']
	},
	{
		id: 'arch-sec',
		label: { en: 'Architecture & Security', id: 'Arsitektur & Keamanan' },
		pages: ['security-oauth', 'operator-dashboard']
	},
	{
		id: 'clients-migration',
		label: { en: 'Clients & Migration', id: 'Klien AI & Migrasi' },
		pages: ['mcp-clients', 'migration-plugins']
	},
	{
		id: 'reference',
		label: { en: 'Reference', id: 'Referensi' },
		pages: ['mcp-tools', 'cli-troubleshooting']
	}
];

export const DOCS_ORDER: string[] = DOCS_GROUPS.flatMap((g) => g.pages);

const docModules = import.meta.glob<DocModule>('../content/docs/*/*.md', { eager: true });

function resolveModule(lang: Lang, slug: string): DocModule | null {
	const key = `../content/docs/${lang}/${slug}.md`;
	return docModules[key] ?? null;
}

export interface ResolvedDocPage {
	lang: Lang;
	slug: string;
	html: string;
	meta: DocFrontmatter;
	groupLabel: string;
	prev: { slug: string; title: string } | null;
	next: { slug: string; title: string } | null;
}

export function getDocPage(lang: Lang, slug: string): ResolvedDocPage | null {
	const mod = resolveModule(lang, slug);
	if (!mod) return null;

	const idx = DOCS_ORDER.indexOf(slug);
	const prevSlug = idx > 0 ? DOCS_ORDER[idx - 1] : null;
	const nextSlug = idx >= 0 && idx < DOCS_ORDER.length - 1 ? DOCS_ORDER[idx + 1] : null;

	const prevMod = prevSlug ? resolveModule(lang, prevSlug) : null;
	const nextMod = nextSlug ? resolveModule(lang, nextSlug) : null;
	const group = DOCS_GROUPS.find((g) => g.id === mod.metadata.group);

	return {
		lang,
		slug,
		html: mod.html,
		meta: mod.metadata,
		groupLabel: group ? group.label[lang] : 'Docs',
		prev: prevSlug && prevMod ? { slug: prevSlug, title: prevMod.metadata.title } : null,
		next: nextSlug && nextMod ? { slug: nextSlug, title: nextMod.metadata.title } : null
	};
}

export interface SidebarGroup {
	id: DocGroupId;
	label: string;
	items: { slug: string; title: string }[];
}

export function getSidebarGroups(lang: Lang): SidebarGroup[] {
	return DOCS_GROUPS.map((group) => ({
		id: group.id,
		label: group.label[lang],
		items: group.pages
			.map((slug) => {
				const mod = resolveModule(lang, slug);
				return mod ? { slug, title: mod.metadata.title } : null;
			})
			.filter((item): item is { slug: string; title: string } => item !== null)
	}));
}

export type SearchMatchType = 'Docs' | 'CLI' | 'MCP Tool' | 'Changelog';

export interface SearchMatch {
	id: string;
	type: SearchMatchType;
	kind: 'doc' | 'changelog';
	slug: string;
	headingId: string | null;
	title: string;
	sub: string;
}

export function searchDocs(lang: Lang, query: string): SearchMatch[] {
	const q = query.trim().toLowerCase();
	const matches: SearchMatch[] = [];

	for (const slug of DOCS_ORDER) {
		const mod = resolveModule(lang, slug);
		if (!mod) continue;

		const { title, lead, headings = [], keywords = [] } = mod.metadata;
		const keywordsText = keywords.join(' ').toLowerCase();

		if (
			!q ||
			title.toLowerCase().includes(q) ||
			lead.toLowerCase().includes(q) ||
			keywordsText.includes(q) ||
			slug.includes(q)
		) {
			matches.push({
				id: `doc:${slug}`,
				type: 'Docs',
				kind: 'doc',
				slug,
				headingId: null,
				title,
				sub: lead
			});
		}

		if (q) {
			for (const h of headings) {
				if (h.text.toLowerCase().includes(q) || h.id.toLowerCase().includes(q)) {
					matches.push({
						id: `doc:${slug}#${h.id}`,
						type: 'Docs',
						kind: 'doc',
						slug,
						headingId: h.id,
						title: `${title} › ${h.text}`,
						sub: lead
					});
				}
			}
		}
	}

	for (const item of CLI_SEARCH_COMMANDS) {
		const desc = lang === 'id' ? item.descId : item.descEn;
		if (!q || item.cmd.toLowerCase().includes(q) || desc.toLowerCase().includes(q) || 'cli'.includes(q)) {
			matches.push({
				id: `cli:${item.cmd}`,
				type: 'CLI',
				kind: 'doc',
				slug: item.slug,
				headingId: null,
				title: item.cmd,
				sub: desc
			});
		}
	}

	for (const tool of MCP_TOOLS) {
		if (
			!q ||
			tool.name.toLowerCase().includes(q) ||
			tool.badge.toLowerCase().includes(q) ||
			'mcp tool'.includes(q)
		) {
			matches.push({
				id: `tool:${tool.name}`,
				type: 'MCP Tool',
				kind: 'doc',
				slug: 'mcp-tools',
				headingId: tool.name.replace(/_/g, '-'),
				title: tool.name,
				sub: tool.badge
			});
		}
	}

	for (const rel of CHANGELOG_RELEASES) {
		const summary = rel.summary[lang];
		const haystack =
			`changelog release rilis ${rel.version} ${rel.date} ${rel.summary.en} ${rel.summary.id}`.toLowerCase();
		if (!q || haystack.includes(q)) {
			matches.push({
				id: `changelog:${rel.id}`,
				type: 'Changelog',
				kind: 'changelog',
				slug: rel.id,
				headingId: rel.id,
				title: `${rel.version} — ${summary}`,
				sub: `${rel.date} · ${rel.tests} ${lang === 'id' ? 'tes' : 'tests'}`
			});
		}
	}

	return q ? matches.slice(0, 14) : matches.slice(0, 10);
}
