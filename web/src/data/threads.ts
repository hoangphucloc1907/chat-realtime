import { useLiveQuery } from 'dexie-react-hooks';
import { useEffect, useState } from 'react';
import type { Message } from '../api/messages';
import type { FileInfo } from '../api/files';
import type { Problem } from '../api/problem';
import type { Obstacle } from '../shared/files';
import type { Preview } from '../shared/preview';
import { canDiscard, type Draft, type Engine } from '../sync/engine';
import type { Pending, PendingFile } from '../sync/store';
import { orNothing, useEngine } from './engine';
import type { Conversation } from './inbox';
import { useGroupNames } from './people';

/** A message of this user that is not at its place among the others yet. */
export interface Outgoing {
  clientMsgId: string;
  /** With a file its caption, which may be empty. */
  text: string;
  file: PendingFile | null;
  /** The server has the file already. */
  attachment: FileInfo | null;
  /** How much of the file has arrived, from 0 to 1; null while nothing of it is on its way. */
  part: number | null;
  writtenAt: string;
  /**
   * `waiting`: an attempt has failed, and the next one comes by itself. `stored`: the server has it, but messages before
   * it are still missing here. `failed`: the server has refused it.
   */
  state: 'sending' | 'waiting' | 'stored' | 'failed';
  problem: Problem | null;
  /** The server does not have it for sure. */
  canDiscard: boolean;
}

/** A file above the input, before it is sent. */
export interface Chosen {
  key: string;
  file: File;
  /** As the server calls it; empty when the file cannot be sent. */
  mime: string;
  /** Why it cannot be sent. */
  obstacle: Obstacle | null;
  /** Of a picture that the browser can read. */
  preview: Promise<Preview | null>;
}

/** What is chosen but not sent yet, by engine and conversation, until the page is closed. */
const chosenFiles = new WeakMap<Engine, Map<string, Chosen[]>>();
function chosenIn(engine: Engine) {
  const known = chosenFiles.get(engine) ?? new Map<string, Chosen[]>();
  chosenFiles.set(engine, known);
  return known;
}

/**
 * With the small copy if it is there by now. Nobody waits for it: what is written next must not overtake the file, and
 * the page may be closed.
 */
async function draftOf({ file, mime, preview }: Chosen): Promise<Draft> {
  const { name, size } = file;
  const found = await Promise.race([preview, Promise.resolve(null)]);
  return {
    name,
    mime,
    size,
    content: file,
    ...(found && { width: found.width, height: found.height, preview: found.image }),
  };
}

/** So many messages are read from the store at first, and so many more each time. */
const FIRST = 100;
const MORE = 50;

/** The newest messages, or those at the line of new ones while they are apart. */
type View = 'newest' | 'line';
/** The most that a screen reader is told at once. */
const LATEST = 5;

/**
 * One moment of the store: a message is never both here and still on its way. Only messages without a gap between them,
 * or two would look like neighbours that are not. `from`: the first seq to read.
 */
async function readThread({ store, userId }: Engine, id: string, from: number | null, view: View) {
  const { sync_state, messages, pending_messages } = store;
  return store.transaction('r', sync_state, messages, pending_messages, async () => {
    const pending = await pending_messages.where('conversation_id').equals(id).sortBy('order');
    const held = await sync_state.get(id);
    const apart = view === 'line' ? held?.apart : undefined;
    const isApart = apart !== undefined;
    const nothing = { view, isApart, range: null, from: null, messages: null, latest: null };
    if (held === undefined) return { ...nothing, held, below: 0, waiting: [], pending };
    const range = apart ?? held;
    const first = Math.max(range.first ?? 0, from ?? range.last - FIRST + 1);
    const all = () => messages.where('[conversation_id+seq]');
    const newest = () => all().between([id, held.first ?? 0], [id, held.last], true, true);
    const isByOther = ({ sender_id: sender }: Message) => sender !== userId;
    return {
      view,
      isApart,
      held,
      range,
      from: first,
      messages: await all().between([id, first], [id, range.last], true, true).toArray(),
      latest: isApart ? (await newest().reverse().limit(LATEST).toArray()).reverse() : null,
      /**
       * How many come after `range`, without own ones. Nobody knows who has written those in the gap; but writing a message
       * reads all before it (BR-013), so there are own ones only if the user writes with another device meanwhile.
       */
      below: isApart
        ? (held.first ?? 0) - range.last - 1 + (await newest().filter(isByOther).count())
        : 0,
      // After a gap. Only the own ones are shown, below the others: they were on screen already.
      waiting: await all()
        .between([id, held.last], [id, Infinity], false)
        .filter(({ client_msg_id: mine }) => mine != null)
        .toArray(),
      pending,
    };
  });
}

/** The messages of the conversation on screen, current while it is there, and what can be done with them. */
export function useThread(conversation: Conversation) {
  const { engine, people, files, status } = useEngine();
  const { id, head } = conversation;
  // Does not move with new messages, or those that somebody is reading would leave the page.
  const [from, setFrom] = useState<number | null>(null);
  const [view, setView] = useState<View>('newest');
  /** How often the user has chosen the end, by its button or by writing. */
  const [ends, setEnds] = useState(0);
  /** The same, but only once the newest messages are on screen: the end of others is not the one that was meant. */
  const [reached, setReached] = useState(0);
  const stored = useLiveQuery(
    orNothing(() => readThread(engine, id, from, view)),
    [engine, id, from, view],
  );
  const {
    problem = null,
    older = 'idle',
    newer = 'idle',
    line = 'idle',
    openedAt = null,
    unread = null,
    visit = null,
  } = status.threads.get(id) ?? {};
  const { held, range = null, isApart = false } = stored ?? {};
  if (!isApart && stored?.view === view && reached !== ends) setReached(ends);
  if (from === null && stored?.view === view && range?.first != null) setFrom(stored.from);

  useEffect(() => engine.openThread(id), [engine, id]);

  const start = visit?.start ?? null;
  /** The first new message is among those that are read from the store here, or would be with a smaller `from`. */
  const isLineHere =
    start !== null && range?.first != null && range.first <= start + 1 && start < range.last;
  const [isEndChosen, setEndChosen] = useState(false);
  const [placed, setPlaced] = useState<typeof visit>(null);
  /** How often others have taken the place of the messages, which may still have some in common with them. */
  const [renewals, setRenewals] = useState(0);
  if (visit !== null && visit !== placed) {
    setPlaced(visit);
    if (visit.isAnew && visit.number !== placed?.number) setRenewals(renewals + 1);
    if (!visit.isTaken) {
      setEndChosen(false);
      show(visit.isApart ? 'line' : 'newest');
    }
  }

  const [isPlaceKnown, setPlaceKnown] = useState(false);
  /** The visit whose messages are gone. */
  const [lost, setLost] = useState<typeof visit>(null);
  // The store answers a moment after the engine has said where to begin.
  const isHere = start === null || isLineHere || isEndChosen || visit?.isTaken === true;
  if (visit !== null && visit !== lost && isHere && !isPlaceKnown) setPlaceKnown(true);

  // Messages that do not follow those that were on screen are another list, with a place of its own.
  const [shown, setShown] = useState({ list: 0, view, first: 0, last: Infinity });
  const [top, bottom] = [stored?.messages?.[0]?.seq, stored?.messages?.at(-1)?.seq];
  if (stored && top !== undefined && bottom !== undefined) {
    const isOther = bottom < shown.first || top > shown.last;
    if (isOther && stored.view === shown.view && !isLineHere) {
      // Neither the user nor the engine has chosen them: so many were missing, or another tab reads somewhere else.
      setPlaceKnown(false);
      if (visit !== null && (visit.isSettled || start === null)) setLost(visit);
    }
    if (top !== shown.first || bottom !== shown.last || stored.view !== shown.view)
      setShown({ list: shown.list + Number(isOther), view: stored.view, first: top, last: bottom });
  }
  useEffect(() => {
    if (lost !== null) engine.placeAgain(id);
  }, [engine, id, lost]);

  // The line of new messages with some of those before it.
  const needed = isLineHere ? Math.max(range.first ?? 0, start + 1 - MORE) : null;
  if (needed !== null && from !== null && needed < from) setFrom(needed);

  // Whichever answer is newer: the one of the list or the one with the messages.
  const version = Math.max(head.membership_version, held?.membershipVersion ?? 0);
  useGroupNames(people, conversation, version);

  // Not before it is known where to begin, or they would jump there.
  const isReady = isPlaceKnown || stored?.messages == null;
  const messages = isPlaceKnown ? (stored?.messages ?? null) : null;
  const first = range?.first ?? null;
  const isAllShown = first === null || messages?.[0]?.seq === first;

  const isStartHere = isLineHere && (isAllShown || messages?.some(({ seq }) => seq === start + 1));
  // Whoever has chosen another place does not wait for the line.
  const isPlaceHere = start === null || visit?.isTaken === true || isEndChosen || isStartHere;

  function show(next: View) {
    if (next === view) return;
    setView(next);
    // What was loaded further up stays when both parts have become one.
    if (next === 'line' || isApart) setFrom(null);
  }

  /** The end of the conversation, wherever the user is: everything before it counts as read. */
  function goToNewest() {
    engine.stay(id, true);
    setEndChosen(true);
    setEnds((count) => count + 1);
    show('newest');
    if (visit === null) void engine.readThread(id);
  }

  /** From the store as long as it has some. Asking twice for the same ones changes nothing. */
  function loadOlder() {
    if (first === null || messages === null) return;
    setFrom((messages[0]?.seq ?? first) - MORE);
    if (isAllShown) void engine.loadOlder(id, first);
  }

  return {
    /** With that version, so that somebody who has just come is not taken for somebody who has left. */
    conversation: { ...conversation, head: { ...head, membership_version: version } },
    /** Whether the local store has answered; before that there is nothing to say. */
    isStoreRead: stored !== undefined && isReady,
    /** Without gaps, ascending by seq. Null until the first answer. */
    messages,
    outgoing: isReady
      ? [
          ...(stored?.waiting ?? []).map(fromStored),
          ...onTheirWay(stored?.pending ?? [], status.uploads),
        ]
      : [],
    hasOlder: messages !== null && (!isAllShown || (range?.hasOlder ?? false)),
    older,
    /** There is a gap after the last of the messages. */
    isApart,
    newer,
    /** How many messages of others come after them. */
    below: stored?.below ?? 0,
    /** The last ones of the conversation, also while others are on screen. */
    latest: isPlaceKnown ? (stored?.latest ?? messages) : null,
    /** Another value: these messages do not follow those from before. */
    list: `${String(shown.list)} ${String(renewals)}`,
    /** Whether the messages where the user stopped reading are missing. */
    line: isPlaceKnown ? 'idle' : line,
    problem,
    openedAt,
    /** The messages that were new when the user came here. */
    unread,
    /** Where to begin; null until it is known and the messages there have been read from the store. */
    visit: isPlaceHere ? visit : null,
    /** The user has gone to the end by themselves, so it stays in sight. */
    isEndChosen,
    /** What the others have received and read; undefined until it is known. */
    receipts: held?.receipts,
    /** The list goes to the end when this changes. */
    ends: reached,
    thread: {
      load: () => engine.readThread(id),
      loadOlder,
      loadNewer: () => {
        if (isApart && range !== null) void engine.loadNewer(id, range.last);
      },
      loadLine: () => engine.loadLine(id),
      goToNewest,
      stay: () => {
        engine.stay(id);
      },
      markRead: (seq: number) => {
        void engine.markRead(id, seq).catch(() => undefined);
      },
      /** False when the browser does not store it: then it must not disappear from the composer. */
      send: async (text: string, chosen: Chosen[] = []) => {
        goToNewest();
        try {
          const drafts = await Promise.all(chosen.map(draftOf));
          const keys = await engine.send(id, text, drafts);
          chosen.forEach(({ preview }, index) => {
            const key = keys[index] ?? '';
            void preview
              .then(async (found) => {
                if (found === null) return;
                files.previews.add(key, found.image);
                if (drafts[index]?.preview === undefined) await engine.addPreview(key, found);
              })
              .catch(() => undefined); // Then the picture is there without it.
          });
          return true;
        } catch {
          return false;
        }
      },
      retry: (clientMsgId: string) => {
        void engine.retry(clientMsgId).catch(() => undefined);
      },
      discard: (clientMsgId: string) => {
        void engine.discard(clientMsgId).catch(() => undefined);
      },
      /** What is written but not sent yet, until the page is closed. */
      draft: () => engine.drafts.get(id) ?? '',
      keepDraft: (text: string) => {
        engine.drafts.set(id, text);
      },
      chosen: () => chosenIn(engine).get(id) ?? [],
      keepChosen: (all: Chosen[]) => {
        chosenIn(engine).set(id, all);
      },
    },
  };
}

export type Thread = ReturnType<typeof useThread>['thread'];

/** One that has not been tried yet waits for the same as the one before it (FR-050). */
function onTheirWay(all: Pending[], uploads: ReadonlyMap<string, number>): Outgoing[] {
  const first = all.find(({ isRefused }) => !isRefused);
  return all.map((pending) =>
    pending.problem === null && first?.problem
      ? { ...onItsWay(pending, uploads), state: 'waiting', problem: first.problem }
      : onItsWay(pending, uploads),
  );
}

function onItsWay(pending: Pending, uploads: ReadonlyMap<string, number>): Outgoing {
  const { problem, isRefused } = pending;
  return {
    clientMsgId: pending.client_msg_id,
    text: pending.text,
    file: pending.file ?? null,
    attachment: null,
    part: uploads.get(pending.client_msg_id) ?? null,
    writtenAt: pending.written_at,
    state: isRefused ? 'failed' : problem === null ? 'sending' : 'waiting',
    problem,
    canDiscard: canDiscard(pending),
  };
}

function fromStored(message: Message): Outgoing {
  const text = ((message.content ?? []) as { text?: unknown }[]).find(
    (block) => 'text' in block,
  )?.text;
  const attachment = message.attachments?.[0] ?? null;
  return {
    clientMsgId: message.client_msg_id ?? message.id,
    text: typeof text === 'string' ? text : attachment === null ? (message.fallback ?? '') : '',
    file: null,
    attachment,
    part: null,
    writtenAt: message.created_at,
    state: 'stored',
    problem: null,
    canDiscard: false,
  };
}
