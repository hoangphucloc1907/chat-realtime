import { useSyncExternalStore } from 'react';

/** Why the server refused a link. `uncertain`: an earlier answer was lost, so the account may have been activated. */
export type Refusal = 'expired' | 'uncertain';

interface VerificationLink {
  token: string;
  refused: Refusal | null;
}

// Only in memory: never in storage, in the history or in a log. Reloading the page forgets it.
let link: VerificationLink | null = null;
const listeners = new Set<() => void>();

/**
 * Takes the token of a verification link (`/verify-email#token=…`) out of the address, so that it is not left in the
 * address bar, a bookmark or a screenshot.
 */
export function takeTokenFromAddress() {
  const found = new URLSearchParams(location.hash.slice(1)).get('token');
  if (!found) return;
  history.replaceState(history.state, '', location.pathname + location.search);
  change({ token: found, refused: null });
}

/** Remembered with the token, so that going back does not offer the form again. */
export function refuseLink(token: string, refused: Refusal) {
  if (link?.token === token) change({ token, refused });
}

function change(next: VerificationLink) {
  link = next;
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

export const useVerificationLink = () => useSyncExternalStore(subscribe, () => link);
