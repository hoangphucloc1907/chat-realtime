import { createContext, use, useEffect, useState, useSyncExternalStore } from 'react';
import { openDirect, readInbox } from '../api/conversations';
import type { Schema } from '../api/generated/contract';
import type { Problem, Result } from '../api/problem';
import { keepFresh } from './keepFresh';
import { openedConversations, rememberOpened } from './openedConversations';

export type Conversation = Schema<'ConversationSummary'>;

interface InboxState {
  /** In the order of the server. Null until the first answer. */
  all: Conversation[] | null;
  /**
   * Every conversation seen so far. The one on screen must not disappear because others have moved it off the pages
   * that are loaded.
   */
  known: ReadonlyMap<string, Conversation>;
  /** The conversations the list shows. */
  listed: Conversation[];
  /** Where the next page starts; null when there is none. */
  next: string | null;
  /** Why the last load failed. What was loaded before stays. */
  problem: Problem | null;
  loadedAt: number;
}

/**
 * The conversation list of one user, read over REST and kept in memory. STORY-0305 puts the local store in its place;
 * the screens only know useInbox().
 */
function createInbox(userId: string) {
  let state: InboxState = {
    all: null,
    known: new Map(),
    listed: [],
    next: null,
    problem: null,
    loadedAt: 0,
  };
  let pages = 1;
  let last = Promise.resolve();
  const listeners = new Set<() => void>();

  function change(next: Partial<InboxState>) {
    state = { ...state, ...next };
    if (next.all) {
      state.known = withThese(next.all);
      const opened = openedConversations(userId);
      state.listed = next.all.filter(
        ({ id, kind, head }) => kind !== 'direct' || head.last_seq > 0 || opened.includes(id),
      );
    }
    for (const listener of listeners) listener();
  }

  const withThese = (conversations: Conversation[]) =>
    new Map([...state.known, ...conversations.map((each) => [each.id, each] as const)]);

  /** One change after the other, or an older answer could replace a newer one. */
  function inTurn(work: () => Promise<void>) {
    last = last.then(work);
    return last;
  }

  /** Reads all pages that are on screen again, so that no conversation is missing between two of them. */
  const load = () =>
    inTurn(async () => {
      const found = new Map<string, Conversation>();
      let next: string | null = null;
      for (let page = 0; page < pages; page++) {
        const { data, problem }: Result<InboxPage> = await readInbox(next);
        if (problem !== null) {
          change({ problem });
          return;
        }
        // One that moves up between two requests comes twice.
        for (const item of data.items) if (!found.has(item.id)) found.set(item.id, item);
        next = data.next_cursor ?? null;
        if (next === null) break;
      }
      change({ all: [...found.values()], next, problem: null, loadedAt: Date.now() });
    });

  const loadMore = () =>
    inTurn(async () => {
      if (state.next === null) return;
      const { data, problem } = await readInbox(state.next);
      if (problem !== null) {
        change({ problem });
        return;
      }
      pages++;
      const known = new Set(state.all?.map(({ id }) => id));
      const more = data.items.filter(({ id }) => !known.has(id));
      change({
        all: [...(state.all ?? []), ...more],
        next: data.next_cursor ?? null,
        problem: null,
      });
    });

  /** Opens the 1-1 with this person, also when it is new. Its place in the list comes from the server. */
  async function open(personId: string): Promise<Result<Conversation>> {
    const result = await openDirect(personId);
    const conversation = result.data;
    if (conversation !== null) {
      rememberOpened(userId, conversation.id);
      change({ known: withThese([conversation]) });
      void load();
    }
    return result;
  }

  return {
    load,
    loadMore,
    open,
    current: () => state,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
  };
}

type Inbox = ReturnType<typeof createInbox>;
type InboxPage = NonNullable<Awaited<ReturnType<typeof readInbox>>['data']>;

export const InboxContext = createContext<Inbox | null>(null);

/** The inbox of this user, current while the component is on screen. */
export function useLiveInbox(userId: string) {
  const [inbox] = useState(() => createInbox(userId));
  useEffect(() => keepFresh(inbox.load), [inbox]);
  return inbox;
}

export function useInbox() {
  const inbox = use(InboxContext);
  if (inbox === null) throw new Error('useInbox() needs an InboxContext');
  const state = useSyncExternalStore(inbox.subscribe, inbox.current);
  return { ...state, load: inbox.load, loadMore: inbox.loadMore, open: inbox.open };
}

/** One conversation by its ID, also when it is further down than what the list has loaded. */
export function useConversation(id: string) {
  const { all, known, next, problem, load, loadMore } = useInbox();
  const conversation = known.get(id);
  const isSearching = conversation === undefined && (all === null || next !== null);

  useEffect(() => {
    if (isSearching && next !== null && problem === null) void loadMore();
  }, [isSearching, next, problem, loadMore]);

  return { conversation, isSearching, problem, load };
}
