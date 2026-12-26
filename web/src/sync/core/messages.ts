import type { Schema } from '../../api/generated/contract';

type Message = Schema<'Message'>;

/** What is stored of one conversation: all messages from `first` to `last`, without a gap (INV-10). */
export interface Held {
  /** The read window begins after this seq. A larger one is a new membership with a new window (BR-008). */
  joinedAt: number;
  /** Null while nothing is stored. */
  first: number | null;
  /** The largest seq without a gap before it; `L` in realtime-protocol §7. */
  last: number;
  /** Whether the server has messages before `first`. */
  hasOlder: boolean;
}

export interface Applied {
  held: Held;
  /** What to store. Messages after a gap are stored, too, and wait there until it is filled. */
  put: Message[];
  /** Messages after this seq are missing; null when there is no gap. */
  gapAfter: number | null;
}

/**
 * Applies messages from an event or a page, in any order and any number of times (realtime-protocol §7, item 3). The
 * result depends only on which messages have been seen, never on their order.
 *
 * @param stored `mod_seq` by seq: of the stored messages after `held.last`, and of those that are applied.
 */
export function applyMessages(
  held: Held,
  stored: ReadonlyMap<number, number>,
  incoming: readonly Message[],
): Applied {
  const newest = new Map<number, Message>();
  for (const message of incoming) {
    const { seq, mod_seq: version } = message;
    // Before the window, or before what is loaded: the page with it will bring its current state.
    if (seq <= held.joinedAt || (held.first !== null && seq < held.first)) continue;
    const known = newest.get(seq)?.mod_seq ?? stored.get(seq);
    if (known === undefined || version > known) newest.set(seq, message);
  }

  const has = (seq: number) => newest.has(seq) || stored.has(seq);
  let last = held.last;
  while (has(last + 1)) last++;
  const isWaiting = [...stored.keys(), ...newest.keys()].some((seq) => seq > last);
  return {
    held: { ...held, last, first: held.first ?? (last > held.last ? held.last + 1 : null) },
    put: [...newest.values()].sort((a, b) => a.seq - b.seq),
    gapAfter: isWaiting ? last : null,
  };
}

/** Adds the page before `held.first`; null when it does not end right there, because the window has changed. */
export function applyOlder(held: Held, page: readonly Message[], hasOlder: boolean): Held | null {
  const seqs = page.map(({ seq }) => seq).sort((a, b) => a - b);
  if (held.first === null) return null;
  if (seqs.length === 0) return { ...held, hasOlder: false };
  const isJoined = seqs.every((seq, index) => seq === (held.first ?? 0) - seqs.length + index);
  return isJoined ? { ...held, first: held.first - seqs.length, hasOlder } : null;
}
