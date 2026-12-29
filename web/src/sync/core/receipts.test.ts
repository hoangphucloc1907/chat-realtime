import * as fc from 'fast-check';
import { describe, expect, test } from 'vitest';
import type { Schema } from '../../api/generated/contract';
import { applyToConversation, newerConversation, withPointers } from './conversations';
import {
  applyReceipt,
  applySummary,
  applyToReceipts,
  receiptsFrom,
  readersOf,
  stateOf,
  type Receipts,
} from './receipts';

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;

const ME = 'me';
const message = (seq: number, sender = ME, more: Partial<Message> = {}): Message => ({
  id: `m${String(seq)}`,
  conversation_id: 'c',
  seq,
  mod_seq: 0,
  sender_id: sender,
  type: 'text',
  status: 'completed',
  content: [{ type: 'text', text: 'x' }],
  fallback: null,
  created_at: '2026-12-29T00:00:00Z',
  ...more,
});
const event = (seq: number, name: string, targets: string[], actor = 'anh') =>
  message(seq, actor, {
    type: `system.${name}`,
    content: [{ type: 'system', event: name, actor_id: actor, target_ids: targets } as never],
  });
const conversation = (members: number, last = 0, me: Partial<Conversation['me']> = {}) =>
  ({
    id: 'c',
    kind: 'group',
    title: 'Group',
    status: 'active',
    head: { last_seq: last, last_mod_seq: 0, membership_version: 1 },
    last_activity_at: '2026-12-29T00:00:00Z',
    member_count: members,
    last_message: null,
    me: {
      role: 'member',
      member_type: 'user',
      joined_at_seq: 0,
      last_read_seq: 0,
      last_delivered_seq: 0,
      unread_count: 0,
      request_state: 'none',
      ...me,
    },
  }) satisfies Conversation;

const state = (id: string, delivered: number, read: number) => ({
  user_id: id,
  last_delivered_seq: delivered,
  last_read_seq: read,
});
const small = (...items: ReturnType<typeof state>[]) => receiptsFrom({ items }, undefined, 1);
const count = (seq: number, delivered: number, read: number) => ({
  seq,
  delivered_count: delivered,
  read_count: read,
});
const large = (...counts: ReturnType<typeof count>[]) => receiptsFrom({ counts }, undefined, 1);

describe('what happened to an own message (FR-060)', () => {
  const of = (receipts: Receipts | undefined, members: number, later: Message[] = [], seq = 5) =>
    stateOf(seq, later, receipts, conversation(members, 5), ME);

  test.each([
    ['nothing known', undefined, 2, 'sent'],
    ['1-1: not there yet', small(state('anh', 4, 4)), 2, 'sent'],
    ['1-1: arrived', small(state('anh', 5, 4)), 2, 'delivered'],
    ['1-1: read', small(state('anh', 5, 5)), 2, 'read'],
    ['1-1: a request that was not accepted (BR-019)', small(), 2, 'sent'],
    ['group: one of two', small(state('anh', 9, 9), state('thu', 4, 4)), 3, 'sent'],
    [
      'group: read by one, arrived at both',
      small(state('anh', 9, 9), state('thu', 5, 4)),
      3,
      'delivered',
    ],
    ['group: read by both', small(state('anh', 9, 9), state('thu', 5, 5)), 3, 'read'],
    ['group: somebody is not known', small(state('anh', 9, 9)), 3, 'sent'],
    ['alone', small(), 1, 'sent'],
    ['large: not everybody', large(count(5, 50, 49)), 52, 'sent'],
    ['large: arrived everywhere', large(count(5, 51, 50)), 52, 'delivered'],
    ['large: read by all', large(count(5, 51, 51)), 52, 'read'],
    ['large: no numbers', large(count(4, 51, 51)), 52, 'sent'],
  ] as const)('%s', (_, receipts, members, expected) => {
    expect(of(receipts, members)).toBe(expected);
  });

  test('somebody who came after it does not count (BR-008)', () => {
    const joined = event(6, 'member_added', ['dave']);
    // Their pointers begin right before they came, as if they had read it.
    expect(of(small(state('anh', 4, 4), state('dave', 5, 5)), 3, [joined])).toBe('sent');
    expect(of(small(state('anh', 5, 5), state('dave', 5, 5)), 3, [joined])).toBe('read');
    // Everybody who was there has left.
    expect(of(small(state('dave', 9, 9)), 2, [joined, event(7, 'member_left', [], 'anh')])).toBe(
      'sent',
    );
    expect(of(large(count(5, 50, 50)), 52, [joined])).toBe('read');
    // Came and went.
    const gone = event(7, 'member_removed', ['dave']);
    expect(of(small(state('anh', 5, 5)), 2, [joined, gone])).toBe('read');
  });

  test('a former member learns nothing more', () => {
    const left: Conversation = conversation(2, 5);
    delete left.member_count;
    expect(stateOf(5, [], small(state('anh', 5, 5)), left, ME)).toBe('sent');
  });
});

describe('who has read an own message so far (FR-061)', () => {
  const of = (receipts: Receipts | undefined, members: number, later: Message[] = []) =>
    readersOf(5, later, receipts, conversation(members, 5), ME);
  const crowd = (size: number) =>
    small(...Array.from({ length: size }, (_, index) => state(`p${String(index + 10)}`, 5, 5)));

  test('only those who have read it, by ID', () => {
    const known = small(state('thu', 5, 5), state('anh', 9, 9), state('huy', 5, 4));
    expect(of(known, 4)).toEqual({ count: 2, ids: ['anh', 'thu'] });
    expect(of(undefined, 4)).toEqual({ count: 0, ids: [] });
  });

  test('names up to 50 people, above only a number (BR-015)', () => {
    expect(of(crowd(49), 50).ids).toHaveLength(49);
    expect(of(large(count(5, 50, 45)), 51)).toEqual({ count: 45, ids: null });
    expect(of(large(count(4, 50, 45)), 51)).toEqual({ count: 0, ids: null });
    // The 51st person has just come, and the numbers of the server are not here yet.
    const joined = event(6, 'member_added', ['dave']);
    const grown = applyToReceipts(crowd(49), joined, conversation(50, 5), ME);
    expect(of(grown, 51, [joined])).toEqual({ count: 49, ids: null });
  });

  test('neither somebody who came after it nor somebody who has left', () => {
    const joined = event(6, 'member_added', ['dave'], ME);
    const known = small(state('anh', 5, 5), state('thu', 4, 4), state('dave', 9, 9));
    expect(of(known, 4, [joined]).ids).toEqual(['anh']);
    const left = event(7, 'member_left', [], 'anh');
    const after = applyToReceipts(known, left, conversation(4, 6), ME);
    expect(of(after, 3, [joined, left]).ids).toEqual([]);
    // Somebody who left and came back cannot read what was written before (BR-008).
    expect(
      of(known, 4, [event(6, 'member_removed', ['anh']), event(7, 'member_added', ['anh', 'dave'])])
        .ids,
    ).toEqual([]);
  });
});

describe('what frames and messages say about the others (INV-18)', () => {
  const before = conversation(3, 5);

  test('the larger value stays, whatever comes first and however often', async () => {
    const pointer = fc.nat({ max: 20 });
    const frame = fc.tuple(fc.constantFrom('anh', 'thu'), pointer, pointer);
    await fc.assert(
      fc.property(fc.array(frame), (frames) => {
        const after = (all: typeof frames) =>
          all.reduce<Receipts>(
            (known, [id, delivered, read]) =>
              applyReceipt(known, state(id, delivered, read)) ?? known,
            small(state('anh', 3, 1), state('thu', 0, 0)),
          );
        expect(after(frames.toReversed())).toEqual(after([...frames, ...frames]));
      }),
    );
  });

  test('whoever writes has read what came before; I am not one of the others', () => {
    const known = small(state('anh', 2, 1), state('thu', 0, 0));
    const { people } = applyToReceipts(known, message(6, 'anh'), before, ME);
    expect(people).toEqual({ anh: { delivered: 6, read: 6 }, thu: { delivered: 0, read: 0 } });
    expect(applyToReceipts(known, message(6), before, ME).people).toEqual(known.people);
  });

  test('people come and go with the system messages, and an old one brings nobody back', () => {
    const known = small(state('anh', 2, 1), state('thu', 0, 0));
    const added = event(6, 'member_added', ['dave', ME]);
    const came = applyToReceipts(known, added, before, ME);
    expect(came).toMatchObject({
      version: 2,
      people: { anh: { delivered: 6, read: 6 }, dave: { delivered: 5, read: 5 } },
    });
    expect(came.people).not.toHaveProperty(ME);
    const afterAdded = applyToConversation(before, added, ME);
    const removed = event(7, 'member_removed', ['dave']);
    const gone = applyToReceipts(came, removed, afterAdded, ME);
    expect(Object.keys(gone.people ?? {})).toEqual(['anh', 'thu']);
    expect(gone.version).toBe(3);
    const again = applyToReceipts(gone, added, applyToConversation(afterAdded, removed, ME), ME);
    expect(again).toEqual(gone);
  });

  test('a group that becomes large, or is, has to be asked for again when members change', () => {
    const added = event(6, 'member_added', ['dave']);
    expect(applyToReceipts(small(), added, conversation(49, 5), ME).version).toBe(2);
    expect(applyToReceipts(small(), added, conversation(50, 5), ME).version).toBe(1);
    expect(applyToReceipts(large(), added, conversation(60, 5), ME).version).toBe(1);
  });

  test('a receipt that does not fit asks for the state of the server', () => {
    expect(applyReceipt(small(state('anh', 1, 1)), state('dave', 1, 1))).toBeNull();
    expect(applyReceipt(large(), state('anh', 1, 1))).toBeNull();
    expect(applySummary(small(), [count(5, 1, 1)])).toBeNull();
  });
});

describe('an answer of the server', () => {
  test('is about the people who are there; a frame that came before it can be newer', () => {
    const stored = small(state('anh', 5, 5), state('gone', 9, 9));
    expect(receiptsFrom({ items: [state('anh', 5, 2), state('dave', 1, 0)] }, stored, 4)).toEqual({
      version: 4,
      people: { anh: { delivered: 5, read: 5 }, dave: { delivered: 1, read: 0 } },
      counts: null,
    });
  });

  test('takes back numbers that became too large, but not those that came while it was asked for', () => {
    const stored = { ...large(count(1, 50, 50), count(7, 50, 50), count(8, 1, 0)), since: {} };
    const meanwhile = applySummary(stored, [count(8, 9, 3)]);
    const { counts } = receiptsFrom(
      { counts: [count(7, 49, 48), count(8, 2, 2)] },
      meanwhile ?? stored,
      2,
    );
    expect(counts).toEqual({
      1: { delivered: 50, read: 50 }, // Older than what the server counts.
      7: { delivered: 49, read: 48 },
      8: { delivered: 9, read: 3 },
    });
  });
});

describe('my own pointers', () => {
  test('move forward and never back, and the unread count follows (BR-013)', () => {
    const start = conversation(3, 9, { unread_count: 9 });
    const read = withPointers(start, { delivered: 0, read: 7 });
    expect(read.me).toMatchObject({ last_read_seq: 7, last_delivered_seq: 7, unread_count: 2 });
    expect(withPointers(read, { delivered: 6, read: 5 })).toBe(read);
    // Another device has read more than has arrived here.
    const ahead = withPointers(start, { delivered: 11, read: 11 });
    expect(ahead.me.unread_count).toBe(0);
    expect(applyToConversation(ahead, message(10, 'anh'), ME).me.unread_count).toBe(0);
    expect(applyToConversation(ahead, message(12, 'anh'), ME).me.unread_count).toBe(1);
  });

  test('an answer from before I read something does not make it unread again', () => {
    const received = conversation(3, 9, { last_read_seq: 2, unread_count: 7 });
    const stored = withPointers(received, { delivered: 9, read: 9 });
    expect(newerConversation(stored, received).me).toMatchObject({
      last_read_seq: 9,
      unread_count: 0,
    });
    // Also the other way round: the server knows more, although something newer is here.
    const newer = applyToConversation(received, message(10, 'anh'), ME);
    expect(newerConversation(newer, stored).me).toMatchObject({
      last_read_seq: 9,
      unread_count: 1,
    });
    // A new membership begins with its own pointers.
    const again = conversation(3, 9, { joined_at_seq: 8, last_read_seq: 8, unread_count: 1 });
    expect(newerConversation(stored, again)).toBe(again);
  });
});
