import { readFileSync } from 'node:fs';
import babel from '@rolldown/plugin-babel';
import react, { reactCompilerPreset } from '@vitejs/plugin-react';
import type { Plugin } from 'vite';
import { defineConfig } from 'vitest/config';
import { PRODUCT_NAME } from './src/shared/brand.ts';
import { installable, productName, WORKER } from './vite/installable.ts';

// The SPA and the API share one origin (api-guidelines §10): here through a proxy to the Compose environment.
const api = process.env.CHATCORE_API_URL ?? 'http://localhost:18080';
const proxy = { '/v1': api };

// The policy of threat-model TH-05, so that a violation shows in `npm run preview`. The development server cannot use
// it, because Vite adds inline styles there. The WebSocket does not go through the proxy: the ticket names the address of
// the gateway (ADR-0013), so that one address is allowed and nothing else.
const gateway = api.replace(/^http/, 'ws');
// Files come from and go to an origin of their own (ADR-0012), again exactly one. `blob:` is for the pictures that somebody
// has chosen and that are only in this browser.
const files =
  process.env.CHATCORE_FILES_URL ?? `http://localhost:${process.env.CHATCORE_FILES_PORT ?? '9000'}`;
const headers = {
  'Content-Security-Policy': `default-src 'self'; connect-src 'self' ${gateway} ${files}; img-src 'self' blob: ${files}; frame-src ${files}; script-src 'self'; object-src 'none'; base-uri 'none'; frame-ancestors 'none'`,
};

/** The Open Font License requires its text next to the font files. */
const fontLicence: Plugin = {
  name: 'font-licence',
  generateBundle() {
    const file = new URL('node_modules/@fontsource/be-vietnam-pro/LICENSE', import.meta.url);
    this.emitFile({
      type: 'asset',
      fileName: 'assets/be-vietnam-pro-LICENSE.txt',
      source: readFileSync(file, 'utf8'),
    });
  },
};

const { version } = JSON.parse(readFileSync(new URL('package.json', import.meta.url), 'utf8')) as {
  version: string;
};

// CG-62: React Compiler memoises automatically; use the Babel version (stable) instead of the Rust version (experimental).
export default defineConfig({
  // What the client calls itself in `hello` (ADR-0016). Raise it in package.json with every release.
  define: {
    __APP_VERSION__: JSON.stringify(version),
    // For the Service Worker, which can import nothing.
    __PRODUCT_NAME__: JSON.stringify(PRODUCT_NAME),
  },
  plugins: [
    react(),
    babel({ presets: [reactCompilerPreset()] }),
    fontLicence,
    productName,
    installable,
  ],
  // Files built into the CSS as data: URLs would need an exception in the CSP.
  build: {
    assetsInlineLimit: 0,
    rolldownOptions: {
      input: { index: 'index.html', [WORKER]: 'src/worker/service-worker.ts' },
      output: {
        // The worker keeps its address: under another one the browser would take it for another worker.
        entryFileNames: ({ name }) => (name === WORKER ? '[name].js' : 'assets/[name]-[hash].js'),
      },
    },
  },
  server: { proxy },
  preview: { proxy, headers },
  test: {
    environment: 'happy-dom',
    environmentOptions: { happyDOM: { url: 'http://localhost/' } },
    setupFiles: ['src/test/setup.ts'],
  },
});
