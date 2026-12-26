<script lang="ts">
	import { goto } from '$app/navigation';
	import { APP_VERSION } from '#lib/constants.ts';
	import { searchDocs, type SearchMatch } from '#lib/docs.ts';
	import { changelogHref, docHref } from '#lib/paths.ts';
	import { appState } from '#lib/state.svelte.ts';
	import { KBD_BADGE, MODAL_DIALOG } from '#lib/ui/styles.ts';

	let dialogEl: HTMLDialogElement | undefined = $state();
	let inputEl: HTMLInputElement | undefined = $state();
	let resultsEl: HTMLDivElement | undefined = $state();
	let query = $state('');
	let rawSelectedIndex = $state(0);

	let results = $derived(searchDocs(appState.lang, query));
	let selectedIndex = $derived(
		results.length === 0 ? 0 : Math.min(rawSelectedIndex, results.length - 1)
	);

	function onGlobalKeyDown(e: KeyboardEvent) {
		if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === 'k') {
			e.preventDefault();
			const nextOpen = !appState.searchOpen;
			if (nextOpen) {
				query = '';
				rawSelectedIndex = 0;
			}
			appState.searchOpen = nextOpen;
		}
	}

	$effect(() => {
		if (!dialogEl) return;
		if (appState.searchOpen) {
			if (!dialogEl.open) {
				dialogEl.showModal();
			}
			const timer = setTimeout(() => {
				inputEl?.focus();
			}, 20);
			return () => clearTimeout(timer);
		} else if (dialogEl.open) {
			dialogEl.close();
		}
	});

	function scrollSelectedIntoView(idx: number) {
		const target = resultsEl?.querySelector<HTMLElement>(`[data-search-idx="${idx}"]`);
		target?.scrollIntoView({ block: 'nearest' });
	}

	function handleInputKeydown(e: KeyboardEvent) {
		if (results.length === 0) return;
		if (e.key === 'ArrowDown') {
			e.preventDefault();
			rawSelectedIndex = (selectedIndex + 1) % results.length;
			scrollSelectedIntoView(rawSelectedIndex);
		} else if (e.key === 'ArrowUp') {
			e.preventDefault();
			rawSelectedIndex = (selectedIndex - 1 + results.length) % results.length;
			scrollSelectedIntoView(rawSelectedIndex);
		} else if (e.key === 'Home') {
			e.preventDefault();
			rawSelectedIndex = 0;
			scrollSelectedIntoView(0);
		} else if (e.key === 'End') {
			e.preventDefault();
			rawSelectedIndex = results.length - 1;
			scrollSelectedIntoView(rawSelectedIndex);
		} else if (e.key === 'Enter') {
			e.preventDefault();
			const match = results[selectedIndex];
			if (match) {
				void selectMatch(match);
			}
		}
	}

	function handleClose() {
		query = '';
		rawSelectedIndex = 0;
		appState.searchOpen = false;
	}

	function handleBackdropClick(e: MouseEvent) {
		if (e.target === dialogEl) {
			handleClose();
		}
	}

	async function selectMatch(match: SearchMatch) {
		handleClose();
		if (match.kind === 'changelog') {
			await goto(`${changelogHref()}#${match.headingId ?? APP_VERSION}`);
			return;
		}
		await goto(docHref(appState.lang, match.slug, match.headingId));
		if (match.headingId) {
			const target = document.getElementById(match.headingId);
			target?.scrollIntoView({ behavior: 'smooth' });
		}
	}
</script>

<svelte:window onkeydown={onGlobalKeyDown} />

<dialog
	bind:this={dialogEl}
	class={MODAL_DIALOG}
	aria-label={appState.t.searchBtn}
	onclose={handleClose}
	onclick={handleBackdropClick}
>
	<div
		class="flex items-center gap-2.5 border-b border-zinc-200 px-4 py-3 dark:border-zinc-800"
	>
		<svg
			width="17"
			height="17"
			viewBox="0 0 24 24"
			fill="none"
			stroke="currentColor"
			stroke-width="2"
			stroke-linecap="round"
			stroke-linejoin="round"
			class="shrink-0 text-indigo-600 dark:text-vaultra-soft"
			aria-hidden="true"
		>
			<circle cx="11" cy="11" r="7" />
			<path d="m20 20-3.5-3.5" />
		</svg>
		<input
			bind:this={inputEl}
			bind:value={query}
			type="text"
			class="min-w-0 flex-1 border-0 bg-transparent text-sm text-zinc-900 placeholder:text-zinc-400 focus:outline-none dark:text-zinc-100 dark:placeholder:text-zinc-500"
			placeholder={appState.t.searchPlaceholder}
			aria-label={appState.t.searchPlaceholder}
			aria-activedescendant={results.length > 0 ? `search-opt-${selectedIndex}` : undefined}
			oninput={() => (rawSelectedIndex = 0)}
			onkeydown={handleInputKeydown}
		/>
		<button
			type="button"
			class="cursor-pointer rounded border border-zinc-300 px-1.5 py-0.5 font-mono text-[10px] font-semibold text-zinc-500 transition-colors hover:text-zinc-900 dark:border-zinc-700 dark:text-zinc-400 dark:hover:text-zinc-100"
			aria-label="Close Search Modal"
			onclick={handleClose}
		>
			ESC
		</button>
	</div>

	<div
		bind:this={resultsEl}
		class="flex max-h-[380px] flex-col gap-1 overflow-y-auto p-2"
		role="listbox"
		aria-label="Search Results"
	>
		{#if results.length === 0}
			<div class="p-6 text-center text-xs text-zinc-500 dark:text-zinc-400">
				{appState.t.searchEmpty}
			</div>
		{:else}
			{#each results as match, idx (match.id)}
				<button
					id={`search-opt-${idx}`}
					data-search-idx={idx}
					type="button"
					class="flex w-full cursor-pointer items-center justify-between gap-3 rounded-xl border px-3 py-2.5 text-left transition-colors {idx ===
					selectedIndex
						? 'border-indigo-500/45 bg-indigo-500/10 dark:bg-indigo-500/12'
						: 'border-transparent bg-transparent hover:bg-zinc-100 dark:hover:bg-obsidian-elevated'}"
					role="option"
					aria-selected={idx === selectedIndex}
					onmouseenter={() => (rawSelectedIndex = idx)}
					onclick={() => selectMatch(match)}
				>
					<div class="min-w-0">
						<div class="truncate font-mono text-xs font-bold text-zinc-900 dark:text-zinc-100">
							{match.title}
						</div>
						<div class="truncate text-[11.5px] text-zinc-500 dark:text-zinc-400">
							{match.sub}
						</div>
					</div>
					<span
						class="shrink-0 rounded-full border border-indigo-500/30 bg-indigo-500/10 px-2 py-0.5 font-mono text-[10px] font-semibold text-indigo-700 dark:text-vaultra-soft"
					>
						{match.type}
					</span>
				</button>
			{/each}
		{/if}
	</div>

	<div
		class="flex flex-wrap items-center justify-between gap-2 border-t border-zinc-200 bg-zinc-50 px-4 py-2 text-[11px] text-zinc-500 dark:border-zinc-800 dark:bg-obsidian-canvas dark:text-zinc-400"
	>
		<div class="flex items-center gap-2">
			<span class="inline-flex items-center gap-1">
				<kbd class={KBD_BADGE}>&#8593;</kbd><kbd class={KBD_BADGE}>&#8595;</kbd>
				<span>Navigate</span>
			</span>
			<span class="inline-flex items-center gap-1">
				<kbd class={KBD_BADGE}>&#8629;</kbd>
				<span>Open</span>
			</span>
		</div>
		<span class="font-mono tabular-nums">
			{results.length} result{results.length === 1 ? '' : 's'}
		</span>
	</div>
</dialog>
