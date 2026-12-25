import { createContext, use, useEffect, useState, useSyncExternalStore } from 'react';
import { openDirect, readInbox } from '../api/conversations';
import type { Schema } from '../api/generated/contract';
import type { Problem, Result } from '../api/problem';
import { session } from '../api/session';
import { keepFresh } from './keepFresh';
import { openedConversations, rememberOpened } from './openedConversations';

export type Conversation = Schema<'ConversationSummary'>;

type Search = 'running' | 'done' | 'failed';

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
  isLoadingMore: boolean;
  /** The addresses that were looked for below the list. */
  searches: ReadonlyMap<string, Search>;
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
    isLoadingMore: false,
    searches: new Map(),
  };
  let pages = 1;
  let last = Promise.resolve();
  /** Where a search that failed goes on, so that trying again does not read all pages once more. */
  const resumeAt = new Map<string, string>();
  const listeners = new Set<() => void>();

  function change(next: Partial<InboxState>) {
    // Complete before it counts: when an answer cannot be read, everything stays as it was.
    const opened = openedConversations(userId);
    state = {
      ...state,
      ...next,
      ...(next.all && {
        known: withThese(next.all),
        listed: next.all.filter(
          ({ id, kind, head }) => kind !== 'direct' || head.last_seq > 0 || opened.includes(id),
        ),
      }),
    };
    for (const listener of listeners) listener();
  }

  const withThese = (conversations: Conversation[]) =>
    new Map([...state.known, ...conversations.map((each) => [each.id, each] as const)]);

  /** One change after the other, or an older answer could replace a newer one. */
  function inTurn(work: () => Promise<void>) {
    // Whatever goes wrong in one of them, the next one runs.
    last = last.then(work).catch(() => {
      change({ problem: { code: 'unknown' } });
    });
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
      // The server answers again, so searches that failed go on. One that is done stays done.
      const searches = new Map([...state.searches].filter(([, search]) => search !== 'failed'));
      change({ all: [...found.values()], next, problem: null, searches });
    });

  /** Adds one page to the list, also when it is asked for twice. */
  async function loadMore() {
    if (state.isLoadingMore) return;
    change({ isLoadingMore: true });
    await inTurn(async () => {
      if (state.next === null) return;
      const { data, problem } = await readInbox(state.next);
      if (problem !== null) {
        change({ problem });
        return;
      }
      const shown = new Set(state.all?.map(({ id }) => id));
      const more = data.items.filter(({ id }) => !shown.has(id));
      change({
        all: [...(state.all ?? []), ...more],
        next: data.next_cursor ?? null,
        problem: null,
      });
      pages++;
    });
    change({ isLoadingMore: false });
  }

  /**
   * Looks for a conversation on the pages below the list. They do not become part of the list, or every later load
   * would read them again. A search that has reached the end does not start again.
   */
  async function find(id: string) {
    if (state.searches.get(id) === 'running') return;
    const result = (search: Search) => ({ searches: new Map(state.searches).set(id, search) });
    change(result('running'));
    try {
      let next = resumeAt.get(id) ?? state.next;
      while (next !== null && !state.known.has(id)) {
        resumeAt.set(id, next);
        const { data, problem }: Result<InboxPage> = await readInbox(next);
        if (problem !== null) {
          change(result('failed'));
          return;
        }
        // A load may have brought newer data of the same conversations meanwhile.
        change({ known: withThese(data.items.filter((item) => !state.known.has(item.id))) });
        next = data.next_cursor ?? null;
      }
      change(result('done'));
    } catch {
      change(result('failed')); // The answer cannot be read.
    }
  }

  /** Opens the 1-1 with this person, also when it is new. Its place in the list comes from the server. */
  async function open(personId: string): Promise<Result<Conversation>> {
    const user = { hasLeft: false };
    const stopWatching = session.subscribe(() => {
      const now = session.current();
      if (now.status !== 'signedIn' || now.user.id !== userId) user.hasLeft = true;
    });
    const result = await openDirect(personId);
    stopWatching();
    // After signing out nothing may be stored any more (FR-004), and nobody is looking.
    if (result.data !== null && !user.hasLeft) {
      rememberOpened(userId, result.data.id);
      change({ known: withThese([result.data]) });
      void load();
    }
    return result;
  }

  return {
    load,
    loadMore,
    find,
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
  const { load, loadMore, find, open } = inbox;
  return { ...state, load, loadMore, find, open };
}

/** One conversation by its ID, also when it is further down than what the list has loaded. */
export function useConversation(id: string) {
  const { all, known, searches, problem, load, find } = useInbox();
  const conversation = known.get(id);
  const search = searches.get(id);
  const isBelow = conversation === undefined && all !== null && search === undefined;

  useEffect(() => {
    if (isBelow) void find(id);
  }, [isBelow, find, id]);

  return {
    conversation,
    isSearching: conversation === undefined && search !== 'done',
    hasFailed: all === null ? problem !== null : search === 'failed',
    retry: () => (all === null ? load() : find(id)),
  };
}
