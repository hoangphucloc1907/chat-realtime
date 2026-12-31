// What the tabs of one browser use to take turns and to talk to each other. Where one of the two is missing, every tab is
// on its own, as if it were the only one. That is not enough for a page without HTTPS, which lacks more than this.

const locks = () => (navigator as { locks?: LockManager | null }).locks ?? null;

export const hasChannels = () => typeof BroadcastChannel !== 'undefined';
export const canTakeTurns = () => locks() !== null && hasChannels();

export const openChannel = (name: string) => (hasChannels() ? new BroadcastChannel(name) : null);

const queues = new Map<string, Promise<unknown>>();

/** One piece of work after the other for each name: in all tabs, or without Web Locks at least in this one. */
export function withLock<Result>(name: string, work: () => Promise<Result>): Promise<Result> {
  const shared = locks();
  if (shared !== null) return shared.request(name, work);
  const result = (queues.get(name) ?? Promise.resolve()).then(work);
  queues.set(
    name,
    result.catch(() => undefined),
  );
  return result;
}
