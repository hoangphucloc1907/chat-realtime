/**
 * The browser looks for a new worker with every load, never in its cache of files. Without a worker (a private window, an
 * old browser) everything else works, so a failure is no news for anybody.
 */
export function startServiceWorker() {
  if (!import.meta.env.PROD || !('serviceWorker' in navigator)) return;
  navigator.serviceWorker
    .register('/service-worker.js', { updateViaCache: 'none' })
    .catch(() => undefined);
}
