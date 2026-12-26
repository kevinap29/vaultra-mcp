import adapter from '@sveltejs/adapter-static';
import { vitePreprocess } from '@sveltejs/vite-plugin-svelte';
import tailwindcss from '@tailwindcss/vite';
import { sveltekit } from '@sveltejs/kit/vite';
import { defineConfig } from 'vite';
import pkg from './package.json' with { type: 'json' };

export default defineConfig({
	define: {
		__APP_VERSION__: JSON.stringify(pkg.version ?? '1.0.2')
	},
	plugins: [
		tailwindcss(),
		sveltekit({
			preprocess: vitePreprocess(),
			adapter: adapter({
				pages: '../src/VaultraMcp.Server/wwwroot',
				assets: '../src/VaultraMcp.Server/wwwroot',
				fallback: 'index.html',
				precompress: false,
				strict: false
			}),
			paths: { base: '' }
		})
	],
	server: {
		port: 5173,
		proxy: {
			'/admin/api': 'http://127.0.0.1:8100',
			'/oauth': 'http://127.0.0.1:8100',
			'/.well-known': 'http://127.0.0.1:8100',
			'/healthz': 'http://127.0.0.1:8100',
			'/mcp': 'http://127.0.0.1:8100'
		}
	}
});
