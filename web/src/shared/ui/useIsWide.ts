import { useSyncExternalStore } from 'react';

/** design.md §3: from here on the list and a conversation are side by side. The styles use the same number. */
const wide = () => window.matchMedia('(width >= 760px)');

function subscribe(listener: () => void) {
  const query = wide();
  query.addEventListener('change', listener);
  return () => {
    query.removeEventListener('change', listener);
  };
}

export const useIsWide = () => useSyncExternalStore(subscribe, () => wide().matches);
