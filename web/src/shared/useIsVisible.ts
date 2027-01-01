import { createContext, useContext, useSyncExternalStore } from 'react';

function subscribe(listener: () => void) {
  document.addEventListener('visibilitychange', listener);
  return () => {
    document.removeEventListener('visibilitychange', listener);
  };
}

/** Something else lies over this part of the page, which stays as it is below it. */
export const Covered = createContext(false);

/** Whether this part can be seen: not in a tab in the background, nor in a window that is minimised, nor below a panel. */
export function useIsVisible() {
  const isCovered = useContext(Covered);
  const isShown = useSyncExternalStore(subscribe, () => document.visibilityState === 'visible');
  return isShown && !isCovered;
}
