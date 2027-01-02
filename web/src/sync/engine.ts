import { openDirect, readInbox, readReceipts, reportReached } from '../api/conversations';
import type { Schema } from '../api/generated/contract';
import {
  readChanges,
  readMessagesAfter,
  readMessagesAround,
  readMessagesBefore,
  sendMessage,
} from '../api/messages';
import type { Problem, Result } from '../api/problem';
import { session } from '../api/session';
import { isPicture } from '../shared/files';
import type { Preview } from '../shared/preview';
import { canTakeTurns, hasChannels, openChannel } from '../shared/tabs';
import { createAudience } from './audience';
import { isPageOld, type Place } from './core/conversations';
import { isHeld, type Held } from './core/messages';
import { applyReceipt, applySummary } from './core/receipts';
import { isTemporary, isUncertain, pauseBefore } from './core/retry';
import { createPresence, PRESENCE, type PresenceNews } from './presence';
import { createReports } from './reports';
import { createSocket, RECEIPTS, type ServerFrame } from './socket';
import {
  deleteStores,
  isListed,
  isStoreAsleep,
  letStoreSleep,
  LocalStore,
  readStoreAgain,
  wakeStore,
  type FileContent,
  type Page,
  type Pending,
  type PendingFile,
} from './store';
import { createTurns, type TurnNews } from './turns';
import { createUploads } from './uploads';
import { createVisibility } from './visibility';

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;
type InboxPage = NonNullable<Awaited<ReturnType<typeof readInbox>>['data']>;
type Search = 'running' | 'found' | 'missing' | 'failed';

export interface ThreadStatus {
  /** Why the last load failed. What was loaded before stays. */
  problem: Problem | null;
  older: 'idle' | 'loading' | 'failed';
  /** The messages after a part that is not joined with the newest ones. */
  newer: 'idle' | 'loading' | 'failed';
  /** The messages where the user stopped reading, when they are not stored. Without them there is no `visit`. */
  line: 'idle' | 'loading' | 'failed';
  /** The last seq when the server answered for the first time since it was opened; null until then. */
  openedAt: number | null;
  /**
   * The messages after `after` up to `until` were new when the user came to the conversation, or back to the page. Stays
   * until the conversation is left (design.md §3).
   */
  unread: { after: number; until: number } | null;
  /** Null until something is known about where to begin: nothing on screen counts as read before. */
  visit: Visit | null;
}

/** Where somebody begins who comes to a conversation, or back to the page. */
export interface Visit {
  number: number;
  /** The messages after this one are new, and the first of them is stored. Null: at the end. */
  start: number | null;
  /** There is a gap between that one and the newest messages. */
  isApart: boolean;
  /** The user has chosen another place meanwhile, so it is not taken from them. */
  isTaken: boolean;
  /** Other messages have taken the place of those on screen, so no place among them is worth keeping. */
  isAnew: boolean;
  /** The first sync is over, so it does not change any more: another device may have read something meanwhile. */
  isSettled: boolean;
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
  /** Files on their way, in this tab or another one: how much has arrived, from 0 to 1, by `client_msg_id`. */
  uploads: ReadonlyMap<string, number>;
  /** The server no longer speaks with this version of the client; loading the page again brings the new one (4009). */
  isOutdated: boolean;
}

/** Somebody has come to a conversation, or back to the page. */
interface Arrival {
  visit: number;
  /** What they had read before the new messages; null while there are none. */
  after: number | null;
  /** The messages that were missing are here. */
  isSynced: boolean;
  /** Before a later load of the list has ended, nobody knows what another device has read meanwhile. */
  list: number;
  /** What was on screen until then. */
  shown: number;
  /** What this tab has counted as read since then. */
  read: number;
  isSettled: boolean;
  isTaken: boolean;
  /** That other place is the end, which is there whatever happens to the messages. */
  isEndChosen: boolean;
  /** What was on screen is not stored any more, so that place cannot be kept. */
  isReplaced: boolean;
}

const IDLE: ThreadStatus = {
  problem: null,
  older: 'idle',
  newer: 'idle',
  line: 'idle',
  openedAt: null,
  unread: null,
  visit: null,
};

/** ASSUMPTION (realtime-protocol §7): messages that overtake each other arrive within this time. */
const GAP_PAUSE = 300;
/** ADR-0009 §1, ASSUMPTION: far longer than any transaction takes that was open during the last sync. */
const MARGIN = 5 * 60_000;
/** FR-072: of more missing messages only the newest are read, and the others when somebody scrolls up to them. */
const MOST_MISSING = 1_000;
/** ASSUMPTION: so many frames are one change of the store at most, or what the user does would wait too long for its turn. */
const MOST_AT_ONCE = 100;
/** ASSUMPTION: of more frames that wait to be stored a full sync costs less, and the memory has a limit. */
const MOST_WAITING = 2_000;

/** ASSUMPTION: a form can expire, or a file be deleted, while it waits. More often than that it is something else. */
const MOST_UPLOADS = 3;

/** A file that somebody wants to send. */
export type Draft = Omit<PendingFile, 'id'> & FileContent;

interface Arrived {
  frame: ServerFrame;
  /** Of the connection that has brought it. */
  epoch: number | undefined;
  /** The requests that had begun by then: their answers may be older than the frame. */
  asked: number;
}
/** ASSUMPTION: how often the tab with the connection finds out which of the others are still there. */
const ROUND = 30_000;

/** The connection of this browser, whichever tab has it. */
interface Connection {
  /** Another one for each WebSocket; null while there is none. */
  id: string | null;
  hasPresence: boolean;
  epoch: number | undefined;
}
const NO_CONNECTION: Connection = { id: null, hasPresence: false, epoch: undefined };

/** What the tabs of one account tell each other. Never a message or a token: the store has the messages. */
type News =
  | TurnNews
  /** The user does not want to wait any more. */
  | { type: 'wake' }
  /** How much of a file has arrived, from 0 to 1; null when nothing of it is on its way any more. */
  | { type: 'upload'; key: string; part: number | null }
  /** Somebody looks at another tab. */
  | { type: 'look' }
  /** Something waits to be sent. All tabs get in line, so whoever is left sends it when the others are gone. */
  | { type: 'queued'; id: string }
  /** A new tab asks what there is. */
  | { type: 'hello' }
  | { type: 'connection'; connection: Connection }
  /** The tab with the connection asks who is there: whom they want to see, and whether they are visible. */
  | { type: 'who' }
  | { type: 'visible'; tab: string; isVisible: boolean }
  | { type: 'watch'; tab: string; people: string[] }
  | { type: 'presence'; news: PresenceNews }
  /** The store has another epoch now, and what the tabs have in memory is from before (RB-07). */
  | { type: 'epoch'; epoch: number }
  /** Messages were deleted, or receipts are not complete: a tab that shows them reads them again. */
  | { type: 'dropped'; ids: string[] }
  /** Nobody has access to this conversation any more (BR-007). */
  | { type: 'gone'; id: string }
  | { type: 'receipts'; id: string };

/** What to do once a change is stored, by its subject: only once for all frames that ask for the same. */
type Then = Map<string, () => unknown>;

/**
 * The sync engine of one account in one tab (ADR-0018): the only place that writes to the local store. It reads over REST,
 * applies the events of the WebSocket and sends what waits in the queue. Several tabs may run one each: every change is a
 * transaction that can be repeated, and only one tab at a time sends for a conversation. One of them has the connection
 * and stores the events for all; the others read only what their own screen needs.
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
    uploads: new Map(),
    isOutdated: false,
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
  /**
   * Open conversations that the user has just come to, or back to the page with. What they had read then is `after`, once
   * there was something new. Ends when a sync has brought what was missing, and all of it was read.
   */
  const arrivals = new Map<string, Arrival>();
  let visits = 0;
  /** Loads of the list that have begun, and the last one that has ended. */
  let listsBegun = 0;
  let listsEnded = 0;
  /** Requests for the messages at a line, by conversation and place. */
  const lines = new Map<string, Promise<boolean>>();
  const receiptsQueued = new Set<string>();
  /** Open conversations whose receipts could not be read. */
  const receiptsFailed = new Set<string>();
  /** When conversations were deleted, so that an answer to an earlier request does not bring them back. */
  const forgotten = new Map<string, number>();
  let requests = 0;
  const tab = crypto.randomUUID();
  /** The other tabs of this account. */
  let tabs: BroadcastChannel | null = null;
  const tell = (news: News) => tabs?.postMessage(news);
  let turns = createTurns(tell);
  /** The connection is the turn of this tab; the function gives it up for good. */
  let endLead: (() => void) | null = null;
  let isInLine = false;
  /** What the tab with the connection has said last; undefined before that. */
  let shared: Connection | undefined;
  let queuedLoad: Promise<void> | null = null;
  let lastSync = 0;
  /** Everything was deleted: the open conversations are read as soon as the list has brought them back. */
  let mustReadOpen = false;
  /** A conversation answers 404. Only the whole list tells whether it is gone (BR-007). */
  let mustReadAll = false;
  let epochSeen: number | undefined;
  let epochOfSocket: number | undefined;
  /** Frames that are not stored yet. */
  const backlog: Arrived[] = [];
  let isApplying = false;
  /** Ends when none of them waits any more. */
  let applied = Promise.resolve();
  /** There may be something that is not here yet: no sync has got to its end since the last question. */
  let isBehind = true;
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

  /** Which of the conversations in an answer count; the returned function is called when it is here. */
  function beforeRequest() {
    const number = ++requests;
    return (items: Conversation[]) => items.filter(({ id }) => (forgotten.get(id) ?? 0) < number);
  }

  /** Nobody has access any more, so nothing of the conversation may stay (BR-007). */
  async function forget(id: string) {
    forgotten.set(id, requests);
    await store.forget(id);
    sayGone(id);
  }
  const sayGone = (id: string) => {
    tell({ type: 'gone', id });
    sayGoneHere(id);
  };
  const sayGoneHere = (id: string) => {
    change({ searches: new Map(status.searches).set(id, 'missing') });
  };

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
  const loadInbox = () =>
    (queuedLoad ??= inInboxTurn(async () => {
      const number = ++listsBegun;
      try {
        await readList();
      } finally {
        listsEnded = number;
      }
    }).then(readShown));

  async function readList() {
    queuedLoad = null;
    let before = await readKnown();
    const held = await store.sync_state.toCollection().primaryKeys();
    const isAllAsked = mustReadAll;
    mustReadAll = false;
    const syncedAt = (await store.inbox.get('inbox'))?.syncedAt;
    const since = syncedAt && new Date(Date.parse(syncedAt) - MARGIN).toISOString();
    if (!isActive()) return;
    const stillThere = beforeRequest();
    const found = new Map<string, Conversation>();
    /** Below the pages on screen: only read as far as something may have changed since the last sync. */
    const below = new Map<string, Conversation>();
    let next: string | null = null;
    let cursor: string | null = null;
    let until: Conversation | undefined;
    let startedAt: string | undefined;
    for (let page = 0; ; page++) {
      const { data, problem }: Result<InboxPage> = await readInbox(cursor);
      if (!isActive()) return;
      if (problem !== null) {
        mustReadAll ||= isAllAsked;
        change({ inboxProblem: problem });
        return;
      }
      if (page === 0) {
        startedAt = data.server_time;
        if (await adoptEpoch(data.data_epoch)) before = new Map();
        if (!isActive()) return;
      }
      cursor = data.next_cursor ?? null;
      // One that moves up between two requests comes twice.
      const isOnScreen = page < pages;
      const read = found.size + below.size;
      for (const item of data.items) {
        if (!found.has(item.id) && !below.has(item.id))
          (isOnScreen ? found : below).set(item.id, item);
      }
      if (isOnScreen) {
        until = data.items.at(-1) ?? until;
        next = cursor;
      }
      // A page below that brings nothing would be followed by others like it.
      if (cursor === null || (!isOnScreen && found.size + below.size === read)) break;
      // An earlier version of this client did not note when it has synced. Then all whose messages are here are looked for,
      // once: without the time of the server it would be every time.
      const isDone = since
        ? isPageOld(data.items, before, since)
        : startedAt === undefined || held.every((id) => found.has(id) || below.has(id));
      if (page + 1 >= pages && isDone && !isAllAsked) break;
    }
    const end = next === null ? null : (until ?? null);
    readDropped(await store.putInbox(stillThere([...found.values()]), end));
    readDropped(await store.putConversations(stillThere([...below.values()])));
    if (startedAt !== undefined) await store.setSynced(startedAt);
    if (mustReadOpen) {
      mustReadOpen = false;
      readDroppedHere([...openThreads.keys()]);
    }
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
        !found.has(each.id) &&
        !below.has(each.id) &&
        // After the whole list also those below what is on screen.
        (cursor === null || isListed(each, end)) &&
        before.get(each.id)?.head.last_seq === each.head.last_seq,
    );
    await checkMissing(missing);
    await reportArrived([...found.keys(), ...below.keys()], new Map([...found, ...below]));
  }

  const readKnown = async () =>
    new Map((await store.conversations.toArray()).map((each) => [each.id, each]));

  /** True when the server was restored from a backup and everything has to be read again. */
  async function adoptEpoch(epoch: unknown) {
    if (typeof epoch !== 'number') return false;
    const wasEmptied = await store.adoptEpoch(epoch);
    // Another tab may have done it. What this one knows is just as old.
    const isOther = epochSeen !== undefined && epochSeen !== epoch;
    epochSeen = epoch;
    if (wasEmptied) tell({ type: 'epoch', epoch });
    if (!wasEmptied && !isOther) return false;
    change({ unlisted: new Map(), searches: new Map(), threads: new Map() });
    for (const id of openThreads.keys()) arrive(id, 0);
    reports.forget();
    mustReadOpen = true;
    return true;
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
          await forget(id);
        }
        if (data === null || (data.head?.last_seq ?? 0) > head.last_seq) continue;
      }
      unlisted.set(id, head.last_seq);
    }
    if (unlisted.size > 0 || status.unlisted.size > 0) change({ unlisted });
  }

  /** Their messages belonged to a membership that is over. */
  function readDropped(ids: string[]) {
    if (ids.length > 0) tell({ type: 'dropped', ids });
    readDroppedHere(ids);
  }
  function readDroppedHere(ids: string[]) {
    for (const id of ids) if (openThreads.has(id)) void readThread(id).then(() => loadReceipts(id));
  }

  /** Adds one page to the list, also when it is asked for twice. */
  async function loadMore() {
    if (status.isLoadingMore) return;
    change({ isLoadingMore: true });
    await inInboxTurn(async () => {
      if (status.next === null) return;
      const stillThere = beforeRequest();
      const { data, problem } = await readInbox(status.next);
      if (!isActive()) return;
      if (problem !== null) {
        change({ inboxProblem: problem });
        return;
      }
      const next = data.next_cursor ?? null;
      const end = next === null ? null : (data.items.at(-1) ?? status.until ?? null);
      readDropped(await store.putInbox(stillThere(data.items), end));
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
        const stillThere = beforeRequest();
        const { data, problem }: Result<InboxPage> = await readInbox(next);
        if (!isActive()) return;
        if (problem !== null) {
          result('failed');
          return;
        }
        readDropped(await store.putConversations(stillThere(data.items)));
        next = data.next_cursor ?? null;
      }
      result((await store.conversations.get(id)) === undefined ? 'missing' : 'found');
    } catch {
      result('failed'); // The answer cannot be read.
    }
  }

  /** Stores what the server has answered about a conversation. Returns why it could not. */
  async function takeOver(conversation: Conversation): Promise<Problem | null> {
    if (!isActive()) return null;
    try {
      readDropped(await store.putConversations([conversation]));
      return null;
    } catch {
      return unknown;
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
        let arrival = arrivals.get(id);
        let changedUntil: number;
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
            if (problem.code === 'not_found') {
              mustReadAll = true;
              void loadInbox();
            }
            return;
          }
          // Not the largest of all answers: after a restore from a backup the number may be smaller (RB-07).
          changedUntil = data.head?.last_mod_seq ?? 0;
          if (held !== undefined && (await lastSeqOf(id, data)) - held.last > MOST_MISSING) {
            const newest = await readMessagesBefore(id);
            if (!isActive()) return;
            if (newest.problem !== null) {
              changeThread(id, { problem: newest.problem });
              return;
            }
            const isOpen = openThreads.has(id);
            const line = isOpen ? await readLine(id, newest.data) : { data: null, problem: null };
            if (!isActive()) return;
            // What was here stays until the next attempt: without the line everything would count as read.
            if (line.problem !== null) {
              changeThread(id, { problem: line.problem });
              return;
            }
            // Nothing counts as read before the new place is known.
            if (isOpen) arriveAgain(id);
            arrival = arrivals.get(id);
            await store.startOver(id, newest.data, line.data);
            if (isOpen) await place(id, false);
            void loadReceipts(id);
            continue;
          }
          const missing =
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
          if (isStuck || (missing.after === null && !(held && data.has_more_after))) break;
        }
        // Before the question, so that nothing is skipped that comes in between.
        const conversation = await store.conversations.get(id);
        const known = conversation?.head.last_mod_seq ?? 0;
        // Former members are not told how many changes there are: they ask until there are no more (BR-008).
        const isClosed = conversation?.me.left_at_seq != null;
        const failure = await readChangesUntil(id, Math.max(changedUntil, known), isClosed);
        if (!isActive()) return;
        if (failure !== null) {
          changeThread(id, { problem: failure });
          return;
        }
        const { openedAt } = status.threads.get(id) ?? IDLE;
        const last = (await store.sync_state.get(id))?.last ?? null;
        changeThread(id, { problem: null, openedAt: openedAt ?? last });
        if (arrivals.get(id) === arrival) endArrival(id);
        await reportArrived([id]);
        await checkReceipts(id);
      },
      () => {
        changeThread(id, { problem: unknown });
      },
    ).then(async () => {
      // Whatever has failed: what is stored can be read.
      if (!openThreads.has(id) || status.threads.get(id)?.visit != null) return;
      await place(id, false);
      // The messages at the line may have come only with this attempt, after the sync was over.
      if (arrivals.get(id)?.isSynced && status.threads.get(id)?.visit != null) endArrival(id);
    });

  /** The server names no head to former members; the list has it. */
  const lastSeqOf = async (id: string, { head }: Page) =>
    head?.last_seq ?? (await store.conversations.get(id))?.head.last_seq ?? 0;

  /** Edits, recalls and reactions of messages that are here already. Returns why it could not read them all. */
  async function readChangesUntil(
    id: string,
    until: number,
    isClosed: boolean,
  ): Promise<Problem | null> {
    for (;;) {
      const held = await store.sync_state.get(id);
      const after = held?.lastModSeq ?? 0;
      if (held === undefined || !isActive() || (after >= until && !isClosed)) return null;
      const { data, problem } = await readChanges(id, after);
      if (problem !== null || !isActive()) return problem;
      // An answer that brings nothing must not be asked for again and again.
      const isLast = !data.has_more || data.items.length === 0;
      const missing = await store.putChanges(id, data.items, {
        after,
        until: isLast ? until : 0,
        isClosed: isLast && isClosed,
      });
      // One of them may be newer than the messages that were read before.
      if (missing.isSummaryUnsure) soon('the list', loadInbox);
      if (missing.after !== null) soon(id, () => readThread(id));
      if (isLast) return null;
    }
  }

  /** The messages around the place where the user stopped reading, unless they are in this page or in the next ones. */
  async function readLine(id: string, newest: Page): Promise<Result<Page | null>> {
    const there = await store.placeOf(id);
    const first = Math.min(...newest.items.map(({ seq }) => seq));
    if (there === null || there.read + 1 >= first) return { data: null, problem: null };
    return readMessagesAround(id, there.read + 1);
  }

  /** Reads one page of older messages, unless it is not missing any more. False when that is not possible. */
  async function loadPage(
    id: string,
    isMissing: (held: Held) => boolean,
    read: () => Promise<Result<Page>>,
    asked: Parameters<typeof store.putPage>[3] = {},
  ) {
    try {
      // Again when a change came in between, but not for ever.
      for (let attempt = 0; attempt < 3; attempt++) {
        const held = await store.sync_state.get(id);
        if (held === undefined || !isMissing(held)) return true;
        if (!isActive()) return false;
        const epoch = await store.epoch();
        const { data } = await read();
        if (data === null || !isActive()) return false;
        // After a restore from a backup the same numbers belong to other messages (RB-07).
        if (epoch !== undefined && epoch !== (await store.epoch())) return false;
        if (await store.putPage(id, data, held.lastModSeq ?? 0, asked)) return true;
      }
    } catch {
      // The answer cannot be read.
    }
    return false;
  }

  /** Reads the page before `first`, the beginning of one of the two parts, unless there is one already. */
  async function loadOlder(id: string, first: number) {
    if ((status.threads.get(id) ?? IDLE).older === 'loading') return;
    changeThread(id, { older: 'loading' });
    const isRead = await loadPage(
      id,
      (held) => held.first === first || held.apart?.first === first,
      () => readMessagesBefore(id, first),
      { before: first },
    );
    changeThread(id, { older: isRead ? 'idle' : 'failed' });
  }

  /** Reads the page after `last`, the end of the part that is apart. It joins the newest messages once it reaches them. */
  async function loadNewer(id: string, last: number) {
    if ((status.threads.get(id) ?? IDLE).newer === 'loading') return;
    changeThread(id, { newer: 'loading' });
    const isRead = await loadPage(
      id,
      (held) => held.apart?.last === last,
      () => readMessagesAfter(id, last),
    );
    changeThread(id, { newer: isRead ? 'idle' : 'failed' });
  }

  /** Reads the messages around the first new one. Several requests at a time for the same ones lead to one. */
  function loadLine(id: string, after: number) {
    const key = `${id} ${String(after)}`;
    const running = lines.get(key);
    if (running !== undefined) return running;
    // An attempt that comes by itself does not take away what says that the last one has failed.
    if ((status.threads.get(id) ?? IDLE).line === 'idle') changeThread(id, { line: 'loading' });
    const request = loadPage(
      id,
      (held) => !isHeld(held, after + 1),
      () => readMessagesAround(id, after + 1),
      { mayStandApart: true },
    ).finally(() => lines.delete(key));
    lines.set(key, request);
    return request;
  }

  /** Keeps the messages of a conversation current while it is on screen. Returns how to stop. */
  function openThread(id: string) {
    const isNew = !openThreads.has(id);
    openThreads.set(id, (openThreads.get(id) ?? 0) + 1);
    if (isNew) {
      changeThread(id, { openedAt: null, unread: null, line: 'idle' });
      arrive(id, 0);
      void place(id, false);
    }
    void readThread(id).then(() => loadReceipts(id));
    return () => {
      const count = (openThreads.get(id) ?? 1) - 1;
      if (count > 0) openThreads.set(id, count);
      else {
        openThreads.delete(id);
        // Or the next visit would begin with the place of this one.
        changeThread(id, { visit: null });
      }
    };
  }

  // What was received and read (FR-060, FR-071)

  const reports = createReports({
    isActive,
    way: () => (!socket.isOpen() ? 'rest' : socket.offers(RECEIPTS) ? 'socket' : 'off'),
    send: (type, data) => {
      socket.send(type, data);
    },
    post: (id, { delivered, read }) => reportReached(id, delivered, read),
  });

  /**
   * Reports the messages that are here and that the server does not know about. `answers`: what it has just said, which can
   * also be less than what was read here, when a report was lost.
   */
  async function reportArrived(ids: string[], answers?: ReadonlyMap<string, Conversation>) {
    for (const [id, { me, arrived }] of await store.arrived(ids)) {
      const answer = answers?.get(id)?.me;
      const known = answer?.joined_at_seq === me.joined_at_seq ? answer : me;
      const read = me.last_read_seq > known.last_read_seq ? me.last_read_seq : 0;
      if (arrived <= known.last_delivered_seq && read === 0) continue;
      reports.report(id, { delivered: arrived, read }, answer !== undefined);
    }
  }

  /** `isReplaced`: other messages take the place of those on screen. */
  function arrive(id: string, list: number, isReplaced = false) {
    const visit = ++visits;
    arrivals.set(id, {
      visit,
      list,
      after: null,
      isSynced: false,
      shown: 0,
      read: 0,
      isSettled: false,
      isTaken: false,
      isEndChosen: false,
      isReplaced,
    });
    changeThread(id, { visit: null });
  }

  function arriveAgain(id: string) {
    const before = arrivals.get(id);
    // A list that is on its way tells what another device has read.
    const isListComing = queuedLoad !== null || listsBegun > listsEnded;
    const list = before?.isSettled === false ? before.list : isListComing ? listsEnded : 0;
    arrive(id, list, true);
    // They have written, or used the button, while the messages were still on their way.
    if (before?.isSettled === false && before.isEndChosen) stay(id, true);
  }

  /** The messages on screen are gone, for example because another tab has started over: the user begins anew. */
  function placeAgain(id: string) {
    if (!openThreads.has(id)) return;
    arriveAgain(id);
    void readThread(id);
  }

  /**
   * The user has scrolled, or was not at the end when they left the page. `isEnd`: they have chosen the end, by its button
   * or by writing.
   */
  function stay(id: string, isEnd = false) {
    const arrival = arrivals.get(id);
    if (arrival === undefined) return;
    const hasPlace = !arrival.isReplaced || status.threads.get(id)?.visit != null;
    if (hasPlace || isEnd) arrival.isTaken = true;
    if (isEnd) arrival.isEndChosen = true;
  }

  /**
   * Says where the user begins: at first with what is stored, and once more, for good, when the first sync is over
   * (`isSettled`).
   */
  async function place(id: string, isSettled: boolean) {
    const arrival = arrivals.get(id);
    if (arrival === undefined) return;
    const isOver = () =>
      arrival.isSettled || (arrivals.get(id) ?? arrival) !== arrival || !openThreads.has(id);
    // Again after the messages at the line were loaded, but not for ever: somebody may read on with another device.
    for (let attempt = 0; ; attempt++) {
      const there = await store.placeOf(id).catch(() => null);
      if (isOver()) return;
      const { visit: number, isTaken, isReplaced: isAnew } = arrival;
      if (there === null) return; // Again when the first messages are here.
      const { read, last, held } = there;
      const isReadElsewhere = read > Math.max(arrival.read, arrival.after ?? 0);
      const unread: Partial<ThreadStatus> = {};
      if (last > read) {
        if (arrival.after === null || isReadElsewhere) arrival.after = read;
        unread.unread = { after: arrival.after, until: last };
      } else if (isReadElsewhere && arrival.after !== null) {
        arrival.after = null;
        unread.unread = null;
      }
      const after = last > read ? arrival.after : null;
      const isApart = after !== null && held.first !== null && after + 1 < held.first;
      const start = after !== null && isHeld(held, after + 1) ? after : null;
      // Newer ones than those that are here come with the sync. Older ones only when they are asked for.
      if (isApart && start === null && !isTaken) {
        if (attempt < 3 && (await loadLine(id, after))) continue;
        // Never at the end instead: everything would count as read.
        if (!isOver()) changeThread(id, { line: 'failed' });
        return;
      }
      arrival.isSettled = isSettled;
      const visit = { number, start, isApart, isSettled, isTaken, isAnew };
      changeThread(id, { ...unread, line: 'idle', visit });
      return;
    }
  }

  /**
   * The user has the messages up to `seq` on screen. Counts only while the conversation is open and the page is visible,
   * and after the list was read: another device may have read them long ago.
   */
  async function markRead(id: string, seq: number) {
    if (!isActive() || !isSeen() || !openThreads.has(id)) return;
    const waiting = arrivals.get(id);
    if (waiting !== undefined && listsEnded <= waiting.list) {
      waiting.shown = Math.max(waiting.shown, seq);
      // One that began before does not count, and it may be why nobody has asked for another (keepFresh).
      if (listsBegun <= waiting.list) void loadInbox();
      return;
    }
    const moved = await store.movePointers(id, { delivered: 0, read: seq });
    if (moved === null) return;
    const [from, to] = [moved.before.me, moved.now.me];
    const last = moved.now.head.last_seq;
    if (to.last_read_seq > from.last_read_seq) {
      // Not when they have left the page while it was stored: that belongs to the time before.
      const arrival = arrivals.get(id) === waiting ? waiting : undefined;
      if (arrival !== undefined) {
        const known = Math.max(from.last_read_seq, from.joined_at_seq);
        const isReadElsewhere = known > Math.max(arrival.read, arrival.after ?? 0);
        arrival.read = to.last_read_seq;
        // What arrives later is not what was new when they came.
        if (!arrival.isSettled) {
          if (arrival.after === null || isReadElsewhere) arrival.after = known;
          changeThread(id, { unread: { after: arrival.after, until: last } });
        }
      }
      reports.report(id, { delivered: to.last_read_seq, read: to.last_read_seq });
    }
    if (arrivals.get(id)?.isSettled && to.last_read_seq >= last) arrivals.delete(id);
  }

  /** The list has been read, or cannot be: what is on screen since then counts now. */
  async function readShown() {
    try {
      for (const [id, { shown, isSynced }] of [...arrivals]) {
        if (shown > 0) await markRead(id, shown);
        if (isSynced) endArrival(id);
      }
    } catch {
      // The store is closed. After signing out that is on purpose.
    }
  }

  /** From now on a message that comes is one that comes before the eyes of the user, unless some wait to be read. */
  function endArrival(id: string) {
    const arrival = arrivals.get(id);
    const isRead = (status.threads.get(id) ?? IDLE).problem === null;
    // After a failure the next sync brings what is new.
    if (arrival === undefined || !isSeen() || !isRead) return;
    arrival.isSynced = true;
    if (listsEnded <= arrival.list) return;
    void place(id, true)
      .then(() => store.arrived([id]))
      .then((all) => {
        const isRead = all.get(id)?.me.unread_count === 0;
        if (isRead && arrival.isSettled && arrivals.get(id) === arrival) arrivals.delete(id);
      })
      .catch(() => undefined);
  }

  /** Reads what the others have received and read, for an open conversation. */
  function loadReceipts(id: string) {
    if (receiptsQueued.has(id)) return Promise.resolve();
    receiptsQueued.add(id);
    return inTurn(
      `receipts ${id}`,
      async () => {
        receiptsQueued.delete(id);
        if (!isActive() || !openThreads.has(id)) return;
        const version = await store.askReceipts(id);
        if (version === null) return;
        const { data, problem } = await readReceipts(id);
        if (!isActive()) return;
        // 404: the feature is off, or there is no access any more, which the list finds out.
        if (problem === null || problem.code === 'not_found') receiptsFailed.delete(id);
        else receiptsFailed.add(id);
        if (data === null) return;
        await store.putReceipts(id, data, version);
        await checkReceipts(id);
      },
      () => {
        receiptsFailed.add(id);
      },
    );
  }

  /** After a change of the members that does not say how far those who are there now have read. */
  async function checkReceipts(id: string) {
    if (await store.areReceiptsOld(id)) askReceiptsSoon(id);
  }
  const askReceiptsSoon = (id: string) => {
    if (openThreads.has(id)) soon(`receipts ${id}`, () => loadReceipts(id));
    // One answer is enough for all.
    else tell({ type: 'receipts', id });
  };

  // The queue (FR-050)

  /**
   * Stores the message first, so that it survives whatever happens next. Throws when that is not possible. Every file is a
   * message of its own: the text is the caption of a single one, and comes after several (design.md §3). Returns their
   * `client_msg_id`, those of the files first.
   */
  async function send(id: string, text: string, files: Draft[] = []) {
    const contents = new Map<string, FileContent>();
    const waiting = (more: Pick<Pending, 'text' | 'file'>): Pending => ({
      client_msg_id: crypto.randomUUID(),
      conversation_id: id,
      written_at: new Date().toISOString(),
      attempts: 0,
      problem: null,
      mayBeStored: false,
      isRefused: false,
      ...more,
    });
    const messages = files.map(({ content, preview, ...file }) => {
      const message = waiting({ text: files.length === 1 ? text : '', file });
      contents.set(message.client_msg_id, { content, ...(preview && { preview }) });
      return message;
    });
    if (files.length !== 1 && text !== '') messages.push(waiting({ text }));
    await store.queue(messages, contents);
    tell({ type: 'queued', id });
    void deliver(id);
    return messages.map(({ client_msg_id: key }) => key);
  }

  /** The same message again, at the user's request. If the server has it already, it answers with that one. */
  async function retry(clientMsgId: string) {
    const pending = await store.pending_messages.get({ client_msg_id: clientMsgId });
    if (pending?.order === undefined) return;
    await store.pending_messages.update(pending.order, {
      attempts: 0,
      refusals: 0,
      problem: null,
      isRefused: false,
    });
    wakeAllTabs();
    tell({ type: 'queued', id: pending.conversation_id });
    void deliver(pending.conversation_id);
  }

  /** One that the server refuses, or does not have for sure: any other one may be with the others already. */
  async function discard(clientMsgId: string) {
    await store.discard(clientMsgId, canDiscard);
    void stopDeletedUploads();
    wakeAllTabs(); // The next one does not have to wait for it any more.
  }

  /**
   * Sends what waits in one conversation, one after the other in the order in which it was written. Only the tab whose turn
   * it is does so, for all of them, and when that tab closes or is frozen, the next one goes on. It begins with the same
   * message, which the server stores only once (ADR-0008), and nobody sends one before the server has the one before it.
   */
  async function deliver(id: string) {
    if (delivering.has(id)) {
      askedAgain.add(id);
      return;
    }
    delivering.add(id);
    await turns.take(`chat-core.send.${userId}.${id}`, async (lost) => {
      const isLost = () => lost.aborted;
      for (let failures = 0; isActive() && !isLost();) {
        try {
          if (!(await sendNext(id, lost))) return;
          failures = 0;
        } catch {
          // The browser does not store what has happened. After signing out that is on purpose; otherwise the message is
          // still in the queue, and sending it again changes nothing at the server.
          failures++;
          await pause(pauseBefore(failures, unknown, 1), false);
        }
      }
    });
    delivering.delete(id);
    if (askedAgain.delete(id) && isActive()) void deliver(id);
  }

  /** False when nothing waits any more. */
  async function sendNext(id: string, lost: AbortSignal): Promise<boolean> {
    const isLost = () => lost.aborted;
    const [next] = await store.pending_messages
      .where('conversation_id')
      .equals(id)
      .filter(({ isRefused }) => !isRefused)
      .sortBy('order');
    if (next?.order === undefined) return false;
    // While it is on its way nobody may delete it. This tab may be gone before the answer comes, and then nobody knows
    // whether the server has the message.
    const { order, file } = next;
    if (file !== undefined && file.id === undefined) return uploadFile(next, file, order, lost);
    const isWaiting = await store.changePending(order, (stored) => ({
      ...stored,
      problem: null,
      mayBeStored: true,
    }));
    if (!isWaiting) return true;
    if (!isActive() || isLost()) return false;
    const { data, problem } = await sendMessage(id, draftOf(next));
    if (!isActive()) return false;
    if (problem === null) {
      // With its own ID in any case, or it would be sent for ever.
      const stored = { ...data, client_msg_id: next.client_msg_id };
      const missing = await store.putMessages(id, [stored]);
      if (missing.after !== null) void readThread(id);
      if (missing.isSummaryUnsure) void loadInbox();
      return true;
    }
    if (isLost()) return false; // Whoever sends it now finds out for themselves.
    if (file !== undefined && isFileGone(problem))
      return uploadAgain(order, problem, next.mayBeStored);
    if (isTemporary(problem)) {
      const attempts = next.attempts + 1;
      const mayBeStored = next.mayBeStored || isUncertain(problem);
      await store.pending_messages.update(next.order, { attempts, problem, mayBeStored });
      await pause(pauseBefore(attempts, problem, Math.random()), problem.code === 'rate_limited');
    } else {
      const { mayBeStored } = next;
      await store.pending_messages.update(next.order, { problem, mayBeStored, isRefused: true });
    }
    return true;
  }

  /**
   * First the file, then the message with its ID. Nobody else can have either of them before that, so the user may delete
   * the message the whole time.
   */
  async function uploadFile(
    { client_msg_id: key }: Pending,
    file: PendingFile,
    order: number,
    lost: AbortSignal,
  ): Promise<boolean> {
    const isLost = () => !isActive() || lost.aborted;
    const content = (await store.pending_files.get(key))?.content;
    const isWaiting = await store.changePending(order, (stored) => ({ ...stored, problem: null }));
    if (!isWaiting) return true;
    if (isLost()) return false;
    const { id, problem } =
      content === undefined
        ? { id: null, problem: { code: 'file.lost' } }
        : await uploads.run(key, file, content, lost);
    if (isLost()) return false;
    if (problem === null) {
      await store.changePending(order, (stored) => ({
        ...stored,
        attempts: 0,
        ...(stored.file && { file: { ...stored.file, id } }),
      }));
      return true;
    }
    if (content !== undefined && isTemporary(problem)) return waitWithFile(order, problem);
    await store.changePending(order, (stored) => ({ ...stored, problem, isRefused: true }));
    return true;
  }

  /** The server had the file, but not any more: one that was not sent is deleted after a day. */
  const uploadAgain = (order: number, problem: Problem, mayBeStored: boolean) =>
    waitWithFile(order, { ...problem, code: 'upload.refused', status: undefined }, mayBeStored);

  /** Nothing was sent. What the storage refuses again and again will not get better by itself. */
  async function waitWithFile(
    order: number,
    problem: Problem,
    mayBeStored = false,
  ): Promise<boolean> {
    const waiting = { attempts: 0, isRefused: true };
    await store.changePending(order, (stored) => {
      waiting.attempts = stored.attempts + 1;
      // A lost connection says nothing about the file, and an upload that works nothing about the next one.
      const refusals = (stored.refusals ?? 0) + Number(problem.code === 'upload.refused');
      waiting.isRefused = refusals >= MOST_UPLOADS;
      const { file } = stored;
      return {
        ...stored,
        ...waiting,
        refusals,
        mayBeStored,
        problem,
        ...(file && { file: withoutId(file) }),
      };
    });
    if (!waiting.isRefused)
      await pause(
        pauseBefore(waiting.attempts, problem, Math.random()),
        problem.code === 'rate_limited',
      );
    return true;
  }

  const uploads = createUploads((key, part) => {
    showUpload(key, part);
    tell({ type: 'upload', key, part });
  });
  function showUpload(key: string, part: number | null) {
    const next = new Map(status.uploads);
    if (part === null) next.delete(key);
    else next.set(key, part);
    change({ uploads: next });
  }
  /** Another tab may have deleted the message whose file is on its way here. */
  async function stopDeletedUploads() {
    for (const key of uploads.running())
      if ((await store.pending_messages.get({ client_msg_id: key })) === undefined)
        uploads.cancel(key);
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

  /** The tab that sends may be another one, and it sleeps with the lock. */
  function wakeAllTabs() {
    wake(true);
    tell({ type: 'wake' });
  }

  async function deliverAll() {
    const waiting = await store.pending_messages.toArray();
    for (const id of new Set(waiting.map(({ conversation_id: conversation }) => conversation))) {
      void deliver(id);
    }
  }

  // Events (realtime-protocol §6, §7)

  const isSeen = () => document.visibilityState === 'visible';
  const connection = () => (endLead !== null ? ownConnection : (shared ?? NO_CONNECTION));
  const presence = createPresence({
    canAsk: () => connection().hasPresence,
    isSeen,
    send: (people) => {
      if (endLead !== null) audience.set(tab, people);
      else tell({ type: 'watch', tab, people });
    },
  });
  const audience = createAudience({
    ask: (people) => {
      if (socket.offers(PRESENCE)) socket.send('presence_subscribe', { user_ids: people });
    },
    tell: (news) => {
      presence.tell(news);
      tell({ type: 'presence', news });
    },
  });
  const visibility = createVisibility((state) => {
    socket.send('activity', { state });
  });
  /** Whether somebody has this tab in front of them, for the tab with the connection. Not when it is just closing. */
  function sayVisible(isVisible = isSeen() && !isStoreAsleep()) {
    if (endLead !== null) visibility.set(tab, isVisible);
    else tell({ type: 'visible', tab, isVisible });
  }
  let ownConnection = NO_CONNECTION;
  function setConnection(next: Connection) {
    ownConnection = next;
    audience.forget();
    if (next.id === null) visibility.end();
    else visibility.begin();
    // Not after the turn was lost: another tab speaks for the connection by then.
    if (endLead !== null) tell({ type: 'connection', connection: next });
  }

  /**
   * Gets in line for the connection. One tab has it for all of this browser, also while nobody looks at it; when that tab
   * closes, crashes or is frozen, the next one connects. The promise ends after the first attempt of this tab.
   */
  function connect(): Promise<void> {
    if (endLead !== null) return socket.connect();
    if (isInLine) return Promise.resolve();
    isInLine = true;
    const line = turns;
    return new Promise((resolve) => {
      void line
        .take(`chat-core.connection.${userId}`, async (lost) => {
          const isOver = new Promise<void>((end) => {
            endLead = end;
          });
          shared = undefined;
          presence.end();
          visibility.forget();
          sayVisible();
          setConnection(NO_CONNECTION); // The others answer whether they are visible.
          const round = setInterval(() => {
            audience.sweep();
            audience.set(tab, presence.asked());
            visibility.sweep();
            sayVisible();
            tell({ type: 'who' });
          }, ROUND);
          lost.addEventListener('abort', () => {
            clearInterval(round);
            endLead = null;
            socket.close();
            // What the new one has said may have come before this tab knew that its turn is lost.
            tell({ type: 'hello' });
          });
          await socket.connect();
          resolve();
          await isOver;
          clearInterval(round);
          endLead = null;
        })
        .then(() => {
          if (line === turns) isInLine = false;
        });
    });
  }

  /** What the others have said about the store while this page was frozen, each once. */
  const missed = new Map<string, News>();

  function hear(news: News) {
    if (isStoreAsleep()) {
      // The rest is only about that moment.
      if (['gone', 'epoch', 'dropped', 'receipts', 'queued'].includes(news.type))
        missed.set(JSON.stringify(news), news);
      return;
    }
    switch (news.type) {
      case 'ask':
      case 'held':
        turns.hear(news);
        break;
      case 'wake':
        wake(true);
        void stopDeletedUploads().catch(() => undefined);
        break;
      case 'upload':
        showUpload(news.key, news.part);
        break;
      case 'look':
        if (endLead !== null) socket.look();
        break;
      case 'queued':
        if (canTakeTurns()) void deliver(news.id);
        break;
      case 'hello':
        if (endLead !== null) tell({ type: 'connection', connection: ownConnection });
        break;
      case 'connection':
        if (endLead === null) follow(news.connection);
        break;
      case 'who':
        if (presence.asked().length > 0) tell({ type: 'watch', tab, people: presence.asked() });
        if (isSeen()) sayVisible();
        break;
      case 'visible':
        if (endLead !== null) visibility.set(news.tab, news.isVisible);
        break;
      case 'watch':
        if (endLead !== null) audience.set(news.tab, news.people);
        break;
      case 'presence':
        if (endLead === null) presence.tell(news.news);
        break;
      case 'epoch':
        void adoptEpoch(news.epoch)
          .then((isOther) => (isOther ? loadInbox() : undefined))
          .catch(() => undefined);
        break;
      case 'dropped':
        readDroppedHere(news.ids);
        break;
      case 'gone':
        void hearGone(news.id).catch(() => undefined);
        break;
      case 'receipts':
        if (openThreads.has(news.id)) askReceiptsSoon(news.id);
        break;
      default: // From a newer version in another tab.
    }
  }

  /** An answer that this tab still waits for must not bring it back. */
  async function hearGone(id: string) {
    forgotten.set(id, Math.max(requests, forgotten.get(id) ?? 0));
    sayGoneHere(id);
    // One has come a moment ago, or they have access again. The whole list knows.
    if ((await store.conversations.get(id)) === undefined) return;
    mustReadAll = true;
    void loadInbox();
  }

  /** Another tab has the connection, and says how it is. */
  function follow(next: Connection) {
    const before = shared;
    shared = next;
    if (isSeen()) sayVisible(); // Whoever has the connection now may not know this tab.
    if (before?.id === next.id) return;
    if (next.id === null) presence.end();
    else {
      reports.startAgain();
      presence.begin();
    }
    // The other tab catches up as well, but not with what only this screen shows. In the background that waits: the page
    // reads everything again when somebody comes back to it (keepFresh).
    if (next.id === null || before === undefined) return;
    isBehind = true;
    if (isSeen()) void refresh();
  }

  const socket = createSocket({
    isActive,
    // Without turns it would take the connection from the tab that somebody reads: a device has only one (4002).
    mayReturn: () => canTakeTurns() || isSeen(),
    onOpen: ({ data_epoch: epoch }) => {
      epochOfSocket = typeof epoch === 'number' ? epoch : undefined;
      setConnection({
        id: crypto.randomUUID(),
        hasPresence: socket.offers(PRESENCE),
        epoch: epochOfSocket,
      });
      wake();
      reports.startAgain();
      presence.begin();
      // Whatever came before the connection is not an event. What still waits is older than the answers of the sync, and
      // would undo them.
      void applied
        .then(() => adoptEpoch(epoch))
        .catch(() => undefined)
        .then(refresh);
    },
    onEnd: () => {
      setConnection(NO_CONNECTION);
      presence.end();
    },
    onOutdated: () => {
      change({ isOutdated: true });
      endLead?.(); // Another tab may have the new version.
    },
    onFrame: receive,
    onSessionEnd: () => {
      void session.refresh(); // The server says itself that the session has ended; the socket alone does not decide it.
    },
  });

  /**
   * What arrives while something is being stored waits, and all of it is one change of the store afterwards. Everybody who
   * watches the store reads it again after each change, and the next change waits for them: with one for each message a
   * page never caught up with many of them. A single message does not wait for others.
   */
  function receive(frame: ServerFrame) {
    if (frame.type === 'presence') {
      audience.hear({ data: frame.data, ts: frame.ts }); // Not stored: it would be wrong after a reload.
      return;
    }
    if (frame.type === 'error') {
      if (frame.data.code === 'rate_limited') visibility.repeat();
      return;
    }
    if (backlog.length >= MOST_WAITING) {
      // As after `resync_required`: the full sync brings what they would have said. The whole list, because one of them may
      // have been the end of an access (BR-007).
      backlog.length = 0;
      mustReadAll = true;
      void refresh();
    }
    backlog.push({ frame, epoch: epochOfSocket, asked: requests });
    if (!isApplying) applied = applyBacklog();
  }

  async function applyBacklog() {
    isApplying = true;
    while (backlog.length > 0) await applyTogether(backlog.splice(0, MOST_AT_ONCE));
    isApplying = false;
  }

  /** In the order in which they came. */
  async function applyTogether(frames: Arrived[]) {
    if (!isActive()) return;
    const then: Then = new Map();
    try {
      await store.together(async (stored) => {
        for (const arrived of frames) {
          const { epoch } = arrived;
          // From before a restore from a backup: its numbers belong to other messages now (RB-07).
          if (epoch !== undefined && stored !== undefined && epoch !== stored) continue;
          await apply(arrived, then);
        }
      });
    } catch {
      // Nothing of it is stored. One that is not as in the contract must not take the others with it; what it would have
      // said comes with the next load.
      if (frames.length === 1) return;
      const half = Math.ceil(frames.length / 2);
      await applyTogether(frames.slice(0, half));
      await applyTogether(frames.slice(half));
      return;
    }
    if (!isActive()) return;
    for (const work of then.values()) {
      // Whatever goes wrong there, the next frames are stored.
      void Promise.resolve()
        .then(work)
        .catch(() => undefined);
    }
  }

  /** Changes only the store. Everything else belongs into `then`: the change may still fail, and is tried again. */
  async function apply({ frame: { type, data }, asked }: Arrived, then: Then) {
    switch (type) {
      case 'message.updated':
      case 'message.new': {
        const message = data.message as Message;
        const id = message.conversation_id;
        // The list reports what has arrived, too.
        if ((await store.conversations.get(id)) === undefined) then.set('list', loadInbox);
        const isNew = type === 'message.new';
        const { missing, isNext } = isNew
          ? { missing: await store.putMessages(id, [message]), isNext: true }
          : await store.putChange(id, message);
        const readAgain = () => {
          soon(id, () => readThread(id));
        };
        if (missing.isSummaryUnsure) {
          then.set('list soon', () => {
            soon('the list', loadInbox);
          });
        }
        // A later one may have been what was missing.
        if (missing.after !== null) then.set(`messages ${id}`, readAgain);
        else then.delete(`messages ${id}`);
        if (!isNext) then.set(`changes ${id}`, readAgain);
        if (!isNew) break;
        if (message.sender_id !== userId) then.set(`arrived ${id}`, () => reportArrived([id]));
        then.set(`members ${id}`, () => checkReceipts(id));
        break;
      }
      case 'read_marker': {
        const marker = data as Schema<'ReadMarkerData'>;
        await store.movePointers(marker.conversation_id, {
          delivered: marker.last_delivered_seq,
          read: marker.last_read_seq,
        });
        break;
      }
      case 'receipt':
      case 'receipt.summary': {
        const { conversation_id: id } = data as { conversation_id: string };
        const isKnown = await store.changeReceipts(id, (stored) =>
          type === 'receipt'
            ? applyReceipt(stored, (data as Schema<'ReceiptData'>).receipt)
            : applySummary(stored, (data as Schema<'ReceiptSummaryData'>).items),
        );
        if (!isKnown) {
          then.set(`receipts ${id}`, () => {
            askReceiptsSoon(id);
          });
        }
        break;
      }
      case 'conversation.updated':
      case 'membership.changed': {
        const conversation = data.conversation as Conversation | undefined;
        if (conversation != null) {
          for (const id of await store.putConversations([conversation])) {
            then.set(`dropped ${id}`, () => {
              readDropped([id]);
            });
          }
        } else if (type === 'membership.changed' && typeof data.conversation_id === 'string') {
          const id = data.conversation_id;
          forgotten.set(id, Math.max(asked, forgotten.get(id) ?? 0));
          await store.forget(id);
          then.set(`gone ${id}`, () => {
            sayGone(id);
          });
        }
        break;
      }
      case 'resync_required':
        then.set('everything', refresh);
        break;
      default: // Unknown frames are ignored (ADR-0016).
    }
  }

  /** Messages may overtake each other by a little, so not at once. */
  function soon(key: string, read: () => Promise<void>) {
    if (gaps.has(key)) return;
    const timer = setTimeout(() => {
      gaps.delete(key);
      void read();
    }, GAP_PAUSE);
    gaps.set(key, timer);
  }

  /**
   * The full sync (ADR-0009): the list with the heads of all conversations, the open ones, and then one after the other
   * those of which something is here that is no longer complete. Events may arrive during all of this: every change to the
   * store is safe in any order, so nothing has to wait for the end (realtime-protocol §7).
   */
  const refresh = async () => {
    const sync = ++lastSync;
    isBehind = true;
    await Promise.all([loadInbox(), ...[...openThreads.keys()].map(readThread)]);
    if (!hasChannels()) readStoreAgain();
    for (const id of openThreads.keys()) {
      void loadReceipts(id);
    }
    // Nobody waits for the rest: what is on screen can be asked for again meanwhile.
    void catchUp(sync).catch(() => undefined); // The store is closed. After signing out that is on purpose.
  };

  /** Ends when there is a newer sync: that one has read what is on screen and goes on with what is left. */
  async function catchUp(sync: number) {
    const isLast = () => sync === lastSync && isActive();
    if (!isLast() || status.inboxProblem !== null) return;
    let isComplete = true;
    let unanswered = 0;
    for (const id of await store.behind()) {
      await readThread(id);
      if (!isLast()) return;
      const problem = status.threads.get(id)?.problem ?? null;
      unanswered = problem?.code === 'network' ? unanswered + 1 : 0;
      // The list is read because of it, and that decides what becomes of it.
      if (problem === null || problem.code === 'not_found') continue;
      // These are the same for every conversation. One that cannot be read alone does not hold up the others, also when it
      // is only this one that never answers in time.
      if (unanswered > 1 || problem.status === 401 || problem.status === 429) return;
      isComplete = false;
    }
    if (isComplete) isBehind = false;
  }

  const onOnline = () => {
    wake();
    socket.hurry();
  };
  const onVisible = () => {
    presence.look();
    sayVisible();
    if (isSeen()) {
      if (endLead !== null) socket.look();
      else tell({ type: 'look' });
      for (const id of openThreads.keys()) {
        // A tab that was opened in the background may have a place by now, but nobody has been there.
        changeThread(id, { visit: null });
        void place(id, false);
        // For this arrival: a sync that is running began before it, and no other one may follow (keepFresh).
        void readThread(id);
      }
    } else for (const id of openThreads.keys()) arrive(id, listsBegun);
  };
  const onLeave = () => {
    reports.flush(true);
    onFreeze();
  };
  /** The browser stops this page now, and maybe for ever. What it holds goes to the other tabs at once. */
  const onFreeze = () => {
    tell({ type: 'watch', tab, people: [] });
    sayVisible(false);
    turns.pause();
    letStoreSleep();
  };
  const onResume = () => {
    turns.resume();
    wakeStore();
    for (const news of missed.values()) hear(news);
    missed.clear();
    tell({ type: 'hello' });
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
    takeOver,
    openThread,
    readThread,
    loadOlder,
    loadNewer,
    /** Tries again to read the messages where the user stopped reading. */
    loadLine: (id: string) => {
      changeThread(id, { line: 'loading' });
      return readThread(id);
    },
    placeAgain,
    stay,
    markRead,
    send,
    /** The size and the small copy of a picture that were not known when it was sent. */
    addPreview: (key: string, preview: Preview) => store.addPreview(key, preview),
    retry,
    discard,
    /** Whether everything arrives by itself, so that nobody has to ask every 15 s. */
    isCurrent: () =>
      connection().id !== null &&
      // After a restore its events are left out until it is a new one (RB-07).
      (connection().epoch ?? epochSeen) === (epochSeen ?? connection().epoch) &&
      !isBehind &&
      status.inboxProblem === null &&
      [...openThreads.keys()].every((id) => {
        const { problem, line } = status.threads.get(id) ?? IDLE;
        return problem === null && line !== 'failed' && !receiptsFailed.has(id);
      }),
    isLive: () => connection().id !== null,
    presence,
    connect,
    /** Goes on with what earlier visits have left. Returns how to stop. */
    start() {
      isStopped = false;
      wakeStore();
      missed.clear();
      void deleteStores(userId).catch(() => undefined);
      void deliverAll().catch(() => undefined);
      turns = createTurns(tell);
      tabs = openChannel(`chat-core.tabs.${userId}`);
      tabs?.addEventListener('message', ({ data }: MessageEvent<News>) => {
        if (!isStopped) hear(data);
      });
      tell({ type: 'hello' });
      document.addEventListener('freeze', onFreeze);
      document.addEventListener('resume', onResume);
      addEventListener('pageshow', onResume);
      addEventListener('online', onOnline);
      document.addEventListener('visibilitychange', onVisible);
      addEventListener('pagehide', onLeave);
      return () => {
        isStopped = true;
        uploads.cancelAll();
        document.removeEventListener('freeze', onFreeze);
        document.removeEventListener('resume', onResume);
        removeEventListener('pageshow', onResume);
        removeEventListener('online', onOnline);
        document.removeEventListener('visibilitychange', onVisible);
        removeEventListener('pagehide', onLeave);
        reports.forget();
        for (const timer of gaps.values()) clearTimeout(timer);
        gaps.clear();
        backlog.length = 0;
        tell({ type: 'watch', tab, people: [] });
        sayVisible(false);
        turns.close();
        isInLine = false;
        shared = undefined;
        presence.end();
        tabs?.close();
        tabs = null;
        wake(true);
        // React starts everything twice during development: only when it does not come back at once.
        setTimeout(() => {
          if (isStopped) store.close();
        });
      };
    },
  };
}

/** Whether the user may delete a message that has not arrived. */
export const canDiscard = ({ problem, mayBeStored, isRefused, file }: Pending) =>
  isRefused || ((problem !== null || file !== undefined) && !mayBeStored);

/** As before the upload. */
const withoutId = ({ name, mime, size, width, height }: PendingFile): PendingFile => ({
  name,
  mime,
  size,
  ...(width !== undefined && height !== undefined && { width, height }),
});

function draftOf({ client_msg_id, text, file }: Pending): Schema<'MessageDraft'> {
  const caption = text === '' ? [] : [{ type: 'text' as const, text }];
  if (file?.id === undefined) return { client_msg_id, type: 'text', content: caption };
  return {
    client_msg_id,
    type: isPicture(file.mime) ? 'media' : 'file',
    content: [{ type: 'attachment', attachment_id: file.id }, ...caption],
  };
}

/** The codes of the server about the file of a message (message.schema.json), with which another upload helps. */
const isFileGone = ({ code }: Problem) =>
  /attachment_id\.(not_found|not_uploaded|already_used)$/.test(code);

export type Engine = ReturnType<typeof createEngine>;
