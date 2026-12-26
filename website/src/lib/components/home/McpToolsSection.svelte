<script lang="ts">
	import { MCP_TOOLS, type McpToolName } from '#lib/constants.ts';
	import { appState } from '#lib/state.svelte.ts';
	import { CONTAINER, SECTION, SECTION_DESC, SECTION_KICKER, SECTION_TITLE } from '#lib/ui/styles.ts';

	let selectedTool = $state<McpToolName>('memory_search');
	let currentTool = $derived(
		MCP_TOOLS.find((item) => item.name === selectedTool) ?? MCP_TOOLS[0]
	);
	let t = $derived(appState.t);
</script>

<section class={SECTION}>
	<div class={CONTAINER}>
		<div class="mb-8 max-w-2xl">
			<span class={SECTION_KICKER}>{t.toolsKicker}</span>
			<h2 class={SECTION_TITLE}>{t.toolsTitle}</h2>
			<p class={SECTION_DESC}>{t.toolsSub}</p>
		</div>

		<div class="grid grid-cols-1 items-start gap-5 lg:grid-cols-[336px_minmax(0,1fr)]">
			<div
				class="grid grid-cols-1 gap-1.5 sm:grid-cols-2 lg:flex lg:flex-col"
				role="tablist"
				aria-label="MCP Tools"
			>
				{#each MCP_TOOLS as tool (tool.name)}
					<button
						type="button"
						role="tab"
						aria-selected={selectedTool === tool.name}
						class="flex w-full cursor-pointer items-center justify-between gap-2 rounded-xl border px-3 py-2 text-left transition-colors {selectedTool ===
						tool.name
							? 'border-indigo-500 bg-indigo-500/10 text-zinc-950 dark:border-vaultra-indigo dark:bg-indigo-500/15 dark:text-zinc-100'
							: 'border-zinc-200 bg-white text-zinc-700 hover:border-zinc-300 dark:border-zinc-800 dark:bg-obsidian-surface dark:text-zinc-300 dark:hover:border-zinc-700'}"
						onclick={() => (selectedTool = tool.name)}
					>
						<span class="truncate font-mono text-[13px] font-bold">{tool.name}</span>
						<span
							class="shrink-0 rounded-full border border-zinc-300 px-2 py-0.5 font-mono text-[10px] font-semibold text-zinc-500 dark:border-zinc-700 dark:text-zinc-400"
						>
							{tool.badge}
						</span>
					</button>
				{/each}
			</div>

			<div
				class="min-w-0 overflow-hidden rounded-xl border border-zinc-300 bg-white dark:border-zinc-700 dark:bg-obsidian-surface"
			>
				<div
					class="flex flex-wrap items-center justify-between gap-2 border-b border-zinc-200 bg-zinc-100 px-4 py-2.5 dark:border-zinc-800 dark:bg-obsidian-elevated"
				>
					<div class="flex items-center gap-2">
						<span class="font-mono text-sm font-bold text-indigo-700 dark:text-vaultra-soft">
							{currentTool.name}
						</span>
						<span
							class="rounded-full border border-zinc-300 bg-white px-2 py-0.5 font-mono text-[10px] font-semibold text-zinc-600 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-300"
						>
							{currentTool.badge}
						</span>
					</div>
					<button
						type="button"
						class="cursor-pointer rounded border border-zinc-300 bg-white px-2.5 py-1 text-xs font-semibold text-zinc-700 transition-colors hover:border-indigo-500 hover:text-indigo-600 dark:border-zinc-700 dark:bg-obsidian-surface dark:text-zinc-200 dark:hover:border-vaultra-soft dark:hover:text-vaultra-soft"
						onclick={() => appState.copyText(`${currentTool.req}\n\n${currentTool.res}`)}
					>
						{t.toolsCopyJson}
					</button>
				</div>

				<div class="grid grid-cols-1 divide-y divide-zinc-200 md:grid-cols-2 md:divide-x md:divide-y-0 dark:divide-zinc-800">
					<div class="min-w-0 p-4">
						<div class="mb-2 font-mono text-[11px] font-semibold tracking-wider text-zinc-500 uppercase">
							{t.toolsReqLabel}
						</div>
						<pre
							class="max-h-[400px] overflow-auto rounded-lg bg-zinc-50 p-3 font-mono text-xs leading-relaxed text-zinc-800 dark:bg-obsidian-code dark:text-zinc-200">{currentTool.req}</pre>
					</div>
					<div class="min-w-0 p-4">
						<div class="mb-2 font-mono text-[11px] font-semibold tracking-wider text-zinc-500 uppercase">
							{t.toolsResLabel}
						</div>
						<pre
							class="max-h-[400px] overflow-auto rounded-lg bg-zinc-50 p-3 font-mono text-xs leading-relaxed text-emerald-700 dark:bg-obsidian-code dark:text-emerald-300">{currentTool.res}</pre>
					</div>
				</div>
			</div>
		</div>
	</div>
</section>
