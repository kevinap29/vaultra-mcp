export type Lang = 'en' | 'id';
export type Theme = 'dark' | 'light';

export interface Translations {
	// Navigation & Chrome
	navHome: string;
	navDocs: string;
	navChangelog: string;
	navDemo: string;
	searchBtn: string;
	searchPlaceholder: string;
	searchEmpty: string;
	supportBtn: string;
	copyLabel: string;
	copiedToast: string;
	footerTagline: string;
	githubRepo: string;

	// Hero
	heroBadgeTests: string;
	heroTitlePre: string;
	heroTitleAccent: string;
	heroSub: string;
	ctaGetStarted: string;
	ctaLiveDemo: string;
	ctaChangelog: string;

	// Architecture Section
	archKicker: string;
	archTitle: string;
	archSub: string;

	// Quick Start Section
	qsKicker: string;
	qsTitle: string;
	qsReadDocs: string;

	// MCP Tools Section
	toolsKicker: string;
	toolsTitle: string;
	toolsSub: string;
	toolsCopyJson: string;
	toolsReqLabel: string;
	toolsResLabel: string;

	// Security Section
	secKicker: string;
	secTitle: string;

	// Support Banner & Modal
	supKicker: string;
	supTitle: string;
	supDesc: string;
	supGithubSponsors: string;
	supKofi: string;
	supTrakteer: string;
	supCustomTitle: string;
	supCustomPrefix: string;
	supDiscussions: string;
	supOr: string;
	supModalTitle: string;
	supModalDesc: string;
	supModalGithubSponsors: string;
	supModalKofi: string;
	supModalTrakteer: string;

	// Docs Shell
	docsMenuBtn: string;
	docsTocTitle: string;
	prevPage: string;
	nextPage: string;

	// Changelog
	changelogKicker: string;
	changelogTitlePre: string;
	changelogTitleAccent: string;
	changelogSub: string;
	changelogTestsPassing: string;
	changelogGithubReleases: string;
	changelogFilterAll: string;
	changelogCatAdded: string;
	changelogCatChanged: string;
	changelogCatFixed: string;
	changelogCatSecurity: string;
	changelogSearchPlaceholder: string;
	changelogReleasesTitle: string;
	changelogRoadmapTitle: string;
	changelogRoadmapBadge: string;
	changelogRoadmapDesc: string;
	changelogEmptyTitle: string;
	changelogEmptyDesc: string;
	changelogResetFilters: string;
	changelogBadgeLatest: string;
	changelogBadgeSecurity: string;
	changelogBadgePublic: string;
	changelogTestsLabel: string;
	changelogReleaseLink: string;
	changelogComparePrefix: string;
	changelogShaLink: string;
	changelogUpgradeTitle: string;
	changelogUpgradeCmdNote: string;
	changelogUpgradePlatformNote: string;
	changelogUpgradeShaNote: string;

	// Demo Page
	demoBadge: string;
	demoTitle: string;
	demoDesc: string;
	demoDesktop: string;
	demoTablet: string;
	demoFullscreen: string;
	demoFallbackNote: string;

	// SEO
	pageTitleHome: string;
	pageDescHome: string;
	pageTitleChangelog: string;
	pageDescChangelog: string;
	pageTitleDemo: string;
}

export const I18N: Record<Lang, Translations> = {
	en: {
		navHome: 'Home',
		navDocs: 'Docs',
		navChangelog: 'Changelog',
		navDemo: 'Live Demo',
		searchBtn: 'Search',
		searchPlaceholder: 'Search 10 docs pages, vaultra CLI commands, MCP tools, changelog...',
		searchEmpty: 'No matching docs, CLI commands, or tools.',
		supportBtn: 'Support',
		copyLabel: 'Copy',
		copiedToast: 'Copied to clipboard',
		footerTagline: 'Built on .NET 10, SQLite WAL, and Svelte 5. Apache-2.0 Open Source.',
		githubRepo: 'GitHub Repository',

		heroBadgeTests: '85/85 Tests Passing',
		heroTitlePre: 'Private, pluggable memory vault for ',
		heroTitleAccent: 'AI Agents',
		heroSub:
			'Self-hosted MCP memory server with hybrid SQLite FTS5 + Vector RRF search, optional Qdrant & Obsidian Markdown storage, built-in OAuth 2.1 + PKCE, and SecretGuard protection.',
		ctaGetStarted: 'Get Started',
		ctaLiveDemo: 'Interactive Demo',
		ctaChangelog: 'Changelog v1.0.2',

		archKicker: 'Pluggable Architecture',
		archTitle: 'One MCP contract, zero vendor lock-in',
		archSub:
			'Connect any AI client via local stdio or OAuth 2.1 Streamable HTTP, inspect every payload with SecretGuard, and store memories across SQLite, Qdrant, or Obsidian Markdown.',

		qsKicker: 'Quick Start',
		qsTitle: 'Up and running in 3 commands',
		qsReadDocs: 'Read full installation & self-update guide →',

		toolsKicker: 'MCP Tools',
		toolsTitle: '9 focused tools for agent memory',
		toolsSub:
			'Full memory & namespace lifecycle with MCP annotations, JSON Schema 2020-12 constraints, typed outputSchema + StructuredContent, SecretGuard scanning, and 4-layer delete guards.',
		toolsCopyJson: 'Copy JSON',
		toolsReqLabel: 'Request Payload',
		toolsResLabel: 'Response Payload',

		secKicker: 'Security-First Design',
		secTitle: 'Hardened for local & remote connectors',

		supKicker: 'Open Source · Apache-2.0',
		supTitle: 'Support Vaultra MCP Development',
		supDesc:
			'Vaultra MCP is 100% free and open source under Apache-2.0. Your sponsorship funds upgrading to a new dev laptop for building & testing open-source MCP projects (Vaultra, Haspra & future tools), binary code signing, and new provider plugins.',
		supGithubSponsors: 'GitHub Sponsors',
		supKofi: 'Support on Ko-fi',
		supTrakteer: 'Trakteer (Indonesia)',
		supCustomTitle: 'Need a custom IMemoryStore plugin or team deployment support?',
		supCustomPrefix: 'Reach out via',
		supDiscussions: 'GitHub Discussions',
		supOr: 'or',
		supModalTitle: 'Support Vaultra MCP',
		supModalDesc:
			'Vaultra MCP is 100% free and Apache-2.0 open source. Sponsorship directly supports a new dev laptop for building & testing open-source MCP projects (Vaultra, Haspra & future tools), binary code signing, and new provider plugins.',
		supModalGithubSponsors: 'GitHub Sponsors (Monthly / One-time)',
		supModalKofi: 'Support on Ko-fi (Global)',
		supModalTrakteer: 'Trakteer (Indonesia)',

		docsMenuBtn: 'Docs Menu',
		docsTocTitle: 'On This Page',
		prevPage: '← Previous',
		nextPage: 'Next →',

		changelogKicker: 'Keep a Changelog',
		changelogTitlePre: 'Release ',
		changelogTitleAccent: 'Changelog',
		changelogSub:
			'Semantic Versioning history for Vaultra MCP — modular .NET 10 memory vault, vaultra CLI & self-updater, OAuth 2.1, SecretGuard, and Operator Dashboard.',
		changelogTestsPassing: '85/85 Tests Passing',
		changelogGithubReleases: 'GitHub Releases',
		changelogFilterAll: 'All',
		changelogCatAdded: 'Added',
		changelogCatChanged: 'Changed',
		changelogCatFixed: 'Fixed',
		changelogCatSecurity: 'Security',
		changelogSearchPlaceholder: 'Filter changelog entries...',
		changelogReleasesTitle: 'Releases',
		changelogRoadmapTitle: 'Planned (v1.1 Roadmap)',
		changelogRoadmapBadge: 'Unreleased',
		changelogRoadmapDesc:
			'Upcoming pluggable providers built on VaultraMcp.Abstractions without breaking core contracts.',
		changelogEmptyTitle: 'No matching changelog entries',
		changelogEmptyDesc: 'Try clearing the search query or switching back to all categories.',
		changelogResetFilters: 'Reset Filters',
		changelogBadgeLatest: 'Latest',
		changelogBadgeSecurity: 'Security Hardened',
		changelogBadgePublic: 'Public Release',
		changelogTestsLabel: 'tests',
		changelogReleaseLink: 'GitHub Release',
		changelogComparePrefix: 'Compare',
		changelogShaLink: 'SHA256SUMS.txt',
		changelogUpgradeTitle: 'Upgrade / Self-Update CLI',
		changelogUpgradeCmdNote: 'Upgrade an existing installation in-place with SHA-256 verification:',
		changelogUpgradePlatformNote:
			'Supported binaries: win-x64, linux-x64, linux-arm64, and osx-arm64 (includes db/migrations/*.sql).',
		changelogUpgradeShaNote:
			'Every release archive is fail-closed verified against SHA256SUMS.txt before swapping binaries.' ,

		demoBadge: 'Operator Dashboard Preview',
		demoTitle: 'Vaultra MCP Operator Dashboard — Interactive Demo',
		demoDesc:
			'Explore the 5-tab Svelte 5 Operator Dashboard (Overview, Memory Explorer, Providers & Setup, Auth & Connectors, and live Audit Log) in mock mode right inside your browser.',
		demoDesktop: 'Desktop',
		demoTablet: 'Tablet',
		demoFullscreen: 'Open Fullscreen ↗',
		demoFallbackNote: 'Running static standalone preview (mock mode, zero backend required).',

		pageTitleHome: 'Vaultra MCP — Private Pluggable Memory Vault for AI Agents',
		pageDescHome:
			'Self-hosted .NET 10 MCP memory server with hybrid SQLite FTS5 + Vector RRF search, Qdrant & Obsidian Markdown storage, OAuth 2.1 + PKCE, SecretGuard, and Operator Dashboard.',
		pageTitleChangelog: 'Changelog — Vaultra MCP',
		pageDescChangelog:
			'Release history and security hardening notes for Vaultra MCP — modular .NET 10 memory vault, vaultra CLI, OAuth 2.1 + PKCE, and Operator Dashboard.',
		pageTitleDemo: 'Interactive Operator Dashboard Demo — Vaultra MCP'
	},
	id: {
		navHome: 'Beranda',
		navDocs: 'Dokumentasi',
		navChangelog: 'Changelog',
		navDemo: 'Demo Langsung',
		searchBtn: 'Cari',
		searchPlaceholder: 'Cari 10 halaman docs, perintah CLI vaultra, tool MCP, changelog...',
		searchEmpty: 'Tidak ada dokumentasi, perintah CLI, atau tool yang cocok.',
		supportBtn: 'Dukung',
		copyLabel: 'Salin',
		copiedToast: 'Disalin ke clipboard',
		footerTagline: 'Dibangun di atas .NET 10, SQLite WAL, dan Svelte 5. Open Source Apache-2.0.',
		githubRepo: 'Repositori GitHub',

		heroBadgeTests: '85/85 Tes Lolos',
		heroTitlePre: 'Brankas memori privat & pluggable untuk ',
		heroTitleAccent: 'Agen AI',
		heroSub:
			'Server memori MCP self-hosted dengan pencarian hybrid SQLite FTS5 + Vector RRF, dukungan Qdrant & Obsidian Markdown, OAuth 2.1 + PKCE bawaan, dan proteksi SecretGuard.',
		ctaGetStarted: 'Mulai Cepat',
		ctaLiveDemo: 'Demo Interaktif',
		ctaChangelog: 'Changelog v1.0.2',

		archKicker: 'Arsitektur Pluggable',
		archTitle: 'Satu kontrak MCP, bebas vendor lock-in',
		archSub:
			'Hubungkan klien AI via stdio lokal atau Streamable HTTP OAuth 2.1, pindai payload dengan SecretGuard, dan simpan memori di SQLite, Qdrant, atau Obsidian Markdown.',

		qsKicker: 'Mulai Cepat',
		qsTitle: 'Jalan dalam 3 perintah',
		qsReadDocs: 'Baca panduan instalasi & self-update lengkap →',

		toolsKicker: 'Tool MCP',
		toolsTitle: '9 tool fokus untuk memori agen',
		toolsSub:
			'Siklus hidup memori & namespace lengkap dengan anotasi MCP, batasan JSON Schema 2020-12, outputSchema + StructuredContent bertipe, pemindaian SecretGuard, dan guard hapus 4 lapis.',
		toolsCopyJson: 'Salin JSON',
		toolsReqLabel: 'Payload Permintaan',
		toolsResLabel: 'Payload Respons',

		secKicker: 'Desain Berbasis Keamanan',
		secTitle: 'Diperkuat untuk konektor lokal & jarak jauh',

		supKicker: 'Open Source · Apache-2.0',
		supTitle: 'Dukung Pengembangan Vaultra MCP',
		supDesc:
			'Vaultra MCP 100% gratis dan open source berlisensi Apache-2.0. Dukungan sponsor langsung mendanai upgrade laptop dev baru untuk membangun & menguji proyek MCP open-source (Vaultra, Haspra & tool berikutnya), code signing biner, serta plugin provider baru.',
		supGithubSponsors: 'GitHub Sponsors',
		supKofi: 'Dukung via Ko-fi',
		supTrakteer: 'Trakteer (Indonesia)',
		supCustomTitle: 'Butuh plugin IMemoryStore kustom atau dukungan deployment tim?',
		supCustomPrefix: 'Hubungi melalui',
		supDiscussions: 'GitHub Discussions',
		supOr: 'atau',
		supModalTitle: 'Dukung Vaultra MCP',
		supModalDesc:
			'Vaultra MCP 100% gratis dan open source Apache-2.0. Sponsor Anda langsung mendukung laptop dev baru untuk membangun & menguji proyek MCP open-source (Vaultra, Haspra & tool berikutnya), code signing biner, serta plugin provider baru.',
		supModalGithubSponsors: 'GitHub Sponsors (Bulanan / Sekali)',
		supModalKofi: 'Dukung via Ko-fi (Global)',
		supModalTrakteer: 'Trakteer (Indonesia)',

		docsMenuBtn: 'Menu Docs',
		docsTocTitle: 'Di Halaman Ini',
		prevPage: '← Sebelumnya',
		nextPage: 'Berikutnya →',

		changelogKicker: 'Keep a Changelog',
		changelogTitlePre: 'Riwayat ',
		changelogTitleAccent: 'Rilis',
		changelogSub:
			'Catatan rilis Semantic Versioning Vaultra MCP — brankas memori .NET 10 modular, CLI vaultra & self-updater, OAuth 2.1, SecretGuard, dan Dasbor Operator.',
		changelogTestsPassing: '85/85 Tes Lolos',
		changelogGithubReleases: 'Rilis GitHub',
		changelogFilterAll: 'Semua',
		changelogCatAdded: 'Ditambahkan',
		changelogCatChanged: 'Diubah',
		changelogCatFixed: 'Diperbaiki',
		changelogCatSecurity: 'Keamanan',
		changelogSearchPlaceholder: 'Filter catatan rilis...',
		changelogReleasesTitle: 'Rilis',
		changelogRoadmapTitle: 'Rencana (Roadmap v1.1)',
		changelogRoadmapBadge: 'Belum Dirilis',
		changelogRoadmapDesc:
			'Provider pluggable berikutnya di atas VaultraMcp.Abstractions tanpa memecah kontrak inti.',
		changelogEmptyTitle: 'Tidak ada catatan rilis yang cocok',
		changelogEmptyDesc: 'Coba bersihkan kata kunci pencarian atau kembali ke semua kategori.',
		changelogResetFilters: 'Reset Filter',
		changelogBadgeLatest: 'Terbaru',
		changelogBadgeSecurity: 'Diperkuat',
		changelogBadgePublic: 'Rilis Publik',
		changelogTestsLabel: 'tes',
		changelogReleaseLink: 'Rilis GitHub',
		changelogComparePrefix: 'Bandingkan',
		changelogShaLink: 'SHA256SUMS.txt',
		changelogUpgradeTitle: 'Upgrade / Self-Update CLI',
		changelogUpgradeCmdNote: 'Perbarui instalasi yang ada langsung dengan verifikasi SHA-256:',
		changelogUpgradePlatformNote:
			'Biner didukung: win-x64, linux-x64, linux-arm64, dan osx-arm64 (termasuk db/migrations/*.sql).',
		changelogUpgradeShaNote:
			'Setiap arsip rilis diverifikasi fail-closed terhadap SHA256SUMS.txt sebelum biner diganti.',

		demoBadge: 'Pratinjau Dasbor Operator',
		demoTitle: 'Dasbor Operator Vaultra MCP — Demo Interaktif',
		demoDesc:
			'Jelajahi 5 tab Dasbor Operator Svelte 5 (Overview, Memory Explorer, Providers & Setup, Auth & Connectors, dan Audit Log) dalam mode mock langsung di browser Anda.',
		demoDesktop: 'Desktop',
		demoTablet: 'Tablet',
		demoFullscreen: 'Buka Layar Penuh ↗',
		demoFallbackNote: 'Menjalankan pratinjau statis mandiri (mode mock, tanpa backend).',

		pageTitleHome: 'Vaultra MCP — Brankas Memori Privat & Pluggable untuk Agen AI',
		pageDescHome:
			'Server memori MCP .NET 10 self-hosted dengan pencarian hybrid SQLite FTS5 + Vector RRF, storage Qdrant & Obsidian Markdown, OAuth 2.1 + PKCE, SecretGuard, dan Dasbor Operator.',
		pageTitleChangelog: 'Changelog — Vaultra MCP',
		pageDescChangelog:
			'Riwayat rilis dan penguatan keamanan Vaultra MCP — brankas memori .NET 10 modular, CLI vaultra, OAuth 2.1 + PKCE, dan Dasbor Operator.',
		pageTitleDemo: 'Demo Interaktif Dasbor Operator — Vaultra MCP'
	}
};
