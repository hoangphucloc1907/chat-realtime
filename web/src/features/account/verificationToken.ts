import { useSyncExternalStore } from 'react';

// Only in memory: never in storage, in the history or in a log. Reloading the page forgets it.
let token: string | null = null;
const listeners = new Set<() => void>();

/**
 * Takes the token of a verification link (`/verify-email#token=…`) out of the address, so that it is not left in the
 * address bar, a bookmark or a screenshot.
 */
export function takeTokenFromAddress() {
  const found = new URLSearchParams(location.hash.slice(1)).get('token');
  if (!found) return;
  history.replaceState(history.state, '', location.pathname + location.search);
  token = found;
  for (const listener of listeners) listener();
}

/** Call before the router starts: the browser reports a second link opened in the same tab with `popstate`. */
export function watchAddressForToken() {
  takeTokenFromAddress();
  addEventListener('popstate', takeTokenFromAddress);
  addEventListener('hashchange', takeTokenFromAddress);
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export const useVerificationToken = () => useSyncExternalStore(subscribe, () => token);
