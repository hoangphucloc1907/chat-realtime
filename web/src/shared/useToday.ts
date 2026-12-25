import { useSyncExternalStore } from 'react';

/** Longest time that a page left open shows the day before. */
const PAUSE = 60_000;

/** One timer until midnight would be late by as long as the computer slept, so this looks again and again. */
function subscribe(listener: () => void) {
  const timer = setInterval(listener, PAUSE);
  document.addEventListener('visibilitychange', listener);
  addEventListener('focus', listener);
  return () => {
    clearInterval(timer);
    document.removeEventListener('visibilitychange', listener);
    removeEventListener('focus', listener);
  };
}

/** When today began, for texts such as "Yesterday". Renders again only when the day changes. */
export const useToday = () =>
  useSyncExternalStore(subscribe, () => new Date().setHours(0, 0, 0, 0));
