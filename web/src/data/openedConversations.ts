import { session } from '../api/session';

// A new 1-1 without messages is in the list of both people. Only the one who opened it sees it, and only in the browser
// where they did (EM/PO, 2026-12-25): the server does not say who opened it. Only IDs are kept, until signing out.
const key = (userId: string) => `chat-core.opened.${userId}`;
/** Those opened longest ago are forgotten first. They are not lost: finding the person again opens them. */
const MOST = 100;

export function openedConversations(userId: string): string[] {
  try {
    const ids: unknown = JSON.parse(localStorage.getItem(key(userId)) ?? '[]');
    return Array.isArray(ids) ? ids.filter((id) => typeof id === 'string') : [];
  } catch {
    return []; // The browser blocks storage, or something else has written there.
  }
}

export function rememberOpened(userId: string, conversationId: string) {
  const others = openedConversations(userId).filter((id) => id !== conversationId);
  try {
    localStorage.setItem(key(userId), JSON.stringify([...others, conversationId].slice(-MOST)));
  } catch {
    // See above. The conversation then leaves the list at the next load, until it has a message.
  }
}

/**
 * Forgets them when the user signs out, on whichever page and in whichever tab (FR-004). A session that ended by itself
 * is no sign-out. Returns how to stop.
 */
export function forgetOpenedOnSignOut() {
  let userId: string | null = null;
  return session.subscribe(() => {
    const now = session.current();
    if (now.status === 'signedIn') userId = now.user.id;
    if (now.status === 'signedOut' && !now.ended && userId !== null) forgetOpened(userId);
  });
}

function forgetOpened(userId: string) {
  try {
    localStorage.removeItem(key(userId));
  } catch {
    // Nothing was stored either.
  }
}
