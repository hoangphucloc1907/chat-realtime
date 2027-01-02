// What makes the page an app that can be installed (ADR-0018, NFR-062): the manifest, its icons and the Service Worker.
import type { Plugin } from 'vite';
import { PRODUCT_NAME } from '../src/shared/brand.ts';
import { colour, iconSvg, PNG_ICONS } from './icon.ts';

export const WORKER = 'service-worker';

const manifest = () => {
  const png = PNG_ICONS.filter(({ file }) => file.startsWith('icon-')).map(({ file, size }) => ({
    src: `/icons/${file}`,
    sizes: `${String(size)}x${String(size)}`,
    type: 'image/png',
  }));
  return {
    // The address says which app it is: it stays the same when the name changes.
    id: '/',
    name: PRODUCT_NAME,
    short_name: PRODUCT_NAME,
    start_url: '/',
    scope: '/',
    display: 'standalone',
    background_color: colour('side').light,
    theme_color: colour('side').light,
    icons: [...png, ...png.map((icon) => ({ ...icon, purpose: 'maskable' }))],
  };
};

/** The name of the product in index.html comes from brand.ts, here and in the development server. */
export const productName: Plugin = {
  name: 'product-name',
  transformIndexHtml: (html) => html.replaceAll('%PRODUCT_NAME%', PRODUCT_NAME),
};

/** Only in the build: the development server has no manifest and no worker, so neither can get in the way there. */
export const installable: Plugin = {
  name: 'installable',
  apply: 'build',
  transformIndexHtml: () => {
    const side = colour('side');
    const link = (attrs: Record<string, string>) => ({ tag: 'link', attrs });
    const bar = (theme: 'light' | 'dark') => ({
      tag: 'meta',
      attrs: {
        name: 'theme-color',
        media: `(prefers-color-scheme: ${theme})`,
        'data-theme': theme,
        content: side[theme],
      },
      // Before theme.js, which lets the choice of the user win.
      injectTo: 'head-prepend' as const,
    });
    return [
      bar('light'),
      bar('dark'),
      link({ rel: 'manifest', href: '/manifest.webmanifest' }),
      link({ rel: 'icon', type: 'image/svg+xml', href: '/icons/icon.svg' }),
      link({ rel: 'apple-touch-icon', href: '/icons/apple-touch-icon.png' }),
    ];
  },
  generateBundle(_, bundle) {
    this.emitFile({
      type: 'asset',
      fileName: 'manifest.webmanifest',
      source: JSON.stringify(manifest(), null, 2),
    });
    this.emitFile({ type: 'asset', fileName: 'icons/icon.svg', source: iconSvg() });
    // One file that stands alone: a part with a hash in its name is gone after the next release, and the worker with it.
    const worker = bundle[`${WORKER}.js`];
    if (worker?.type !== 'chunk' || worker.imports.length > 0 || worker.exports.length > 0) {
      this.error(`${WORKER}.js must be one script without imports: share types with it, not code.`);
    }
  },
};
