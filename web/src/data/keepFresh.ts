/** realtime-protocol §9: how often a client without a WebSocket asks. */
const PAUSE = 15_000;

/**
 * Loads now, whenever somebody comes back to the page or the network does, and every 15 s while the page is visible.
 * Returns how to stop. The only place that decides when to load: STORY-0305 replaces it with events.
 */
export function keepFresh(load: () => Promise<void>) {
  let timer: ReturnType<typeof setTimeout> | undefined;
  let isLoading = false;
  let isStopped = false;

  async function run() {
    if (isLoading || document.visibilityState !== 'visible') return;
    isLoading = true;
    clearTimeout(timer);
    try {
      await load();
    } catch {
      // It has to say itself what went wrong. Here only the next load counts.
    }
    isLoading = false;
    if (!isStopped) timer = setTimeout(refresh, PAUSE);
  }
  function refresh() {
    void run();
  }

  addEventListener('focus', refresh);
  addEventListener('online', refresh);
  document.addEventListener('visibilitychange', refresh);
  refresh();
  return () => {
    isStopped = true;
    clearTimeout(timer);
    removeEventListener('focus', refresh);
    removeEventListener('online', refresh);
    document.removeEventListener('visibilitychange', refresh);
  };
}
