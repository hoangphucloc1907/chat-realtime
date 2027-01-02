import { useSyncExternalStore } from 'react';

function watch(condition: string) {
  const query = () => window.matchMedia(condition);
  const subscribe = (listener: () => void) => {
    const watched = query();
    watched.addEventListener('change', listener);
    return () => {
      watched.removeEventListener('change', listener);
    };
  };
  return () => useSyncExternalStore(subscribe, () => query().matches);
}

/** design.md §3: from here on the list and a conversation are side by side. The styles use the same number. */
export const useIsWide = watch('(width >= 760px)');

/** And from here on a panel fits beside both. */
export const useFitsPanel = watch('(width >= 1200px)');
