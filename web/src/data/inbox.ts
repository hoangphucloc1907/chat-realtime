import { useEffect, useSyncExternalStore } from 'react';
import type { Schema } from '../api/generated/contract';
import { compareConversations } from '../sync/core/conversations';
import { isListed } from '../sync/store';
import { useEngine } from './engine';
import { rememberOpened } from './openedConversations';

export type Conversation = Schema<'ConversationSummary'>;

/** The list of conversations from the local store, and what this tab knows about reading it. */
export function useInbox() {
  const { engine, stored, status } = useEngine();
  const { next, inboxProblem, isLoadingMore, unlisted } = status;

  // What an earlier visit has stored is shown at once. The answer of the server follows.
  const until = status.until === undefined ? stored?.until : status.until;
  const all =
    stored === undefined || until === undefined
      ? null
      : stored.conversations
          .filter((each) => isListed(each, until) && unlisted.get(each.id) !== each.head.last_seq)
          .sort(compareConversations);

  /** Opens the 1-1 with this person, also when it is new, and keeps it in the list of this browser. */
  async function open(personId: string) {
    const result = await engine.open(personId);
    // After signing out nothing may be stored any more (FR-004), and nobody is looking.
    if (result.data !== null && engine.isActive()) {
      rememberOpened(engine.userId, result.data.id);
      void engine.loadInbox();
    }
    return result;
  }

  return {
    /** In the order of the server. Null until there is something to show. */
    all,
    /** The conversations the list shows: without the 1-1s without messages that others have opened (FR-027). */
    listed: (all ?? []).filter(
      ({ id, kind, head }) =>
        kind !== 'direct' || head.last_seq > 0 || stored?.opened.includes(id) === true,
    ),
    /** Where the next page starts; null when there is none. */
    next,
    /** Why the last load failed. What was loaded before stays. */
    problem: inboxProblem,
    isLoadingMore,
    load: engine.loadInbox,
    loadMore: engine.loadMore,
    open,
  };
}

/** One conversation by its ID, also when it is further down than what the list has loaded. */
export function useConversation(id: string) {
  const { engine, stored, status } = useEngine();
  const conversation = stored?.conversations.find((each) => each.id === id);
  const isRead = status.until !== undefined;
  const search = status.searches.get(id);
  // Found, but not here any more: another tab has deleted it.
  const isUnknown = search === undefined || search === 'found';
  const isBelow = stored !== undefined && conversation === undefined && isRead && isUnknown;

  useEffect(() => {
    if (isBelow) void engine.find(id);
  }, [isBelow, engine, id]);

  return {
    conversation,
    isSearching: conversation === undefined && search !== 'missing',
    hasFailed: isRead ? search === 'failed' : status.inboxProblem !== null,
    retry: () => (isRead ? engine.find(id) : engine.loadInbox()),
  };
}

function subscribeToNetwork(listener: () => void) {
  addEventListener('online', listener);
  addEventListener('offline', listener);
  return () => {
    removeEventListener('online', listener);
    removeEventListener('offline', listener);
  };
}

/** The server cannot be reached: the browser says so, or the last question got no answer. */
export function useIsOffline() {
  const isOnline = useSyncExternalStore(subscribeToNetwork, () => navigator.onLine);
  const { status } = useEngine();
  return !isOnline || status.inboxProblem?.code === 'network';
}
