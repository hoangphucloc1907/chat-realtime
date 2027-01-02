import type { PushPayload } from '../shared/pushPayload';

/**
 * The Service Worker. Without `fetch` on purpose: it keeps nothing and stands between the page and the network for
 * nothing, so nobody can be left with an old version of the app, and no answer of the API, file or message is ever in a
 * cache. A new version takes over at once, which is safe for the same reason.
 *
 * It is built as one file without imports (web/vite/installable.ts): only types may come from elsewhere.
 */
declare const self: ServiceWorkerGlobalScope;
declare const __PRODUCT_NAME__: string;

self.addEventListener('install', (event) => {
  event.waitUntil(self.skipWaiting());
});

self.addEventListener('activate', (event) => {
  event.waitUntil(self.clients.claim());
});

self.addEventListener('push', (event) => {
  const { title, body, tag } = read(event.data);
  event.waitUntil(
    self.registration.showNotification(title, { body, tag, icon: '/icons/icon-192.png' }),
  );
});

/**
 * Every push shows something: browsers take the permission away from those who stay silent. So also one of a newer server
 * that this version cannot read, without saying more than that.
 */
function read(data: PushMessageData | null): PushPayload {
  let sent: Partial<PushPayload> | null = null;
  try {
    sent = data?.json() as Partial<PushPayload> | null;
  } catch {
    // Not JSON.
  }
  if (typeof sent?.title === 'string' && typeof sent.body === 'string') {
    return {
      title: sent.title,
      body: sent.body,
      tag: typeof sent.tag === 'string' ? sent.tag : '',
    };
  }
  const isVietnamese = navigator.language.startsWith('vi');
  return {
    title: __PRODUCT_NAME__,
    body: isVietnamese ? 'Bạn có tin nhắn mới' : 'You have new messages',
    tag: 'unknown',
  };
}
