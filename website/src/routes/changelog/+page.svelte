<script lang="ts">
	import { tick } from 'svelte';
	import { browser } from '$app/env';
	import { page } from '$app/state';
	import {
		CHANGELOG_CATEGORY_STYLES,
		CHANGELOG_RELEASES,
		PLANNED_ROADMAP,
		countChangelogCategories,
		filterChangelogReleases,
		parseInlineCode,
		type ChangelogCategory,
		type ChangelogFilter
	} from '#lib/changelog.ts';
	import SeoHead from '#lib/components/SeoHead.svelte';
	import { APP_VERSION, EXTERNAL_LINKS } from '#lib/constants.ts';
	import { buildChangelogJsonLd } from '#lib/seo.ts';
	import { appState } from '#lib/state.svelte.ts';
	import {
		BTN_PRIMARY,
		BTN_SM,
		BTN_SM_PRIMARY,
		CONTAINER,
		HERO_GLOW,
		INLINE_CODE,
		PILL_AMBER,
		PILL_EMERALD,
		PILL_INDIGO,
		PILL_NEUTRAL,
		PILL_ROSE,
		pillToneClass
	} from '#lib/ui/styles.ts';

	const changelogJsonLd = buildChangelogJsonLd(CHANGELOG_RELEASES);
	const categoryCounts = countChangelogCategories(CHANGELOG_RELEASES);

	let selectedCategory = $state<ChangelogFilter>('all');
	let searchQuery = $state('');
	let observedVersionId = $state<string | null>(null);
	let searchInputEl = $state<HTMLInputElement | undefined>(undefined);
	let timelineEl = $state<HTMLDivElement | undefined>(undefined);

	let lang = $derived(appState.lang);
	let t = $derived(appState.t);

	let activeJump = $derived.by(() => {
		if (observedVersionId) return observedVersionId;
		const hash = page.url.hash.replace(/^#/, '');
		if (hash === 'unreleased' || CHANGELOG_RELEASES.some((rel) => rel.id === hash)) {
			return hash;
		}
		return CHANGELOG_RELEASES[0]?.id ?? APP_VERSION;
	});

	let filteredReleases = $derived(
		filterChangelogReleases(CHANGELOG_RELEASES, selectedCategory, searchQuery)
	);

	let filterDefs = $derived<Array<{ id: ChangelogFilter; label: string; dotClass: string | null }>>([
		{ id: 'all', label: t.changelogFilterAll, dotClass: null },
		{ id: 'added', label: t.changelogCatAdded, dotClass: 'bg-emerald-400' },
		{ id: 'changed', label: t.changelogCatChanged, dotClass: 'bg-indigo-400' },
		{ id: 'fixed', label: t.changelogCatFixed, dotClass: 'bg-amber-400' },
		{ id: 'security', label: t.changelogCatSecurity, dotClass: 'bg-rose-400' }
	]);

	$effect(() => {
		if (!browser || !timelineEl) return;
		void filteredReleases.length;

		const articles = Array.from(timelineEl.querySelectorAll<HTMLElement>('article[id]'));
		if (articles.length === 0 || typeof IntersectionObserver === 'undefined') return;

		const visible = new Set<string>();
		const observer = new IntersectionObserver(
			(entries) => {
				for (const entry of entries) {
					const id = (entry.target as HTMLElement).id;
					if (!id) continue;
					if (entry.isIntersecting) {
						visible.add(id);
					} else {
						visible.delete(id);
					}
				}
				if (visible.size > 0) {
					const topVisible = articles.find((a) => visible.has(a.id));
					if (topVisible) observedVersionId = topVisible.id;
				}
			},
			{
				rootMargin: '-120px 0px -65% 0px',
				threshold: [0, 0.25]
			}
		);

		for (const article of articles) {
			observer.observe(article);
		}
		return () => observer.disconnect();
	});

	function getCategoryLabel(category: ChangelogCategory): string {
		switch (category) {
			case 'added':
				return t.changelogCatAdded;
			case 'changed':
				return t.changelogCatChanged;
			case 'fixed':
				return t.changelogCatFixed;
			case 'security':
				return t.changelogCatSecurity;
		}
	}

	function clearSearch() {
		searchQuery = '';
		searchInputEl?.focus();
	}

	function resetFilters() {
		selectedCategory = 'all';
		searchQuery = '';
	}

	async function jumpToAnchor(id: string) {
		observedVersionId = id;
		if (id !== 'unreleased' && !filteredReleases.some((rel) => rel.id === id)) {
			selectedCategory = 'all';
			searchQuery = '';
			await tick();
		}
		if (browser) {
			document.getElementById(id)?.scrollIntoView({ behavior: 'smooth', block: 'start' });
		}
	}

	const META_LINK =
		'text-xs text-zinc-600 transition-colors hover:text-indigo-600 hover:underline dark:text-zinc-400 dark:hover:text-vaultra-soft';
</script>

{#snippet inlineTokens(raw: string)}
	{#each parseInlineCode(raw) as part, idx (idx)}
		{#if part.isCode}
			<code class={INLINE_CODE}>{part.text}</code>
		{:else}
			{part.text}
		{/if}
	{/each}
{/snippet}

<SeoHead
	title={t.pageTitleChangelog}
	description={t.pageDescChangelog}
	canonicalPath="/changelog/"
	{lang}
	type="website"
	jsonLd={changelogJsonLd}
/>

<!-- Hero Band -->
<section class="{HERO_GLOW} py-10">
	<div class={CONTAINER}>
		<div class="flex flex-wrap items-center gap-2.5">
			<span class="{PILL_INDIGO} font-mono">{APP_VERSION}</span>
			<span class="{PILL_EMERALD} font-mono tabular-nums">{t.changelogTestsPassing}</span>
			<span class="{PILL_NEUTRAL} font-mono">Apache-2.0</span>
		</div>

		<h1 class="mt-3 text-3xl font-extrabold tracking-tight text-zinc-950 sm:text-4xl dark:text-zinc-100">
			{t.changelogTitlePre}<span class="text-indigo-600 dark:text-vaultra-soft"
				>{t.changelogTitleAccent}</span
			>
		</h1>
		<p class="mt-2 max-w-2xl text-sm leading-relaxed text-zinc-600 dark:text-zinc-400">
			{t.changelogSub}
		</p>

		<div class="mt-5 flex flex-wrap items-center gap-3 text-xs font-semibold">
			<div
				class="inline-flex max-w-full items-center gap-2.5 rounded-lg border border-zinc-300 bg-white py-1.5 pr-1.5 pl-3 dark:border-zinc-700 dark:bg-obsidian-surface"
			>
				<code class="font-mono text-[12.5px] font-semibold text-indigo-700 dark:text-vaultra-soft">
					vaultra update
				</code>
				<button
					type="button"
					class={BTN_SM_PRIMARY}
					aria-label="Copy vaultra update command"
					onclick={() => appState.copyText('vaultra update')}
				>
					{t.copyLabel}
				</button>
			</div>

			<a
				href={`${EXTERNAL_LINKS.github}/releases/tag/${APP_VERSION}`}
				target="_blank"
				rel="noopener noreferrer"
				class="rounded-md border border-zinc-300 bg-white px-3 py-2 text-zinc-700 transition-colors hover:border-indigo-500 hover:text-indigo-600 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-200 dark:hover:border-vaultra-soft dark:hover:text-vaultra-soft"
			>
				GitHub Release {APP_VERSION} &#8599;
			</a>
			<a
				href={`${EXTERNAL_LINKS.github}/compare/${APP_VERSION}...HEAD`}
				target="_blank"
				rel="noopener noreferrer"
				class="rounded-md border border-zinc-300 bg-white px-3 py-2 text-zinc-700 transition-colors hover:border-indigo-500 hover:text-indigo-600 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-200 dark:hover:border-vaultra-soft dark:hover:text-vaultra-soft"
			>
				Compare {APP_VERSION}...HEAD &#8599;
			</a>
			<a
				href={`${EXTERNAL_LINKS.github}/releases/download/${APP_VERSION}/SHA256SUMS.txt`}
				target="_blank"
				rel="noopener noreferrer"
				class="rounded-md border border-zinc-300 bg-white px-3 py-2 font-mono text-zinc-700 transition-colors hover:border-indigo-500 hover:text-indigo-600 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-200 dark:hover:border-vaultra-soft dark:hover:text-vaultra-soft"
			>
				SHA256SUMS.txt &#8599;
			</a>
		</div>
	</div>
</section>

<!-- Sticky Filter Toolbar -->
<div
	class="sticky top-[60px] z-30 border-b border-zinc-200 bg-[#fafafa]/90 py-3 backdrop-blur-md dark:border-zinc-800 dark:bg-obsidian-canvas/85"
	role="region"
	aria-label="Changelog Filters"
>
	<div class="{CONTAINER} flex flex-col justify-between gap-3 sm:flex-row sm:items-center">
		<div class="flex flex-wrap items-center gap-1.5" role="group" aria-label="Changelog Category Filter">
			{#each filterDefs as def (def.id)}
				<button
					type="button"
					aria-pressed={selectedCategory === def.id}
					class="inline-flex cursor-pointer items-center gap-1.5 rounded-full border px-3 py-1 text-xs font-semibold transition-colors {selectedCategory ===
					def.id
						? 'border-indigo-500 bg-indigo-600 text-white'
						: 'border-zinc-300 bg-white text-zinc-700 hover:border-zinc-400 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-300 dark:hover:border-zinc-500'}"
					onclick={() => (selectedCategory = def.id)}
				>
					{#if def.dotClass}
						<span
							class="h-[7px] w-[7px] shrink-0 rounded-full {selectedCategory === def.id
								? 'bg-white'
								: def.dotClass}"
							aria-hidden="true"
						></span>
					{/if}
					<span>{def.label}</span>
					<span class="font-mono text-[10.5px] opacity-85">{categoryCounts[def.id]}</span>
				</button>
			{/each}
		</div>

		<div class="relative w-full sm:w-72">
			<input
				bind:this={searchInputEl}
				bind:value={searchQuery}
				type="search"
				placeholder={t.changelogSearchPlaceholder}
				aria-label={t.changelogSearchPlaceholder}
				class="w-full rounded-lg border border-zinc-300 bg-white py-2 pr-8 pl-9 text-sm text-zinc-900 placeholder:text-zinc-400 focus:border-indigo-500 focus:outline-none dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-100 dark:placeholder:text-zinc-500"
			/>
			<svg
				class="pointer-events-none absolute top-2.5 left-3 text-zinc-400"
				width="15"
				height="15"
				viewBox="0 0 24 24"
				fill="none"
				stroke="currentColor"
				stroke-width="2"
				aria-hidden="true"
			>
				<circle cx="11" cy="11" r="7" />
				<path d="m20 20-3.5-3.5" />
			</svg>
			{#if searchQuery.length > 0}
				<button
					type="button"
					class="absolute top-2 right-2 inline-flex h-5 w-5 cursor-pointer items-center justify-center rounded bg-zinc-100 text-zinc-500 hover:text-zinc-900 dark:bg-obsidian-elevated dark:text-zinc-400 dark:hover:text-zinc-100"
					aria-label="Clear search"
					onclick={clearSearch}
				>
					<svg width="11" height="11" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2.5" aria-hidden="true">
						<path d="M18 6 6 18M6 6l12 12" />
					</svg>
				</button>
			{/if}
		</div>
	</div>
</div>

<!-- Main Timeline + Jump Sidebar -->
<section class="py-8 pb-16">
	<div class={CONTAINER}>
		<div class="grid grid-cols-1 items-start gap-8 lg:grid-cols-[minmax(0,1fr)_220px] [&>*]:min-w-0">
			<div bind:this={timelineEl} class="space-y-8" aria-live="polite">
				{#if filteredReleases.length === 0}
					<div
						class="flex flex-col items-center gap-3 rounded-2xl border border-dashed border-zinc-300 bg-white p-10 text-center dark:border-zinc-700 dark:bg-obsidian-surface"
					>
						<span class="{PILL_AMBER} font-mono">0 MATCHES</span>
						<h2 class="text-base font-bold text-zinc-950 dark:text-zinc-100">
							{t.changelogEmptyTitle}
						</h2>
						<p class="max-w-md text-xs text-zinc-600 dark:text-zinc-400">
							{t.changelogEmptyDesc}
						</p>
						<button type="button" class="{BTN_PRIMARY} mt-1 text-xs" onclick={resetFilters}>
							{t.changelogResetFilters}
						</button>
					</div>
				{:else}
					{#each filteredReleases as rel (rel.id)}
						<article
							id={rel.id}
							class="scroll-mt-[132px] rounded-2xl border border-zinc-200 bg-white p-5 sm:p-6 dark:border-zinc-800 dark:bg-obsidian-surface"
						>
							<div
								class="flex flex-wrap items-start justify-between gap-3 border-b border-zinc-200 pb-4 dark:border-zinc-800"
							>
								<div class="space-y-2">
									<div class="flex flex-wrap items-center gap-2">
										<h2 class="font-mono text-2xl font-extrabold text-zinc-950 dark:text-zinc-100">
											{rel.version}
										</h2>
										{#each rel.badges as badge (badge)}
											{#if badge === 'latest'}
												<span class={PILL_INDIGO}>{t.changelogBadgeLatest}</span>
											{:else if badge === 'security'}
												<span class={PILL_ROSE}>{t.changelogBadgeSecurity}</span>
											{:else if badge === 'public'}
												<span class={PILL_EMERALD}>{t.changelogBadgePublic}</span>
											{/if}
										{/each}
										<span class="{PILL_NEUTRAL} font-mono tabular-nums">
											{rel.tests} {t.changelogTestsLabel}
										</span>
									</div>
									<p class="text-sm font-semibold text-zinc-800 dark:text-zinc-200">
										{@render inlineTokens(rel.summary[lang])}
									</p>
								</div>

								<div class="flex flex-col items-start gap-1.5 sm:items-end">
									<time class="font-mono text-xs text-zinc-500" datetime={rel.date}>
										{rel.date}
									</time>
									<div class="flex flex-wrap gap-x-3 gap-y-1">
										<a
											href={rel.releaseUrl}
											target="_blank"
											rel="noopener noreferrer"
											class={META_LINK}
										>
											{t.changelogReleaseLink} &#8599;
										</a>
										{#if rel.compareUrl && rel.compareLabel}
											<a
												href={rel.compareUrl}
												target="_blank"
												rel="noopener noreferrer"
												class={META_LINK}
											>
												{t.changelogComparePrefix} {rel.compareLabel} &#8599;
											</a>
										{/if}
										<a
											href={rel.shaUrl}
											target="_blank"
											rel="noopener noreferrer"
											class="{META_LINK} font-mono"
										>
											{t.changelogShaLink}
										</a>
									</div>
								</div>
							</div>

							<div class="mt-5 space-y-6">
								{#each rel.groups as grp (grp.category)}
									<section>
										<div class="mb-3 flex items-center gap-2">
											<span class={pillToneClass(CHANGELOG_CATEGORY_STYLES[grp.category].pillClass)}>
												{getCategoryLabel(grp.category)}
											</span>
											<span class="font-mono text-[11px] text-zinc-500">
												{grp.items.length}
											</span>
										</div>

										<ul class="space-y-2.5">
											{#each grp.items as item (item.lead.en)}
												<li
													class="relative rounded-xl border border-zinc-200 bg-zinc-50 py-3 pr-3.5 pl-4 text-[13.5px] leading-relaxed break-words text-zinc-600 before:absolute before:top-[18px] before:left-2 before:h-1.5 before:w-1.5 before:rounded-full before:bg-indigo-500 before:content-[''] dark:border-zinc-800 dark:bg-obsidian-elevated/60 dark:text-zinc-300"
												>
													<strong class="font-semibold text-zinc-950 dark:text-zinc-100">
														{@render inlineTokens(item.lead[lang])}
													</strong>
													{' '}
													{@render inlineTokens(item.text[lang])}

													{#if item.subItems && item.subItems.length > 0}
														<ul
															class="mt-2.5 space-y-1.5 border-l-2 border-zinc-300 pl-3 dark:border-zinc-700"
														>
															{#each item.subItems as sub (sub.en)}
																<li class="text-[13px] break-words text-zinc-600 dark:text-zinc-400">
																	{@render inlineTokens(sub[lang])}
																</li>
															{/each}
														</ul>
													{/if}
												</li>
											{/each}
										</ul>
									</section>
								{/each}
							</div>

							{#if rel.hasUpgradeBlock}
								<details
									class="group mt-6 overflow-hidden rounded-xl border border-zinc-200 bg-zinc-50 dark:border-zinc-800 dark:bg-obsidian-code"
								>
									<summary
										class="flex cursor-pointer list-none flex-wrap items-center justify-between gap-2 bg-zinc-100 px-4 py-2.5 text-xs font-semibold text-zinc-900 select-none group-open:border-b group-open:border-zinc-200 [&::-webkit-details-marker]:hidden dark:bg-obsidian-elevated dark:text-zinc-100 dark:group-open:border-zinc-800"
									>
										<span>{t.changelogUpgradeTitle} ({rel.version})</span>
										<span class="{PILL_INDIGO} font-mono">CLI + SHA-256</span>
									</summary>
									<div class="space-y-2.5 p-4 text-xs text-zinc-600 dark:text-zinc-400">
										<div>{t.changelogUpgradeCmdNote}</div>
										<div
											class="flex items-center justify-between gap-2 rounded-lg border border-zinc-200 bg-white px-3 py-2 font-mono text-indigo-700 dark:border-zinc-800 dark:bg-obsidian-surface dark:text-vaultra-soft"
										>
											<code class="min-w-0 overflow-x-auto">vaultra update</code>
											<button
												type="button"
												class="{BTN_SM} shrink-0"
												aria-label="Copy vaultra update command"
												onclick={() => appState.copyText('vaultra update')}
											>
												{t.copyLabel}
											</button>
										</div>
										<div>{t.changelogUpgradePlatformNote}</div>
										<div>{t.changelogUpgradeShaNote}</div>
									</div>
								</details>
							{/if}
						</article>
					{/each}
				{/if}

				<!-- Planned v1.1 Roadmap Callout -->
				<article
					id="unreleased"
					class="scroll-mt-[132px] rounded-2xl border border-indigo-500/30 bg-indigo-500/6 p-5 sm:p-6 dark:bg-indigo-500/10"
				>
					<div class="flex flex-wrap items-center justify-between gap-2">
						<div class="flex flex-wrap items-center gap-2">
							<h2 class="text-lg font-bold text-zinc-950 dark:text-zinc-100">
								{t.changelogRoadmapTitle}
							</h2>
							<span class="{PILL_AMBER} font-mono">{t.changelogRoadmapBadge}</span>
						</div>
						<a
							href={`${EXTERNAL_LINKS.github}/compare/${APP_VERSION}...HEAD`}
							target="_blank"
							rel="noopener noreferrer"
							class="{META_LINK} font-mono"
						>
							{APP_VERSION}...HEAD &#8599;
						</a>
					</div>
					<p class="mt-1.5 text-xs text-zinc-600 dark:text-zinc-400">
						{t.changelogRoadmapDesc}
					</p>
					<div class="mt-4 grid grid-cols-1 gap-3 sm:grid-cols-2">
						{#each PLANNED_ROADMAP as item (item.id)}
							<div
								class="rounded-xl border border-zinc-200 bg-white p-3.5 dark:border-zinc-800 dark:bg-obsidian-surface"
							>
								<div class="text-xs font-bold text-zinc-950 dark:text-zinc-100">
									{@render inlineTokens(item.title[lang])}
								</div>
								<p class="mt-1 text-xs leading-relaxed text-zinc-600 dark:text-zinc-400">
									{@render inlineTokens(item.desc[lang])}
								</p>
							</div>
						{/each}
					</div>
				</article>
			</div>

			<!-- Right Jump Sidebar -->
			<aside class="hidden lg:block" aria-label={t.changelogReleasesTitle}>
				<div
					class="sticky top-[132px] rounded-xl border border-zinc-200 bg-white p-4 dark:border-zinc-800 dark:bg-obsidian-surface"
				>
					<div
						class="mb-3 font-mono text-[11px] font-semibold tracking-wider text-zinc-500 uppercase"
					>
						{t.changelogReleasesTitle}
					</div>
					<ul class="space-y-2 text-xs">
						{#each CHANGELOG_RELEASES as rel (rel.id)}
							<li>
								<button
									type="button"
									aria-current={activeJump === rel.id ? 'location' : undefined}
									class="flex w-full cursor-pointer items-center justify-between gap-2 text-left font-mono transition-colors {activeJump ===
									rel.id
										? 'font-semibold text-indigo-600 dark:text-vaultra-soft'
										: 'text-zinc-600 hover:text-indigo-600 dark:text-zinc-400 dark:hover:text-vaultra-soft'}"
									onclick={() => jumpToAnchor(rel.id)}
								>
									<span>{rel.version}</span>
									<span class="text-[10.5px] opacity-70">{rel.date}</span>
								</button>
							</li>
						{/each}
						<li>
							<button
								type="button"
								aria-current={activeJump === 'unreleased' ? 'location' : undefined}
								class="flex w-full cursor-pointer items-center justify-between gap-2 text-left font-mono transition-colors {activeJump ===
								'unreleased'
									? 'font-semibold text-amber-700 dark:text-vaultra-amber'
									: 'text-zinc-600 hover:text-indigo-600 dark:text-zinc-400 dark:hover:text-vaultra-soft'}"
								onclick={() => jumpToAnchor('unreleased')}
							>
								<span>v1.1 Roadmap</span>
								<span class="text-[10.5px] opacity-70">next</span>
							</button>
						</li>
					</ul>
				</div>
			</aside>
		</div>
	</div>
</section>
