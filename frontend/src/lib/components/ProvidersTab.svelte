<script lang="ts">
	import { APP_VERSION, CLIENT_SNIPPET_TABS } from '#lib/constants.ts';
	import {
		badgeClasses,
		dedupeStrings,
		embeddingProviderLabel,
		embeddingProviderTone,
		formatRelativeTime,
		formatSemVerTag,
		formatUtcTimestamp,
		storageProviderLabel,
		storageProviderTone
	} from '#lib/format.ts';
	import type {
		ClientSnippetsDto,
		ClientSnippetTab,
		MirrorSyncSummaryDto,
		ProvidersSummaryDto
	} from '#lib/types.ts';

	interface Props {
		providers: ProvidersSummaryDto | null;
		snippets: ClientSnippetsDto | null;
		appVersion?: string;
		loading: boolean;
		error: string | null;
		syncingMirror: boolean;
		lastMirrorSyncSummary: MirrorSyncSummaryDto | null;
		togglingRemoteDelete: boolean;
		onSyncMirror: () => Promise<void>;
		onToggleRemoteDelete: (enabled: boolean) => Promise<void>;
		onCopy: (text: string, label: string) => void;
		onRetry: () => void;
	}

	let {
		providers,
		snippets,
		appVersion = APP_VERSION,
		loading,
		error,
		syncingMirror,
		lastMirrorSyncSummary,
		togglingRemoteDelete,
		onSyncMirror,
		onToggleRemoteDelete,
		onCopy,
		onRetry
	}: Props = $props();

	let activeClientTab = $state<ClientSnippetTab>('claudeDesktopStdio');

	const serverVersionTag = $derived(
		formatSemVerTag(providers?.appVersion ?? appVersion, APP_VERSION)
	);

	const capabilityRows = $derived.by(() => {
		const c = providers?.storage.capabilities;
		if (!c) return [];
		return [
			{ label: 'Vector Search', on: c.supportsVectorSearch },
			{ label: 'Full-Text (FTS)', on: c.supportsFullTextSearch },
			{ label: 'Hybrid RRF', on: c.supportsHybridSearch },
			{ label: 'Multi-Namespace', on: c.supportsMultipleNamespaces },
			{ label: 'Markdown SoT', on: c.supportsMarkdownSource },
			{ label: '[[Wikilinks]]', on: c.supportsLinks },
			{ label: 'UUIDv5 IDs', on: c.requiresUuidIds },
			{ label: 'Legacy Flat Compat', on: c.legacyQdrantFlatCompatible }
		];
	});

	const allowedCategories = $derived(dedupeStrings(providers?.allowedCategories));
	const acceptedPatPrefixes = $derived(dedupeStrings(providers?.acceptedPatPrefixes));

	const activeSnippetText = $derived.by(() => {
		if (!snippets) return '// Waiting for /admin/api/setup/snippets...';
		return snippets[activeClientTab] || '// Snippet unavailable';
	});

	const mirrorBadge = $derived.by(() => {
		if (!providers) return { label: 'Unknown', tone: 'zinc' as const };
		if (syncingMirror) return { label: 'Syncing...', tone: 'amber' as const };
		if (!providers.mirror.enabled) return { label: 'Disabled', tone: 'zinc' as const };
		if (providers.mirror.lastError) return { label: 'Error', tone: 'rose' as const };
		return { label: 'Synced', tone: 'violet' as const };
	});
</script>

<div class="space-y-4">
	{#if error && !providers}
		<div class="p-6 rounded-2xl bg-rose-500/10 border border-rose-500/30 flex items-center justify-between gap-4">
			<p class="text-xs font-mono text-rose-700 dark:text-rose-400">{error}</p>
			<button
				type="button"
				onclick={onRetry}
				class="px-3 py-1.5 rounded-lg text-xs font-medium bg-rose-600 hover:bg-rose-500 text-white"
			>
				Retry
			</button>
		</div>
	{:else if loading && !providers}
		<div class="grid grid-cols-1 lg:grid-cols-3 gap-3">
			{#each [1, 2, 3] as idx (idx)}
				<div
					class="h-72 rounded-2xl bg-zinc-200/70 dark:bg-[#18181b] border border-zinc-200 dark:border-[#27272a] animate-pulse"
				></div>
			{/each}
		</div>
	{:else if providers}
		<!-- ACTIVE STACK / RUNTIME HEADER -->
		<section
			aria-label="Active Runtime Summary"
			class="px-4 py-3 rounded-2xl bg-white dark:bg-[#18181b] border border-zinc-200 dark:border-[#27272a] flex flex-wrap items-center justify-between gap-2"
		>
			<div class="flex flex-wrap items-center gap-2 min-w-0">
				<h2 class="text-xs font-semibold tracking-tight text-zinc-900 dark:text-zinc-100">
					Active Stack &amp; Runtime
				</h2>
				<span class="text-[11px] font-mono text-zinc-500 dark:text-zinc-400 truncate">
					· {storageProviderLabel(providers.storage.providerId)} + {embeddingProviderLabel(
						providers.embedding.providerId
					)}
				</span>
			</div>
			<div class="flex flex-wrap items-center gap-1.5">
				<span class={badgeClasses('indigo')}>Server Version: {serverVersionTag}</span>
			</div>
		</section>

		<!-- TOP 3 CARDS: STORAGE BACKEND | EMBEDDING ENGINE | OBSIDIAN MIRROR & GUARDRAIL -->
		<div class="grid grid-cols-1 lg:grid-cols-3 gap-3">
			<!-- Card 1: Storage Backend -->
			<section
				class="p-4 rounded-2xl bg-white dark:bg-[#18181b] border border-zinc-200 dark:border-[#27272a] space-y-3 flex flex-col justify-between"
			>
				<div class="space-y-3">
					<div class="flex items-center justify-between gap-2">
						<h2 class="text-xs font-semibold text-zinc-900 dark:text-zinc-100">
							1. Storage Backend
						</h2>
						<span class={badgeClasses(storageProviderTone(providers.storage.providerId))}>
							{storageProviderLabel(providers.storage.providerId)}
						</span>
					</div>

					<div
						class="p-3 rounded-xl bg-zinc-50 dark:bg-[#09090b] border border-zinc-200 dark:border-[#27272a] space-y-1.5 text-xs"
					>
						<div class="flex items-center justify-between gap-2">
							<span class="font-semibold text-zinc-900 dark:text-zinc-100 truncate">
								{providers.storage.displayName}
							</span>
							<span class={badgeClasses(providers.storage.healthy ? 'emerald' : 'rose')}>
								{providers.storage.healthy ? 'Healthy' : 'Degraded'}
							</span>
						</div>
						<p class="text-[11px] font-mono text-zinc-500 dark:text-zinc-400 break-words">
							{providers.storage.message}
						</p>
						{#if providers.storage.detail}
							<p class="text-[10px] font-mono text-zinc-400 dark:text-zinc-500 break-words">
								{providers.storage.detail}
							</p>
						{/if}
						<div
							class="pt-1.5 mt-1 border-t border-zinc-200 dark:border-[#27272a] flex flex-wrap items-center justify-between gap-1 text-[11px] font-mono"
						>
							<span class="text-zinc-500">
								Default NS: <strong class="text-zinc-800 dark:text-zinc-200">{providers.storage.defaultNamespace}</strong>
							</span>
							{#if providers.storage.profile}
								<span
									class={badgeClasses(
										providers.storage.profile === 'legacy-qdrant-flat' ? 'rose' : 'indigo'
									)}
								>
									{providers.storage.profile}
								</span>
							{/if}
						</div>
					</div>

					<!-- Capabilities Grid -->
					<div class="space-y-1.5">
						<p class="text-[10px] font-mono uppercase tracking-wider text-zinc-400 dark:text-zinc-500">
							Storage Capabilities
						</p>
						<div class="grid grid-cols-2 gap-1.5">
							{#each capabilityRows as cap (cap.label)}
								<div
									class="px-2 py-1.5 rounded-lg border text-[11px] font-mono flex items-center justify-between gap-1 {cap.on
										? 'bg-indigo-500/10 border-indigo-500/25 text-indigo-700 dark:text-indigo-300'
										: 'bg-zinc-50 dark:bg-[#09090b] border-zinc-200 dark:border-[#27272a] text-zinc-400 dark:text-zinc-500'}"
								>
									<span class="truncate">{cap.label}</span>
									<span class="shrink-0 font-semibold">{cap.on ? 'ON' : 'OFF'}</span>
								</div>
							{/each}
						</div>
					</div>
				</div>

				<!-- Allowed Categories -->
				<div class="pt-2 border-t border-zinc-200 dark:border-[#27272a] space-y-1.5">
					<div class="flex items-center justify-between">
						<span class="text-[10px] font-mono uppercase tracking-wider text-zinc-400 dark:text-zinc-500">
							Allowed Categories
						</span>
						<span class={badgeClasses(providers.strictCategories ? 'amber' : 'zinc')}>
							{providers.strictCategories ? 'Strict' : 'Flexible'}
						</span>
					</div>
					<div class="flex flex-wrap gap-1">
						{#each allowedCategories as cat, idx (`${cat}:${idx}`)}
							<span
								class="px-1.5 py-0.5 rounded text-[10px] font-mono bg-zinc-100 dark:bg-[#27272a] text-zinc-700 dark:text-zinc-300"
							>
								{cat}
							</span>
						{/each}
					</div>
				</div>
			</section>

			<!-- Card 2: Embedding Engine + Presets Table -->
			<section
				class="p-4 rounded-2xl bg-white dark:bg-[#18181b] border border-zinc-200 dark:border-[#27272a] space-y-3 flex flex-col justify-between"
			>
				<div class="space-y-3">
					<div class="flex items-center justify-between gap-2">
						<h2 class="text-xs font-semibold text-zinc-900 dark:text-zinc-100">
							2. Embedding Engine
						</h2>
						<span class={badgeClasses(embeddingProviderTone(providers.embedding.providerId))}>
							{embeddingProviderLabel(providers.embedding.providerId)}
						</span>
					</div>

					<div
						class="p-3 rounded-xl bg-zinc-50 dark:bg-[#09090b] border border-zinc-200 dark:border-[#27272a] space-y-1.5 text-xs"
					>
						<div class="flex items-center justify-between gap-2">
							<span class="font-semibold font-mono text-zinc-900 dark:text-zinc-100 truncate">
								{providers.embedding.modelName}
							</span>
							<span class={badgeClasses(providers.embedding.isReady ? 'emerald' : 'rose')}>
								{providers.embedding.dimensions > 0 ? `${providers.embedding.dimensions}d` : '0d FTS'}
							</span>
						</div>
						<p class="text-[11px] font-mono text-zinc-500 dark:text-zinc-400">
							Mode: {providers.embedding.mode || 'default'} · Status: {providers.embedding.isReady
								? 'Ready'
								: 'Unavailable'}
						</p>
						{#if providers.embedding.detail}
							<p class="text-[10px] font-mono text-zinc-400 dark:text-zinc-500 break-words">
								{providers.embedding.detail}
							</p>
						{/if}
						{#if providers.embedding.errorMessage}
							<p class="text-[11px] font-mono text-rose-600 dark:text-rose-400 break-words">
								{providers.embedding.errorMessage}
							</p>
						{/if}
					</div>

					<!-- Embedding Presets Reference Table -->
					<div class="space-y-1.5">
						<p class="text-[10px] font-mono uppercase tracking-wider text-zinc-400 dark:text-zinc-500">
							Supported Embedding Presets
						</p>
						{#if providers.embeddingPresets.length === 0}
							<p class="text-xs text-zinc-500 dark:text-zinc-400">No presets reported.</p>
						{:else}
							<div class="space-y-1.5 max-h-56 overflow-y-auto pr-0.5">
								{#each providers.embeddingPresets as preset (preset.id)}
									<div
										class="px-2.5 py-2 rounded-xl border text-left {preset.providerId.toLowerCase() ===
											providers.embedding.providerId.toLowerCase() &&
										providers.embedding.modelName
											.toLowerCase()
											.includes(preset.modelName.toLowerCase())
											? 'bg-indigo-500/10 border-indigo-500/40'
											: 'bg-zinc-50 dark:bg-[#09090b] border-zinc-200 dark:border-[#27272a]'}"
									>
										<div class="flex items-center justify-between gap-2">
											<span
												class="text-xs font-mono font-medium text-zinc-900 dark:text-zinc-100 truncate"
											>
												{preset.id}
											</span>
											<span class={badgeClasses(embeddingProviderTone(preset.providerId))}>
												{preset.dimensions > 0 ? `${preset.dimensions}d` : '0d'}
											</span>
										</div>
										<p class="text-[10px] font-mono text-zinc-500 dark:text-zinc-400 truncate mt-0.5">
											{preset.providerId} · {preset.modelName}
										</p>
										<p class="text-[10px] text-zinc-500 dark:text-zinc-400 mt-0.5">
											{preset.description}
										</p>
									</div>
								{/each}
							</div>
						{/if}
					</div>
				</div>
			</section>

			<!-- Card 3: Obsidian One-Way Mirror + AllowRemoteDelete Guardrail -->
			<section
				class="p-4 rounded-2xl bg-white dark:bg-[#18181b] border border-zinc-200 dark:border-[#27272a] flex flex-col justify-between gap-3"
			>
				<div class="space-y-3">
					<div class="flex items-center justify-between gap-2">
						<h2 class="text-xs font-semibold text-zinc-900 dark:text-zinc-100">
							3. Obsidian One-Way Mirror
						</h2>
						<span class={badgeClasses(mirrorBadge.tone)}>{mirrorBadge.label}</span>
					</div>

					<div
						class="p-3 rounded-xl bg-zinc-50 dark:bg-[#09090b] border border-zinc-200 dark:border-[#27272a] space-y-1.5 text-xs"
					>
						<div class="flex items-center justify-between gap-2">
							<span class="text-zinc-500 dark:text-zinc-400 shrink-0">Target Path</span>
							<span
								class="font-mono text-[11px] text-zinc-800 dark:text-zinc-200 truncate max-w-[190px]"
								title={providers.mirror.targetPath ?? 'Not configured'}
							>
								{providers.mirror.targetPath ?? 'Not configured'}
							</span>
						</div>
						<div class="flex items-center justify-between gap-2">
							<span class="text-zinc-500 dark:text-zinc-400">Format Preset</span>
							<span class="font-mono text-zinc-700 dark:text-zinc-300">
								{providers.mirror.preset ?? 'obsidian'}
							</span>
						</div>
						<div class="flex items-center justify-between gap-2">
							<span class="text-zinc-500 dark:text-zinc-400">Mirrored Notes</span>
							<span
								class="font-mono text-violet-600 dark:text-violet-300 font-semibold tabular-nums"
							>
								{providers.mirror.syncedCount.toLocaleString()} .md files
							</span>
						</div>
						<div class="flex items-center justify-between gap-2">
							<span class="text-zinc-500 dark:text-zinc-400">Last Mirror Sweep</span>
							<span
								class="font-mono text-zinc-700 dark:text-zinc-300"
								title={formatUtcTimestamp(providers.mirror.lastSyncUtc)}
							>
								{formatRelativeTime(providers.mirror.lastSyncUtc)}
							</span>
						</div>
					</div>

					{#if providers.mirror.lastError}
						<div
							role="alert"
							class="p-2.5 rounded-xl bg-rose-500/10 border border-rose-500/30 text-[11px] font-mono text-rose-700 dark:text-rose-300 break-words"
						>
							{providers.mirror.lastError}
						</div>
					{/if}

					{#if lastMirrorSyncSummary}
						<div
							class="p-2.5 rounded-xl bg-emerald-500/10 border border-emerald-500/30 text-[11px] font-mono text-emerald-700 dark:text-emerald-300 tabular-nums"
						>
							Synced {lastMirrorSyncSummary.syncedCount} · Deleted {lastMirrorSyncSummary.deletedCount}
							· Skipped {lastMirrorSyncSummary.skippedCount} ({lastMirrorSyncSummary.durationMs}ms)
						</div>
					{/if}

					<button
						type="button"
						disabled={!providers.mirror.enabled || syncingMirror}
						onclick={onSyncMirror}
						class="w-full inline-flex items-center justify-center gap-2 px-3 py-2 rounded-xl text-xs font-semibold bg-violet-600 hover:bg-violet-500 text-white disabled:opacity-45 disabled:cursor-not-allowed transition-colors focus:outline-none focus:ring-2 focus:ring-violet-400"
					>
						<svg
							class="w-3.5 h-3.5 {syncingMirror ? 'animate-spin-once' : ''}"
							viewBox="0 0 24 24"
							fill="none"
							stroke="currentColor"
							stroke-width="2"
							aria-hidden="true"
						>
							<path d="M21 12a9 9 0 1 1-9-9c2.52 0 4.93 1 6.74 2.74L21 8" />
							<path d="M21 3v5h-5" />
						</svg>
						<span>
							{!providers.mirror.enabled
								? 'Mirror Disabled in Config'
								: syncingMirror
									? 'Syncing Markdown Vault...'
									: 'Sync Now'}
						</span>
					</button>
				</div>

				<!-- Guardrails & Accepted PAT Prefixes -->
				<div class="space-y-2.5">
					<div class="p-3 rounded-xl border border-amber-500/35 bg-amber-500/10 space-y-2">
						<div class="flex items-center justify-between gap-2">
							<div>
								<p class="text-xs font-semibold text-amber-900 dark:text-amber-200">
									AllowRemoteDelete Guardrail
								</p>
								<p class="text-[10px] text-amber-800/80 dark:text-amber-300/80">
									Default OFF · Controls remote MCP <code class="font-mono">memory_forget</code> &amp;
									<code class="font-mono">memory_forget_batch</code>
								</p>
							</div>
							<button
								type="button"
								role="switch"
								aria-checked={providers.allowRemoteDelete}
								aria-label="Toggle AllowRemoteDelete safety guardrail"
								disabled={togglingRemoteDelete}
								onclick={() => onToggleRemoteDelete(!providers.allowRemoteDelete)}
								class="relative inline-flex h-5 w-9 shrink-0 cursor-pointer rounded-full border-2 border-transparent transition-colors focus:outline-none focus:ring-2 focus:ring-amber-400 disabled:opacity-50 {providers.allowRemoteDelete
									? 'bg-rose-600'
									: 'bg-zinc-400 dark:bg-zinc-700'}"
							>
								<span
									class="pointer-events-none inline-block h-4 w-4 transform rounded-full bg-white shadow transition {providers.allowRemoteDelete
										? 'translate-x-4'
										: 'translate-x-0'}"
								></span>
							</button>
						</div>
					</div>

					{#if acceptedPatPrefixes.length > 0}
						<div class="flex flex-wrap items-center justify-between gap-1.5 px-1">
							<span
								class="text-[10px] font-mono uppercase tracking-wider text-zinc-400 dark:text-zinc-500"
							>
								Accepted PAT Prefixes
							</span>
							<div class="flex flex-wrap gap-1">
								{#each acceptedPatPrefixes as pref, idx (`${pref}:${idx}`)}
									<span class={badgeClasses(pref.startsWith('cmm_') ? 'amber' : 'indigo')}>
										{pref}*
									</span>
								{/each}
							</div>
						</div>
					{/if}
				</div>
			</section>
		</div>

		<!-- ONE-CLICK CLIENT CONFIG GENERATOR -->
		<section
			class="p-4 rounded-2xl bg-white dark:bg-[#18181b] border border-zinc-200 dark:border-[#27272a] space-y-3"
		>
			<div class="flex flex-wrap items-center justify-between gap-2">
				<div>
					<h2 class="text-xs font-semibold text-zinc-900 dark:text-zinc-100">
						One-Click Client Config Generator
					</h2>
					<p class="text-[11px] text-zinc-500 dark:text-zinc-400">
						Server-generated MCP client configs matched to your active host and providers
					</p>
				</div>
				<button
					type="button"
					disabled={!snippets}
					onclick={() => onCopy(activeSnippetText, 'Client config copied to clipboard')}
					class="inline-flex items-center gap-1.5 px-3 py-1.5 rounded-lg text-xs font-semibold bg-indigo-600 hover:bg-indigo-500 text-white transition-colors focus:outline-none focus:ring-2 focus:ring-indigo-400 disabled:opacity-50"
				>
					<svg
						class="w-3.5 h-3.5"
						viewBox="0 0 24 24"
						fill="none"
						stroke="currentColor"
						stroke-width="2"
						aria-hidden="true"
					>
						<rect width="14" height="14" x="8" y="8" rx="2" ry="2" />
						<path d="M4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2" />
					</svg>
					<span>Copy Config</span>
				</button>
			</div>

			<div
				class="flex flex-wrap gap-1.5 border-b border-zinc-200 dark:border-[#27272a] pb-2.5"
				role="tablist"
				aria-label="Client configuration snippets"
			>
				{#each CLIENT_SNIPPET_TABS as tab (tab.id)}
					<button
						type="button"
						role="tab"
						aria-selected={activeClientTab === tab.id}
						onclick={() => (activeClientTab = tab.id)}
						class="px-3 py-1.5 rounded-lg text-xs font-medium transition-colors {activeClientTab ===
						tab.id
							? 'bg-indigo-500/15 text-indigo-700 dark:text-indigo-300 border border-indigo-500/35'
							: 'text-zinc-600 dark:text-zinc-400 hover:bg-zinc-100 dark:hover:bg-[#27272a] border border-transparent'}"
					>
						{tab.label}
					</button>
				{/each}
			</div>

			<pre
				class="p-4 rounded-xl bg-zinc-950 text-indigo-200 border border-zinc-800 text-xs font-mono leading-relaxed overflow-x-auto"
			>{activeSnippetText}</pre>
		</section>
	{/if}
</div>
