import { useLiveQuery } from 'dexie-react-hooks';
import { useEffect, useState } from 'react';
import type { Message } from '../api/messages';
import type { Problem } from '../api/problem';
import { canDiscard, type Engine } from '../sync/engine';
import type { Pending } from '../sync/store';
import { orNothing, useEngine } from './engine';
import type { Conversation } from './inbox';
import { useGroupNames } from './people';

/** A message of this user that is not at its place among the others yet. */
export interface Outgoing {
  clientMsgId: string;
  text: string;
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

/** So many messages are read from the store at first, and so many more each time. */
const FIRST = 100;
const MORE = 50;

/** One moment of the store: a message is never both here and still on its way. `from`: the first seq to read. */
async function readThread({ store }: Engine, id: string, from: number | null) {
  const { sync_state, messages, pending_messages } = store;
  return store.transaction('r', sync_state, messages, pending_messages, async () => {
    const pending = await pending_messages.where('conversation_id').equals(id).sortBy('order');
    const held = await sync_state.get(id);
    if (held === undefined) return { held, from: null, messages: null, waiting: [], pending };
    const first = Math.max(held.first ?? 0, from ?? held.last - FIRST + 1);
    const all = () => messages.where('[conversation_id+seq]');
    return {
      held,
      from: first,
      messages: await all().between([id, first], [id, held.last], true, true).toArray(),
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
  const { engine, people, status } = useEngine();
  const { id, head } = conversation;
  // Does not move with new messages, or those that somebody is reading would leave the page.
  const [from, setFrom] = useState<number | null>(null);
  const [written, setWritten] = useState(0);
  const stored = useLiveQuery(
    orNothing(() => readThread(engine, id, from)),
    [engine, id, from],
  );
  const {
    problem = null,
    older = 'idle',
    openedAt = null,
    unread = null,
    visit = null,
  } = status.threads.get(id) ?? {};
  const held = stored?.held;
  if (from === null && stored?.from != null && held?.first != null) setFrom(stored.from);

  useEffect(() => engine.openThread(id), [engine, id]);

  const start = visit?.start ?? null;
  const [isPlaceKnown, setPlaceKnown] = useState(false);
  if (visit !== null && !isPlaceKnown) setPlaceKnown(true);
  // The line of new messages with some of those before it.
  const needed = start === null ? null : Math.max(held?.first ?? 0, start + 1 - MORE);
  if (needed !== null && from !== null && needed < from) setFrom(needed);

  // Whichever answer is newer: the one of the list or the one with the messages.
  const version = Math.max(head.membership_version, held?.membershipVersion ?? 0);
  useGroupNames(people, conversation, version);

  // Not before it is known where to begin, or they would jump there.
  const isReady = isPlaceKnown || stored?.messages == null;
  const messages = isPlaceKnown ? (stored?.messages ?? null) : null;
  const first = held?.first ?? null;
  const isAllShown = first === null || messages?.[0]?.seq === first;

  const isStartHere =
    start === null || isAllShown || messages?.some(({ seq }) => seq === start + 1) === true;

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
      ? [...(stored?.waiting ?? []).map(fromStored), ...onTheirWay(stored?.pending ?? [])]
      : [],
    hasOlder: messages !== null && (!isAllShown || (held?.hasOlder ?? false)),
    older,
    problem,
    openedAt,
    /** The messages that were new when the user came here. */
    unread,
    /** Where to begin; null until it is known and the messages there have been read from the store. */
    visit: isStartHere ? visit : null,
    /** What the others have received and read; undefined until it is known. */
    receipts: held?.receipts,
    /** How many messages this user has written here since the conversation was opened. */
    written,
    thread: {
      load: () => engine.readThread(id),
      loadOlder,
      markRead: (seq: number) => {
        void engine.markRead(id, seq).catch(() => undefined);
      },
      /** False when the browser does not store it: then it must not disappear from the composer. */
      send: async (text: string) => {
        setWritten((count) => count + 1);
        try {
          await engine.send(id, text);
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
    },
  };
}

export type Thread = ReturnType<typeof useThread>['thread'];

/** One that has not been tried yet waits for the same as the one before it (FR-050). */
function onTheirWay(all: Pending[]): Outgoing[] {
  const first = all.find(({ isRefused }) => !isRefused);
  return all.map((pending) =>
    pending.problem === null && first?.problem
      ? { ...onItsWay(pending), state: 'waiting', problem: first.problem }
      : onItsWay(pending),
  );
}

function onItsWay(pending: Pending): Outgoing {
  const { problem, isRefused } = pending;
  return {
    clientMsgId: pending.client_msg_id,
    text: pending.text,
    writtenAt: pending.written_at,
    state: isRefused ? 'failed' : problem === null ? 'sending' : 'waiting',
    problem,
    canDiscard: canDiscard(pending),
  };
}

function fromStored(message: Message): Outgoing {
  const [block] = (message.content ?? []) as { text?: unknown }[];
  return {
    clientMsgId: message.client_msg_id ?? message.id,
    text: typeof block?.text === 'string' ? block.text : (message.fallback ?? ''),
    writtenAt: message.created_at,
    state: 'stored',
    problem: null,
    canDiscard: false,
  };
}
