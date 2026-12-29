import type { Schema } from '../../api/generated/contract';
import { membersChangedBy } from './conversations';

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;

/** How far somebody has received and read, as seq (ADR-0010); or how many people have, for one message. */
export interface Reached {
  delivered: number;
  read: number;
}
type Numbers = Readonly<Record<string, Reached>>;

/** What the others have received and read of one conversation (realtime-protocol §7). */
export interface Receipts {
  /** The `membership_version` this belongs to. After another change of the members it has to be read again. */
  version: number;
  /** By user ID, in a 1-1 and in a group of up to 50 people; null in a larger one. */
  people: Numbers | null;
  /** By seq, only for own messages; null in a small group. */
  counts: Numbers | null;
  /** What frames have said about counts since the server was asked: newer than the answer that is on its way. */
  since?: Numbers;
  /** Who has written since then, and up to where they have read therefore. */
  wrote?: Numbers;
}
export type ReceiptState = 'sent' | 'delivered' | 'read';

/** BR-015. */
const LARGEST_WITH_NAMES = 50;
const NOTHING: Reached = { delivered: 0, read: 0 };

/** Pointers and counts only grow (INV-18), so the larger value is the newer one, whatever came first. */
export const larger = (a: Reached = NOTHING, b: Reached = NOTHING): Reached => ({
  delivered: Math.max(a.delivered, b.delivered),
  read: Math.max(a.read, b.read),
});

const merge = (stored: Numbers, received: Numbers): Numbers => ({
  ...stored,
  ...Object.fromEntries(
    Object.entries(received).map(([key, value]) => [key, larger(stored[key], value)]),
  ),
});

/** The answer of `GET …/receipts`; `version` is that of the members when it was asked for. */
export function receiptsFrom(
  { items, counts }: Schema<'ConversationReceipts'>,
  stored: Receipts | undefined,
  version: number,
): Receipts {
  if (counts !== undefined) {
    const answer = Object.fromEntries(
      counts.map((each) => [each.seq, { delivered: each.delivered_count, read: each.read_count }]),
    );
    return {
      version,
      people: null,
      // A message that is missing may only be older than those the server counts.
      counts: { ...stored?.counts, ...merge(answer, stored?.since ?? {}) },
    };
  }
  const people = Object.fromEntries(
    (items ?? []).map((each) => {
      const known = larger(stored?.people?.[each.user_id], stored?.wrote?.[each.user_id]);
      return [each.user_id, larger(known, pointersOf(each))];
    }),
  );
  return { version, people, counts: null };
}

const pointersOf = (each: Schema<'ReceiptState'>): Reached => ({
  delivered: each.last_delivered_seq,
  read: each.last_read_seq,
});

/**
 * A frame `receipt`. Null when it does not fit to what is known: the person has just come, or has left and the frame was
 * late. Only the server knows which.
 */
export function applyReceipt(receipts: Receipts, receipt: Schema<'ReceiptState'>): Receipts | null {
  const { people } = receipts;
  const known = people?.[receipt.user_id];
  if (people === null || known === undefined) return null;
  return {
    ...receipts,
    people: { ...people, [receipt.user_id]: larger(known, pointersOf(receipt)) },
  };
}

/** A frame `receipt.summary`. Two workers count on their own, so an older one can come after a newer one. */
export function applySummary(
  receipts: Receipts,
  items: readonly Schema<'ReceiptCount'>[],
): Receipts | null {
  if (receipts.counts === null) return null;
  const numbers = Object.fromEntries(
    items.map((each) => [each.seq, { delivered: each.delivered_count, read: each.read_count }]),
  );
  return {
    ...receipts,
    counts: merge(receipts.counts, numbers),
    since: merge(receipts.since ?? {}, numbers),
  };
}

/**
 * What a new message says about the others: whoever writes has read what came before, and members come and go. Without a
 * new `version` when the client cannot know the rest, so that it is read from the server.
 *
 * @param before The conversation before the message was applied to it.
 */
export function applyToReceipts(
  receipts: Receipts,
  message: Message,
  before: Conversation,
  myId: string,
): Receipts {
  const { people, since, wrote } = receipts;
  const { seq, sender_id: sender } = message;
  if (people === null) {
    // The first answer may still be on its way, and nothing else tells about somebody who writes.
    const theirs = { [sender]: { delivered: seq, read: seq } };
    return since === undefined ? receipts : { ...receipts, wrote: merge(wrote ?? {}, theirs) };
  }
  const next = new Map(Object.entries(people));
  const reach = (id: string, to: number) => {
    next.set(id, larger(next.get(id), { delivered: to, read: to }));
  };
  // Members are changed only by the messages that also change the conversation, or an old one would bring somebody back.
  const { versions, members, came, left } = membersChangedBy(message, myId);
  const isNew = seq > before.head.last_seq;
  if (isNew) for (const id of came) reach(id, seq - 1);
  if (next.has(sender)) reach(sender, seq);
  if (isNew) for (const id of left) next.delete(id);
  const isStillSmall = (before.member_count ?? 0) + members <= LARGEST_WITH_NAMES;
  return {
    ...receipts,
    people: Object.fromEntries(next),
    ...(isNew && isStillSmall && { version: receipts.version + versions }),
  };
}

/** Whoever came after a message cannot read it, although their pointers are beyond it (BR-008). `later`: without a gap. */
function cameAfter(later: readonly Message[], myId: string): ReadonlySet<string> {
  const people = new Set<string>();
  for (const message of later) {
    const { came, left } = membersChangedBy(message, myId);
    for (const id of came) people.add(id);
    for (const id of left) people.delete(id);
  }
  return people;
}

export interface Readers {
  count: number;
  /** In the order of the server; null in a group of more than 50 people (BR-015). */
  ids: string[] | null;
}

/** Who has read an own message so far. `later`: the messages after it, without a gap. */
export function readersOf(
  seq: number,
  later: readonly Message[],
  receipts: Receipts | undefined,
  { member_count: members }: Conversation,
  myId: string,
): Readers {
  if (receipts === undefined || members === undefined) return { count: 0, ids: [] };
  if (receipts.people === null)
    return { count: (receipts.counts?.[seq] ?? NOTHING).read, ids: null };
  const cameLater = cameAfter(later, myId);
  const ids = Object.entries(receipts.people)
    .filter(([id, { read }]) => read >= seq && !cameLater.has(id))
    .map(([id]) => id)
    .sort();
  // The group has just grown, and its numbers are not here yet.
  return { count: ids.length, ids: members > LARGEST_WITH_NAMES ? null : ids };
}

/**
 * What the others have done with an own message (FR-060): every other current member who could read it.
 *
 * @param later The messages after it, without a gap.
 */
export function stateOf(
  seq: number,
  later: readonly Message[],
  receipts: Receipts | undefined,
  { member_count: members }: Conversation,
  myId: string,
): ReceiptState {
  if (receipts === undefined || members === undefined) return 'sent';
  const cameLater = cameAfter(later, myId);
  const expected = members - 1 - cameLater.size;
  if (expected <= 0) return 'sent';
  if (receipts.people === null) {
    const count = receipts.counts?.[seq] ?? NOTHING;
    return count.read >= expected ? 'read' : count.delivered >= expected ? 'delivered' : 'sent';
  }
  const others = Object.entries(receipts.people).filter(([id]) => !cameLater.has(id));
  // Somebody is not known here, or has not accepted the conversation, which the server does not tell (BR-019).
  if (others.length < expected) return 'sent';
  const all = (of: keyof Reached) => others.every(([, reached]) => reached[of] >= seq);
  return all('read') ? 'read' : all('delivered') ? 'delivered' : 'sent';
}
