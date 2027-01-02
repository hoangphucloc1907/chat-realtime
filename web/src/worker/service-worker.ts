/**
 * The Service Worker. Without `fetch` on purpose: it keeps nothing and stands between the page and the network for
 * nothing, so nobody can be left with an old version of the app, and no answer of the API, file or message is ever in a
 * cache. A new version takes over at once, which is safe for the same reason.
 *
 * It is built as one file without imports (web/vite/installable.ts): only types may come from elsewhere.
 */
declare const self: ServiceWorkerGlobalScope;

self.addEventListener('install', (event) => {
  event.waitUntil(self.skipWaiting());
});

self.addEventListener('activate', (event) => {
  event.waitUntil(self.clients.claim());
});
