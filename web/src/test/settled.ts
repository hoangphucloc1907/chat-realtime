import { act } from '@testing-library/react';
import { vi } from 'vitest';

// Waits until the client has nothing left to do by itself, however busy the machine is.

/** What the local store is doing now. */
const running = new Set<EventTarget>();
/** Grows whenever the store begins or ends something and whenever something is drawn. */
let events = 0;

/** By hand and for good: vi.restoreAllMocks(), which some tests call on the way, would take spies away. */
function watch(owner: object, method: string, ...ends: string[]) {
  const original = Reflect.get(owner, method) as (...how: unknown[]) => EventTarget;
  Reflect.set(owner, method, function (this: unknown, ...how: unknown[]) {
    const work = original.apply(this, how);
    running.add(work);
    events++;
    for (const end of ends) {
      work.addEventListener(end, () => {
        running.delete(work);
        events++;
      });
    }
    return work;
  });
}
watch(IDBDatabase.prototype, 'transaction', 'complete', 'abort');
watch(IDBFactory.prototype, 'open', 'success', 'error');
watch(IDBFactory.prototype, 'deleteDatabase', 'success', 'error');
new MutationObserver(() => events++).observe(document, {
  subtree: true,
  childList: true,
  characterData: true,
  attributes: true,
});

/**
 * The store, answers of the network, frames and React go on with the next turn of the event loop, never with a time. In
 * happy-dom a frame is such a turn.
 */
const turn = () => new Promise((resolve) => requestAnimationFrame(resolve));
/** So many turns without an event mean that nothing is left to do. */
const QUIET = 20;
const LIMIT = 5_000;

/**
 * Nothing is running in the local store, and nothing more is drawn. An answer that the test holds back is not waited for.
 * Each turn is an act() of its own, because React draws, and starts what follows from it, only when one ends.
 */
export async function settled() {
  let quiet = 0;
  for (let turns = 0; quiet < QUIET; turns++) {
    if (turns === LIMIT) {
      throw new Error(
        `The client did not come to rest in ${String(LIMIT)} turns of the event loop: ` +
          `${String(running.size)} operations of the local store are running, ${String(events)} events so far.`,
      );
    }
    const before = events;
    await act(async () => {
      vi.advanceTimersByTime(1); // Dexie tells about changes with setTimeout(0).
      await turn();
    });
    quiet = running.size === 0 && events === before ? quiet + 1 : 0;
  }
}
