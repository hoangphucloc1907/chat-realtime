import { openDirect, readInbox } from '../api/conversations';
import type { Schema } from '../api/generated/contract';
import { readMessagesAfter, readMessagesBefore, sendMessage } from '../api/messages';
import type { Problem, Result } from '../api/problem';
import { session } from '../api/session';
import type { Place } from './core/conversations';
import { isTemporary, isUncertain, pauseBefore } from './core/retry';
import { createSocket, type ServerFrame } from './socket';
import { deleteStores, isListed, LocalStore } from './store';

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;
type InboxPage = NonNullable<Awaited<ReturnType<typeof readInbox>>['data']>;
type Search = 'running' | 'found' | 'missing' | 'failed';

export interface ThreadStatus {
  /** Why the last load failed. What was loaded before stays. */
  problem: Problem | null;
  older: 'idle' | 'loading' | 'failed';
  /** The last seq when the server answered for the first time since it was opened; null until then. */
  openedAt: number | null;
}

/** What is not in the store, because it is about this tab and this moment. */
export interface EngineStatus {
  inboxProblem: Problem | null;
  isLoadingMore: boolean;
  /** Where the next page of the list starts; null when there is none. */
  next: string | null;
  /** How far down the list was read by this tab; undefined until the server has answered. */
  until: Place | null | undefined;
  /** The addresses that were looked for below the list. */
  searches: ReadonlyMap<string, Search>;
  /**
   * Conversations that the server leaves out of the list although this user may read them, with their last seq then. A
   * new message brings them back.
   */
  unlisted: ReadonlyMap<string, number>;
  threads: ReadonlyMap<string, ThreadStatus>;
}

const IDLE: ThreadStatus = { problem: null, older: 'idle', openedAt: null };

/** ASSUMPTION (realtime-protocol §7): messages that overtake each other arrive within this time. */
const GAP_PAUSE = 300;

/**
 * The sync engine of one account in one tab (ADR-0018): the only place that writes to the local store. It reads over REST,
 * applies the events of the WebSocket and sends what waits in the queue. Several tabs may run one each: every change is a
 * transaction that can be repeated, and only one tab at a time sends for a conversation.
 */
export function createEngine(userId: string) {
  const store = new LocalStore(userId);
  let status: EngineStatus = {
    until: undefined,
    unlisted: new Map(),
    inboxProblem: null,
    isLoadingMore: false,
    next: null,
    searches: new Map(),
    threads: new Map(),
  };
  let isStopped = false;
  let pages = 1;
  const listeners = new Set<() => void>();
  /** One piece of work after the other for each key, or an older answer could end after a newer one. */
  const chains = new Map<string, Promise<void>>();
  const openThreads = new Map<string, number>();
  const gaps = new Map<string, ReturnType<typeof setTimeout>>();
  const delivering = new Set<string>();
  const askedAgain = new Set<string>();
  let queuedLoad: Promise<void> | null = null;
  /** How to end each pause, and whether the server has asked for it. */
  const pauses = new Map<() => void, boolean>();

  /** Asked before every request: it would carry the token of whoever is signed in by then. */
  function isActive() {
    const now = session.current();
    return !isStopped && now.status === 'signedIn' && now.user.id === userId;
  }

  function change(next: Partial<EngineStatus>) {
    if (isStopped) return;
    status = { ...status, ...next };
    for (const listener of listeners) listener();
  }

  function changeThread(id: string, next: Partial<ThreadStatus>) {
    const now = status.threads.get(id) ?? IDLE;
    change({ threads: new Map(status.threads).set(id, { ...now, ...next }) });
  }

  function inTurn(key: string, work: () => Promise<void>, onError: () => void) {
    const next = (chains.get(key) ?? Promise.resolve()).then(work).catch(() => {
      // The answer cannot be read, or the browser does not store it. After signing out nothing is stored on purpose.
      if (isActive()) onError();
    });
    chains.set(key, next);
    return next;
  }

  const unknown: Problem = { code: 'unknown' };

  // The list of conversations

  const inInboxTurn = (work: () => Promise<void>) =>
    inTurn('inbox', work, () => {
      change({ inboxProblem: unknown });
    });

  /** Reads all pages that are on screen again. Several requests while another one is running lead to one load. */
  const loadInbox = () => (queuedLoad ??= inInboxTurn(readList));

  async function readList() {
    queuedLoad = null;
    const before = new Map(
      (await store.conversations.toArray()).map(({ id, head }) => [id, head.last_seq]),
    );
    if (!isActive()) return;
    const found = new Map<string, Conversation>();
    let next: string | null = null;
    let until: Conversation | undefined;
    for (let page = 0; page < pages; page++) {
      const { data, problem }: Result<InboxPage> = await readInbox(next);
      if (!isActive()) return;
      if (problem !== null) {
        change({ inboxProblem: problem });
        return;
      }
      // One that moves up between two requests comes twice.
      for (const item of data.items) if (!found.has(item.id)) found.set(item.id, item);
      until = data.items.at(-1) ?? until;
      next = data.next_cursor ?? null;
      if (next === null) break;
    }
    const end = next === null ? null : (until ?? null);
    readDropped(await store.putInbox([...found.values()], end));
    const hadProblem = status.inboxProblem !== null;
    // The server answers again, so searches that failed may start again. Not after every load: a page that always fails
    // would be asked for with every poll.
    const searches = hadProblem
      ? new Map([...status.searches].filter(([, search]) => search !== 'failed'))
      : status.searches;
    change({ until: end, inboxProblem: null, next, searches });
    if (hadProblem) wake();

    const missing = (await store.conversations.toArray()).filter(
      (each) =>
        !found.has(each.id) && isListed(each, end) && before.get(each.id) === each.head.last_seq,
    );
    await checkMissing(missing);
  }

  /**
   * Conversations that should be on the pages, but are not. `404` for their messages: nobody has access any more (BR-007).
   * Otherwise one with new messages has only moved between two pages, and the others are not in this list.
   */
  async function checkMissing(missing: Conversation[]) {
    const unlisted = new Map<string, number>();
    for (const { id, head } of missing) {
      if (status.unlisted.get(id) !== head.last_seq) {
        const { data, problem } = await readMessagesBefore(id);
        if (!isActive()) return;
        if (problem?.code === 'not_found') {
          await store.forget(id);
          change({ searches: new Map(status.searches).set(id, 'missing') });
        }
        if (data === null || (data.head?.last_seq ?? 0) > head.last_seq) continue;
      }
      unlisted.set(id, head.last_seq);
    }
    if (unlisted.size > 0 || status.unlisted.size > 0) change({ unlisted });
  }

  /** Their messages belonged to a membership that is over. */
  function readDropped(ids: string[]) {
    for (const id of ids) if (openThreads.has(id)) void readThread(id);
  }

  /** Adds one page to the list, also when it is asked for twice. */
  async function loadMore() {
    if (status.isLoadingMore) return;
    change({ isLoadingMore: true });
    await inInboxTurn(async () => {
      if (status.next === null) return;
      const { data, problem } = await readInbox(status.next);
      if (!isActive()) return;
      if (problem !== null) {
        change({ inboxProblem: problem });
        return;
      }
      const next = data.next_cursor ?? null;
      const end = next === null ? null : (data.items.at(-1) ?? status.until ?? null);
      readDropped(await store.putInbox(data.items, end));
      change({ next, until: end, inboxProblem: null });
      pages++;
    });
    change({ isLoadingMore: false });
  }

  /**
   * Looks for a conversation on the pages below the list. They do not become part of the list, or every later load would
   * read them again. A search that has reached the end does not start again.
   */
  async function find(id: string) {
    if (status.searches.get(id) === 'running') return;
    const result = (search: Search) => {
      change({ searches: new Map(status.searches).set(id, search) });
    };
    result('running');
    try {
      let { next } = status;
      while (next !== null && (await store.conversations.get(id)) === undefined) {
        if (!isActive()) return;
        const { data, problem }: Result<InboxPage> = await readInbox(next);
        if (!isActive()) return;
        if (problem !== null) {
          result('failed');
          return;
        }
        readDropped(await store.putConversations(data.items));
        next = data.next_cursor ?? null;
      }
      result((await store.conversations.get(id)) === undefined ? 'missing' : 'found');
    } catch {
      result('failed'); // The answer cannot be read.
    }
  }

  /** Opens the 1-1 with this person, also when it is new. */
  async function open(personId: string): Promise<Result<Conversation>> {
    const result = await openDirect(personId);
    if (result.data === null || !isActive()) return result;
    try {
      readDropped(await store.putConversations([result.data]));
      return result;
    } catch {
      return { data: null, problem: unknown }; // The browser does not store it, so it could not be shown.
    }
  }

  // The messages of a conversation

  /** Reads what is new, or the newest page the first time. */
  const readThread = (id: string) =>
    inTurn(
      id,
      async () => {
        let isRepeated = false;
        for (;;) {
          const held = await store.sync_state.get(id);
          if (!isActive()) return;
          const { data, problem } = await (held === undefined
            ? readMessagesBefore(id)
            : readMessagesAfter(id, held.last));
          if (!isActive()) return;
          if (problem !== null) {
            changeThread(id, { problem });
            // The list knows whether there is really no access any more. Only then is anything deleted.
            if (problem.code === 'not_found') void loadInbox();
            return;
          }
          const missingAfter =
            held === undefined
              ? await store.putNewest(id, data)
              : await store.putMessages(id, data.items, data);
          const now = await store.sync_state.get(id);
          if (now === undefined && !isRepeated) {
            isRepeated = true; // The page belongs to a membership that is over; the next one does not.
            continue;
          }
          // An answer that brings nothing must not be asked for again and again.
          const isStuck = held !== undefined && now?.last === held.last;
          if (isStuck || (missingAfter === null && !(held && data.has_more_after))) break;
        }
        const { openedAt } = status.threads.get(id) ?? IDLE;
        const last = (await store.sync_state.get(id))?.last ?? null;
        changeThread(id, { problem: null, openedAt: openedAt ?? last });
      },
      () => {
        changeThread(id, { problem: unknown });
      },
    );

  /** Reads the page before `first`, unless there is one already. */
  async function loadOlder(id: string, first: number) {
    if ((status.threads.get(id) ?? IDLE).older === 'loading') return;
    changeThread(id, { older: 'loading' });
    let isRead = false;
    try {
      if ((await store.sync_state.get(id))?.first !== first) {
        isRead = true;
      } else if (isActive()) {
        const { data } = await readMessagesBefore(id, first);
        isRead = data !== null && isActive() && (await store.putOlder(id, data));
      }
    } catch {
      // The answer cannot be read.
    }
    changeThread(id, { older: isRead ? 'idle' : 'failed' });
  }

  /** Keeps the messages of a conversation current while it is on screen. Returns how to stop. */
  function openThread(id: string) {
    if (!openThreads.has(id)) changeThread(id, { openedAt: null });
    openThreads.set(id, (openThreads.get(id) ?? 0) + 1);
    void readThread(id);
    return () => {
      const count = (openThreads.get(id) ?? 1) - 1;
      if (count === 0) openThreads.delete(id);
      else openThreads.set(id, count);
    };
  }

  // The queue (FR-050)

  /** Stores the message first, so that it survives whatever happens next. Throws when that is not possible. */
  async function send(id: string, text: string) {
    await store.pending_messages.add({
      client_msg_id: crypto.randomUUID(),
      conversation_id: id,
      text,
      written_at: new Date().toISOString(),
      attempts: 0,
      problem: null,
      isRefused: false,
    });
    void deliver(id);
  }

  /** The same message again, at the user's request. If the server has it already, it answers with that one. */
  async function retry(clientMsgId: string) {
    const pending = await store.pending_messages.get({ client_msg_id: clientMsgId });
    if (pending?.order === undefined) return;
    await store.pending_messages.update(pending.order, {
      attempts: 0,
      problem: null,
      isRefused: false,
    });
    wake(true);
    void deliver(pending.conversation_id);
  }

  /** Only one that the server does not have for sure: any other one may be with the others already. */
  async function discard(clientMsgId: string) {
    await store.pending_messages
      .where('client_msg_id')
      .equals(clientMsgId)
      .filter(({ problem }) => problem !== null && !isUncertain(problem))
      .delete();
    wake(); // The next one does not have to wait for it any more.
  }

  /**
   * Sends what waits in one conversation, one after the other in the order in which it was written. The lock is there for
   * the other tabs: whoever has it sends for all of them, and when that tab closes, the next one goes on.
   */
  async function deliver(id: string) {
    if (delivering.has(id)) {
      askedAgain.add(id);
      return;
    }
    delivering.add(id);
    try {
      await navigator.locks.request(`chat-core.send.${userId}.${id}`, async () => {
        while (isActive() && (await sendNext(id)));
      });
    } catch {
      // The store was closed: the user has signed out.
    }
    delivering.delete(id);
    if (askedAgain.delete(id) && isActive()) void deliver(id);
  }

  /** False when nothing waits any more. */
  async function sendNext(id: string): Promise<boolean> {
    const [next] = await store.pending_messages
      .where('conversation_id')
      .equals(id)
      .filter(({ isRefused }) => !isRefused)
      .sortBy('order');
    if (next?.order === undefined) return false;
    // While it is on its way nobody may delete it.
    if (next.problem !== null) await store.pending_messages.update(next.order, { problem: null });
    if (!isActive()) return false;
    const { data, problem } = await sendMessage(id, {
      client_msg_id: next.client_msg_id,
      type: 'text',
      content: [{ type: 'text', text: next.text }],
    });
    if (!isActive()) return false;
    if (problem === null) {
      // With its own ID in any case, or it would be sent for ever.
      const stored = { ...data, client_msg_id: next.client_msg_id };
      if ((await store.putMessages(id, [stored])) !== null) void readThread(id);
      return true;
    }
    if (isTemporary(problem)) {
      const attempts = next.attempts + 1;
      await store.pending_messages.update(next.order, { attempts, problem });
      await pause(pauseBefore(attempts, problem, Math.random()), problem.code === 'rate_limited');
    } else {
      await store.pending_messages.update(next.order, { problem, isRefused: true });
    }
    return true;
  }

  function pause(milliseconds: number, isAskedFor: boolean) {
    return new Promise<void>((resolve) => {
      const end = () => {
        clearTimeout(timer);
        pauses.delete(end);
        resolve();
      };
      const timer = setTimeout(end, milliseconds);
      pauses.set(end, isAskedFor);
    });
  }

  /** The server can be reached again, so nobody has to wait any more. `isByUser`: also not when it has asked for it. */
  function wake(isByUser = false) {
    for (const [end, isAskedFor] of [...pauses]) if (isByUser || !isAskedFor) end();
  }

  async function deliverAll() {
    const waiting = await store.pending_messages.toArray();
    for (const id of new Set(waiting.map(({ conversation_id: conversation }) => conversation))) {
      void deliver(id);
    }
  }

  // Events (realtime-protocol §6, §7)

  const socket = createSocket({
    isActive,
    onOpen: () => {
      wake();
      void refresh(); // Whatever came before the connection is not an event.
    },
    onFrame: (frame) => {
      apply(frame).catch(() => {
        // Not as in the contract, or signed out meanwhile. The next load brings the state of the server.
      });
    },
    onSessionEnd: () => {
      void session.refresh(); // The server says itself that the session has ended; the socket alone does not decide it.
    },
  });

  async function apply({ type, data }: ServerFrame) {
    if (!isActive()) return;
    switch (type) {
      case 'message.new':
      case 'message.updated': {
        const message = data.message as Message;
        const id = message.conversation_id;
        const isKnown = (await store.conversations.get(id)) !== undefined;
        const missingAfter = await store.putMessages(id, [message]);
        if (!isKnown) await loadInbox();
        if (missingAfter !== null) fillSoon(id);
        break;
      }
      case 'conversation.updated':
      case 'membership.changed': {
        const conversation = data.conversation as Conversation | undefined;
        if (conversation != null) {
          readDropped(await store.putConversations([conversation]));
        } else if (type === 'membership.changed' && typeof data.conversation_id === 'string') {
          await store.forget(data.conversation_id);
          change({ searches: new Map(status.searches).set(data.conversation_id, 'missing') });
        }
        break;
      }
      case 'resync_required':
        await refresh();
        break;
      default: // Unknown frames are ignored (ADR-0016).
    }
  }

  /** Messages may overtake each other by a little, so not at once. */
  function fillSoon(id: string) {
    if (gaps.has(id)) return;
    const timer = setTimeout(() => {
      gaps.delete(id);
      void readThread(id);
    }, GAP_PAUSE);
    gaps.set(id, timer);
  }

  /** Everything on screen, as the server has it now. */
  const refresh = async () => {
    await Promise.all([loadInbox(), ...[...openThreads.keys()].map(readThread)]);
  };

  const onOnline = () => {
    wake();
  };

  return {
    userId,
    store,
    isActive,
    /** What is written but not sent yet in each conversation, until the page is closed. */
    drafts: new Map<string, string>(),
    current: () => status,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
    refresh,
    loadInbox,
    loadMore,
    find,
    open,
    openThread,
    readThread,
    loadOlder,
    send,
    retry,
    discard,
    /** Whether events arrive, so that nobody has to ask every 15 s. */
    isLive: socket.isOpen,
    connect: socket.connect,
    /** Goes on with what earlier visits have left. Returns how to stop. */
    start() {
      isStopped = false;
      void deleteStores(userId).catch(() => undefined);
      void deliverAll().catch(() => undefined);
      addEventListener('online', onOnline);
      return () => {
        isStopped = true;
        removeEventListener('online', onOnline);
        for (const timer of gaps.values()) clearTimeout(timer);
        gaps.clear();
        socket.close();
        wake(true);
        // React starts everything twice during development: only when it does not come back at once.
        setTimeout(() => {
          if (isStopped) store.close();
        });
      };
    },
  };
}

export type Engine = ReturnType<typeof createEngine>;
