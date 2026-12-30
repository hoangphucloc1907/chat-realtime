import type { Schema } from '../../api/generated/contract';

type Message = Schema<'Message'>;

/** Messages without a gap between them. */
export interface Range {
  first: number;
  last: number;
  /** Whether the server has messages before `first`. */
  hasOlder: boolean;
}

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
  /**
   * Older messages that somebody reads before those in between are here: always before `first`, with a gap that is closed
   * from both sides. The sync knows nothing of it, because `last` is not in it.
   */
  apart?: Range | undefined;
}

export interface Applied {
  held: Held;
  /** What to store. Messages after a gap are stored, too, and wait there until it is filled. */
  put: Message[];
  /** Messages after this seq are missing; null when there is no gap. */
  gapAfter: number | null;
}

const isIn = (range: Range | undefined, seq: number) =>
  range !== undefined && seq >= range.first && seq <= range.last;

/** Whether this message is stored, or waits for nothing but its turn. */
export const isHeld = ({ first, last, apart }: Held, seq: number) =>
  (first !== null && seq >= first && seq <= last) || isIn(apart, seq);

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
    // Before the window, or not loaded: the page with it will bring its current state.
    if (seq <= held.joinedAt) continue;
    if (held.first !== null && seq < held.first && !isIn(held.apart, seq)) continue;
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

const touch = (a: Range, b: Range) => a.first <= b.last + 1 && b.first <= a.last + 1;
const join = (a: Range, b: Range): Range => ({
  first: Math.min(a.first, b.first),
  last: Math.max(a.last, b.last),
  hasOlder: (a.first <= b.first ? a : b).hasOlder,
});

export interface AppliedPage {
  held: Held;
  /** What to store, unless something newer is there: the messages after `last` come only by applyMessages(). */
  put: Message[];
  /** The page has taken the place of these. */
  dropped: Range | null;
}

/**
 * Adds a page of older messages. It joins whatever it touches, so both parts become one as soon as nothing is missing
 * between them. Null when it does not fit, because the window has changed or it has a gap.
 *
 * @param before The page was asked for as the one before this seq; an empty one says that there is none.
 * @param mayStandApart A page that touches nothing takes the place of the part that is apart.
 */
export function applyPage(
  held: Held,
  page: readonly Message[],
  hasOlder: boolean,
  { before, mayStandApart = false }: { before?: number; mayStandApart?: boolean } = {},
): AppliedPage | null {
  const { joinedAt, first, last, apart } = held;
  if (first === null) return null;
  const sorted = page.toSorted((a, b) => a.seq - b.seq);
  const [start, end] = [sorted[0]?.seq, sorted.at(-1)?.seq];
  if (start === undefined || end === undefined) {
    if (before === first) return { held: { ...held, hasOlder: false }, put: [], dropped: null };
    if (apart === undefined || before !== apart.first) return null;
    return { held: { ...held, apart: { ...apart, hasOlder: false } }, put: [], dropped: null };
  }
  if (start <= joinedAt || sorted.some(({ seq }, index) => seq !== start + index)) return null;

  let main: Range = { first, last, hasOlder: held.hasOlder };
  let part: Range | undefined = { first: start, last: end, hasOlder };
  let rest = apart;
  if (rest !== undefined && touch(part, rest)) {
    part = join(part, rest);
    rest = undefined;
  }
  let dropped: Range | null = null;
  if (touch(part, main)) {
    main = { ...join(part, main), last };
    part = rest;
  } else if (rest !== undefined || apart === undefined) {
    if (!mayStandApart) return null;
    dropped = rest ?? null;
  }
  return {
    held: { ...held, first: main.first, hasOlder: main.hasOlder, apart: part },
    put: sorted.filter(({ seq }) => seq < first),
    dropped,
  };
}
