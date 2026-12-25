import { readMessagesAfter, readMessagesBefore, sendMessage, type Message } from '../api/messages';
import type { Problem } from '../api/problem';

/** A message of this user that the server has not confirmed yet, or whose place in the order is not known here yet. */
export interface Outgoing {
  /** One for the whole life of the message, also when it is tried again (ADR-0008). */
  clientMsgId: string;
  text: string;
  writtenAt: string;
  /** `stored`: the server has it, but messages before it are still missing here. */
  state: 'sending' | 'stored' | 'failed';
  problem: Problem | null;
}

export interface ThreadState {
  /** Without gaps, ascending by seq. Null until the first answer. */
  messages: Message[] | null;
  outgoing: Outgoing[];
  /** How many messages this user has written here. */
  written: number;
  hasOlder: boolean;
  older: 'idle' | 'loading' | 'failed';
  /** Why the last load failed. What was loaded before stays. */
  problem: Problem | null;
  /** The version of the member list when the messages were read; 0 when the server does not tell. */
  membershipVersion: number;
}

const EMPTY: ThreadState = {
  messages: null,
  outgoing: [],
  written: 0,
  hasOlder: false,
  older: 'idle',
  problem: null,
  membershipVersion: 0,
};

/** Trying again can help. Messages written later wait for such a one, so that the order stays (FR-050). */
const isTemporary = ({ code }: Problem) =>
  isUncertain({ code }) || code === 'rate_limited' || code === 'unauthorized';

/** No answer, or none that says whether the server has stored the message. */
export const isUncertain = ({ code }: Problem) =>
  ['network', 'unknown', 'unavailable', 'internal_error'].includes(code);

/**
 * The messages of one conversation, read over REST and kept in memory, and those on their way to the server.
 * STORY-0305 puts the local store and the durable queue in its place; the screens only know useThread().
 */
export function createThread(
  conversationId: string,
  { isActive, onSent }: { isActive: () => boolean; onSent: () => void },
) {
  let state = EMPTY;
  let joinedAt: number | null = null;
  let draft = '';
  let loads = Promise.resolve();
  let sends = Promise.resolve();
  const listeners = new Set<() => void>();

  function change(next: Partial<ThreadState>) {
    state = { ...state, ...next };
    for (const listener of listeners) listener();
  }

  /** Adds messages at the end. Those that are here already, or that would leave a gap, are left out (ADR-0007). */
  function append(found: Message[], more: Partial<ThreadState> = {}) {
    const messages = [...(state.messages ?? [])];
    for (const message of [...found].sort((a, b) => a.seq - b.seq)) {
      const last = messages.at(-1);
      if (last === undefined || message.seq === last.seq + 1) messages.push(message);
    }
    show(messages, more);
  }

  /** In one step with what was on its way, so that a message is never there twice and never missing. */
  function show(messages: Message[], more: Partial<ThreadState>) {
    const ids = new Set(messages.map(({ client_msg_id: id }) => id));
    change({
      ...more,
      messages,
      outgoing: state.outgoing.filter(({ clientMsgId }) => !ids.has(clientMsgId)),
    });
  }

  /** Reads what is new, or the newest page the first time. One load after the other. */
  function load() {
    loads = loads.then(readNew).catch(() => {
      change({ problem: { code: 'unknown' } }); // The answer cannot be read.
    });
    return loads;
  }

  async function readNew() {
    let hasMore = true;
    while (hasMore && isActive()) {
      const window = joinedAt;
      const last = state.messages?.at(-1)?.seq;
      const { data, problem } = await (last === undefined
        ? readMessagesBefore(conversationId)
        : readMessagesAfter(conversationId, last));
      if (!isActive()) return;
      if (window !== joinedAt) continue; // Read for a membership that is over.
      if (problem !== null) {
        change({ problem });
        return;
      }
      append(data.items, {
        problem: null,
        membershipVersion: data.head?.membership_version ?? 0,
        ...(last === undefined && { hasOlder: data.has_more_before }),
      });
      // An answer that brings nothing must not be asked for again and again.
      hasMore = last !== undefined && data.has_more_after && state.messages?.at(-1)?.seq !== last;
    }
  }

  async function loadOlder() {
    const first = state.messages?.[0]?.seq;
    if (first === undefined || !state.hasOlder || state.older === 'loading') return;
    change({ older: 'loading' });
    const { data } = await readMessagesBefore(conversationId, first);
    // A new membership may have started the history again meanwhile.
    if (!isActive() || state.messages?.[0]?.seq !== first) return;
    const found = data?.items.filter(({ seq }) => seq < first).sort((a, b) => a.seq - b.seq);
    if (data === null || found === undefined || (found.at(-1)?.seq ?? first - 1) !== first - 1) {
      change({ older: 'failed' });
      return;
    }
    show([...found, ...state.messages], {
      hasOlder: data.has_more_before && found.length > 0,
      older: 'idle',
    });
  }

  function send(text: string) {
    const clientMsgId = crypto.randomUUID();
    const writtenAt = new Date().toISOString();
    const message: Outgoing = { clientMsgId, text, writtenAt, state: 'sending', problem: null };
    change({ outgoing: [...state.outgoing, message], written: state.written + 1 });
    retryTemporary();
    deliver(message);
  }

  /** One after the other, so that they arrive in the order in which they were written. */
  function deliver({ clientMsgId, text }: Outgoing) {
    sends = sends
      .then(async () => {
        if (!isActive()) return;
        const place = state.outgoing.findIndex((item) => item.clientMsgId === clientMsgId);
        const before = state.outgoing
          .slice(0, Math.max(place, 0))
          .find((item) => item.problem !== null && isTemporary(item.problem));
        if (before !== undefined) {
          update(clientMsgId, { state: 'failed', problem: before.problem });
          return;
        }
        const { data, problem } = await sendMessage(conversationId, {
          client_msg_id: clientMsgId,
          type: 'text',
          content: [{ type: 'text', text }],
        });
        if (!isActive()) return;
        if (problem !== null) {
          update(clientMsgId, { state: 'failed', problem });
          return;
        }
        update(clientMsgId, { state: 'stored' });
        // Messages of others may have come before it; then it waits for them. In an empty list nobody knows.
        const last = state.messages?.at(-1)?.seq;
        if (last === data.seq - 1) append([data]);
        // Stored long ago, further up than what is loaded: it comes with the older messages.
        if (last !== undefined && data.seq <= last) discard(clientMsgId);
        if (isWaiting(clientMsgId)) void load();
        onSent();
      })
      .catch(() => {
        update(clientMsgId, { state: 'failed', problem: { code: 'unknown' } });
      });
  }

  const isWaiting = (id: string) => state.outgoing.some(({ clientMsgId }) => clientMsgId === id);

  function update(id: string, next: Partial<Outgoing>) {
    change({
      outgoing: state.outgoing.map((item) =>
        item.clientMsgId === id ? { ...item, ...next } : item,
      ),
    });
  }

  /** The same message again. If the server stored it the first time, it answers with that one. */
  function retry(id: string) {
    const message = state.outgoing.find(({ clientMsgId }) => clientMsgId === id);
    if (message?.state !== 'failed') return;
    retryTemporary();
    if (message.problem !== null && isTemporary(message.problem)) return;
    update(id, { state: 'sending', problem: null });
    deliver(message);
  }

  /** All of them, in the order in which they were written. */
  function retryTemporary() {
    const waiting = state.outgoing.filter(
      ({ problem }) => problem !== null && isTemporary(problem),
    );
    for (const message of waiting) {
      update(message.clientMsgId, { state: 'sending', problem: null });
      deliver(message);
    }
  }

  function discard(id: string) {
    change({ outgoing: state.outgoing.filter(({ clientMsgId }) => clientMsgId !== id) });
  }

  /** Somebody who was removed and added again reads from there on, and nothing of before (BR-008). */
  function startAt(joinedAtSeq: number) {
    if (joinedAt !== null && joinedAt !== joinedAtSeq) {
      change({ ...EMPTY, outgoing: state.outgoing });
    }
    joinedAt = joinedAtSeq;
  }

  return {
    load,
    loadOlder,
    send,
    retry,
    discard,
    startAt,
    /** What is written but not sent yet, until the page is closed. */
    draft: () => draft,
    keepDraft: (text: string) => {
      draft = text;
    },
    current: () => state,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
  };
}

export type Thread = ReturnType<typeof createThread>;
