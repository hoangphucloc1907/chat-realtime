import { useSyncExternalStore } from 'react';
import type { Problem } from '../../api/problem';

/** Why the server refused a link. `uncertain`: an earlier answer was lost, so the link may have done its work. */
export type Refusal = 'expired' | 'uncertain';

interface EmailLink {
  /** The page it leads to. A link of one kind never opens the page of another. */
  path: string;
  token: string;
  refused: Refusal | null;
}

// Only in memory: never in storage, in the history or in a log. Reloading the page forgets it.
let link: EmailLink | null = null;
const listeners = new Set<() => void>();

/**
 * Takes the token of a link in an email (`/verify-email#token=…`, `/reset-password#token=…`) out of the address, so that
 * it is not left in the address bar, a bookmark or a screenshot.
 */
export function takeTokenFromAddress() {
  const found = new URLSearchParams(location.hash.slice(1)).get('token');
  if (!found) return;
  history.replaceState(history.state, '', location.pathname + location.search);
  change({ path: location.pathname, token: found, refused: null });
}

/** Remembered with the token, so that going back does not offer the form again. */
export function refuseLink(token: string, refused: Refusal) {
  if (link?.token === token) change({ ...link, refused });
}

function change(next: EmailLink) {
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

/** The link that was opened for this page, or null. */
export const useEmailLink = (path: string) =>
  useSyncExternalStore(subscribe, () => (link?.path === path ? link : null));

/** Used, expired or not a token at all: only a new link helps. */
export const isLinkRefused = (problem: Problem | null) =>
  problem !== null && (problem.code.endsWith('.invalid_link') || problem.code.startsWith('token.'));

/**
 * After these the server may have done everything all the same: the connection, a proxy or the server failed at an unknown
 * point. `password.check_unavailable` is not one of them: the server answers it before it stores anything.
 */
const MAYBE_STORED = new Set(['network', 'unknown', 'internal_error']);
export const mayBeStored = (problem: Problem | null) =>
  problem !== null && MAYBE_STORED.has(problem.code);
