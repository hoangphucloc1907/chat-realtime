import { useSyncExternalStore } from 'react';

/**
 * The time of the server, as well as it is known here: the clock of a device may be wrong by hours. Learned from answers
 * that name the time; good to a few seconds, which is enough for what people see.
 */
let ahead = 0;

export function learnServerTime(serverTime: string) {
  const difference = Date.parse(serverTime) - Date.now();
  if (Number.isFinite(difference)) ahead = difference;
}

export const serverNow = () => Date.now() + ahead;

/** ASSUMPTION: nobody notices that a sign goes a few seconds late. */
const LOOK = 5_000;
const listeners = new Set<() => void>();
let timer: ReturnType<typeof setInterval> | undefined;
const tell = () => {
  for (const listener of listeners) listener();
};

/** Not one timer until the moment itself: it would be late after the computer was asleep. */
function subscribe(listener: () => void) {
  listeners.add(listener);
  if (listeners.size === 1) {
    timer = setInterval(tell, LOOK);
    document.addEventListener('visibilitychange', tell);
  }
  return () => {
    listeners.delete(listener);
    if (listeners.size > 0) return;
    clearInterval(timer);
    document.removeEventListener('visibilitychange', tell);
  };
}

/** Whether this moment is still to come; turns false by itself. */
export const useIsAhead = (moment: string | null) =>
  useSyncExternalStore(subscribe, () => moment !== null && Date.parse(moment) > serverNow());
