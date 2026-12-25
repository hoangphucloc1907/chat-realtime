/** realtime-protocol §9: how often a client without a WebSocket asks. */
const PAUSE = 15_000;

/**
 * Loads now, whenever somebody comes back to the page or the network does, and every 15 s while the page is visible and
 * no events arrive. Returns how to stop.
 */
export function keepFresh(load: () => Promise<void>, isNeeded = () => true) {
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
    wait();
  }
  function wait() {
    clearTimeout(timer);
    if (isStopped) return;
    timer = setTimeout(() => {
      if (isNeeded()) refresh();
      else wait();
    }, PAUSE);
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
