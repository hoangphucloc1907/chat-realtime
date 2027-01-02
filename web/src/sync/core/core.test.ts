import * as fc from 'fast-check';
import { describe, expect, test } from 'vitest';
import type { Schema } from '../../api/generated/contract';
import { applyMessages, applyPage, isHeld, type Held } from './messages';
import { applyToConversation, compareConversations, newerConversation } from './conversations';
import { isTemporary, pauseBefore } from './retry';

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;

const ME = 'me';
const message = (seq: number, version = 0, more: Partial<Message> = {}): Message => ({
  id: `m${String(seq)}`,
  conversation_id: 'c',
  seq,
  mod_seq: version,
  sender_id: seq % 3 === 0 ? ME : 'other',
  type: 'text',
  status: 'completed',
  content: [{ type: 'text', text: `${String(seq)}.${String(version)}` }],
  fallback: null,
  created_at: `2026-12-26T00:00:${String(seq).padStart(2, '0')}Z`,
  ...more,
});
const conversation = (more: Partial<Conversation> = {}, me: Partial<Conversation['me']> = {}) =>
  ({
    id: 'c',
    kind: 'group',
    title: 'Group',
    status: 'active',
    head: { last_seq: 0, last_mod_seq: 0, membership_version: 1 },
    last_activity_at: '2026-12-26T00:00:00Z',
    member_count: 3,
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
    ...more,
  }) satisfies Conversation;

/** A store in memory, used in the same way as the one in IndexedDB. */
function createMemory(start: Held) {
  let held = start;
  const rows = new Map<number, Message>();
  return {
    apply(batch: Message[]) {
      const stored = new Map([...rows].map(([seq, { mod_seq: version }]) => [seq, version]));
      const applied = applyMessages(held, stored, batch);
      held = applied.held;
      for (const row of applied.put) rows.set(row.seq, row);
      return applied.gapAfter;
    },
    result: () => ({ held, rows: [...rows.values()].sort((a, b) => a.seq - b.seq) }),
  };
}

const EMPTY: Held = { joinedAt: 0, first: null, last: 0, hasOlder: false };

/** Every message in one or more versions, some of them several times, in a random order and in random batches. */
const deliveries = fc
  .array(fc.nat({ max: 3 }), { minLength: 1, maxLength: 25 })
  .chain((versions) => {
    const all = versions.flatMap((newest, index) =>
      Array.from({ length: newest + 1 }, (_, version) => message(index + 1, version)),
    );
    return fc.record({
      count: fc.constant(versions.length),
      newest: fc.constant(versions.map((version, index) => message(index + 1, version))),
      order: fc
        .tuple(
          fc.shuffledSubarray(all, { minLength: all.length }),
          fc.array(fc.constantFrom(...all), { maxLength: 20 }),
        )
        .chain(([once, again]) => {
          const both = [...once, ...again];
          return fc.shuffledSubarray(both, { minLength: both.length });
        }),
      batch: fc.integer({ min: 1, max: 6 }),
    });
  });

const inBatches = (all: Message[], size: number) =>
  Array.from({ length: Math.ceil(all.length / size) }, (_, index) =>
    all.slice(index * size, (index + 1) * size),
  );

describe('applying messages (INV-10, realtime-protocol §7)', () => {
  test('any order, any batches and any repetitions lead to the same state', async () => {
    await fc.assert(
      fc.property(deliveries, ({ count, newest, order, batch }) => {
        const memory = createMemory(EMPTY);
        let gap: number | null = null;
        for (const part of inBatches(order, batch)) gap = memory.apply(part);
        expect(memory.result()).toEqual({
          held: { ...EMPTY, first: 1, last: count },
          rows: newest,
        });
        expect(gap).toBeNull();
      }),
      { numRuns: 1000 },
    );
  });

  test('whatever is lost: no gap is ever hidden, and asking after the pointer fills all of them', async () => {
    await fc.assert(
      fc.property(deliveries, fc.iterator(fc.boolean()), (delivery, isLost) => {
        const { count, newest, order, batch } = delivery;
        const memory = createMemory(EMPTY);
        const arrived = order.filter(() => isLost.next().value !== true);
        for (const part of inBatches(arrived, batch)) {
          const gap = memory.apply(part);
          const { held, rows } = memory.result();
          const seqs = new Set(rows.map(({ seq }) => seq));
          for (let seq = 1; seq <= held.last; seq++) expect(seqs.has(seq)).toBe(true);
          expect(seqs.has(held.last + 1)).toBe(false);
          expect(gap).toBe(rows.some(({ seq }) => seq > held.last) ? held.last : null);
        }
        // What the engine does: pages of the server after the pointer, until nothing comes any more.
        for (;;) {
          const { last } = memory.result().held;
          const page = newest.filter(({ seq }) => seq > last).slice(0, 4);
          if (page.length === 0) break;
          memory.apply(page);
          expect(memory.result().held.last).toBeGreaterThan(last);
        }
        expect(memory.result().held).toEqual({ ...EMPTY, first: 1, last: count });
      }),
      { numRuns: 1000 },
    );
  });

  test('nothing from before the read window or before the loaded part is stored', () => {
    const memory = createMemory({ joinedAt: 5, first: null, last: 5, hasOlder: false });
    memory.apply([message(4), message(5), message(6)]);
    expect(memory.result().rows.map(({ seq }) => seq)).toEqual([6]);
    const later = createMemory({ joinedAt: 0, first: 10, last: 9, hasOlder: true });
    later.apply([message(9, 3), message(10)]);
    expect(later.result().rows.map(({ seq }) => seq)).toEqual([10]);
  });

  test('an older page counts only when it reaches the loaded part', () => {
    const held: Held = { joinedAt: 0, first: 10, last: 12, hasOlder: true };
    const older = [8, 9].map((seq) => message(seq));
    const before = { before: 10 };
    expect(applyPage(held, older.toReversed(), true, before)?.held).toEqual({ ...held, first: 8 });
    expect(applyPage(held, [message(7), message(8)], true, before)).toBeNull();
    expect(applyPage(held, [message(7), message(9)], true, before)).toBeNull();
    expect(applyPage(held, [], true, before)?.held).toEqual({ ...held, hasOlder: false });
    expect(applyPage(held, [], true)).toBeNull();
    expect(applyPage(EMPTY, older, true, before)).toBeNull();
    // Of a membership that is over.
    expect(applyPage({ ...held, joinedAt: 8 }, older, true, before)).toBeNull();
  });
});

describe('messages that are apart from the newest ones (STORY-0508)', () => {
  const pageOf = (first: number, last: number) =>
    Array.from({ length: last - first + 1 }, (_, index) => message(first + index));
  const held: Held = { joinedAt: 0, first: 90, last: 99, hasOlder: true };
  const apart = { first: 40, last: 50, hasOlder: true };

  test('stand apart only when they were asked for as such, and take the place of the last ones', () => {
    expect(applyPage(held, pageOf(40, 50), true)).toBeNull();
    const first = applyPage(held, pageOf(40, 50), true, { mayStandApart: true });
    expect(first?.held).toEqual({ ...held, apart });
    expect(first?.dropped).toBeNull();
    const second = applyPage({ ...held, apart }, pageOf(60, 70), true, { mayStandApart: true });
    expect(second?.held.apart).toEqual({ first: 60, last: 70, hasOlder: true });
    expect(second?.dropped).toEqual(apart);
  });

  test('grow at both ends, and never move the pointer of the sync', () => {
    const newer = applyPage({ ...held, apart }, pageOf(51, 60), true);
    expect(newer?.held).toEqual({ ...held, apart: { ...apart, last: 60 } });
    const older = applyPage({ ...held, apart }, pageOf(1, 39), false, { before: 40 });
    expect(older?.held).toEqual({ ...held, apart: { first: 1, last: 50, hasOlder: false } });
    const none = applyPage({ ...held, apart }, [], false, { before: 40 });
    expect(none?.held).toEqual({ ...held, apart: { ...apart, hasOlder: false } });
  });

  test('become one with the newest ones when nothing is missing, from either side', () => {
    const joined = { ...held, first: 40, hasOlder: true, apart: undefined };
    for (const page of [pageOf(51, 89), pageOf(51, 95), pageOf(45, 89), pageOf(51, 120)]) {
      const applied = applyPage({ ...held, apart }, page, true);
      expect(applied?.held).toEqual(joined);
      // Those after the pointer come only with the sync, and those that are here are not older than the page.
      expect(applied?.put.every(({ seq }) => seq < 90)).toBe(true);
    }
    // One message is still missing.
    expect(applyPage({ ...held, apart }, pageOf(51, 88), true)?.held.apart?.last).toBe(88);
  });

  test('get changes like the others, but nothing from the gap is stored', () => {
    const memory = createMemory({ ...held, apart });
    expect(memory.apply([message(45, 7), message(60, 8), message(95, 9), message(39, 10)])).toBe(
      null,
    );
    expect(memory.result().rows.map(({ seq }) => seq)).toEqual([45, 95]);
    expect(memory.result().held).toEqual({ ...held, apart });
    expect([39, 40, 50, 51, 89, 90, 99, 100].map((seq) => isHeld({ ...held, apart }, seq))).toEqual(
      [false, true, true, false, false, true, true, false],
    );
  });

  test('pages in any order: every message between two others is there, or there is a gap', async () => {
    const ranges = fc.array(
      fc.record({ first: fc.integer({ min: 1, max: 99 }), count: fc.integer({ min: 1, max: 30 }) }),
      { maxLength: 12 },
    );
    await fc.assert(
      fc.property(ranges, (pages) => {
        let now: Held = held;
        const rows = new Set(pageOf(90, 99).map(({ seq }) => seq));
        for (const { first, count } of pages) {
          const last = Math.min(99, first + count - 1);
          const applied = applyPage(now, pageOf(first, last), first > 1, { mayStandApart: true });
          expect(applied).not.toBeNull();
          if (applied === null) return;
          const { dropped, put } = applied;
          for (const seq of rows)
            if (dropped && seq >= dropped.first && seq <= dropped.last) rows.delete(seq);
          for (const { seq } of put) rows.add(seq);
          now = applied.held;
          expect(now.last).toBe(99);
          // One comparison for all of them: this runs thousands of times.
          const current = now;
          expect([...rows].sort((a, b) => a - b)).toEqual(
            pageOf(1, 99).flatMap(({ seq }) => (isHeld(current, seq) ? [seq] : [])),
          );
          if (now.apart) expect(now.apart.last + 1).toBeLessThan(now.first ?? 0);
          expect((now.apart ?? now).hasOlder).toBe((now.apart ?? now).first !== 1);
        }
      }),
      { numRuns: 1000 },
    );
  });
});

describe('the summary of a conversation', () => {
  const apply = (from: Conversation, ...messages: Message[]) =>
    messages.reduce((before, next) => applyToConversation(before, next, ME), from);
  const event = (seq: number, name: string, more: object) =>
    message(seq, 0, {
      type: `system.${name}`,
      sender_id: 'other',
      content: [{ type: 'system', event: name, actor_id: 'other', ...more } as never],
    });

  test('a new message moves it up and counts as unread; an own one reads everything before', () => {
    const after = apply(conversation(), message(1), message(2));
    expect(after).toMatchObject({
      head: { last_seq: 2 },
      last_activity_at: message(2).created_at,
      last_message: { seq: 2 },
      me: { unread_count: 2, last_read_seq: 0 },
    });
    expect(apply(after, message(3)).me).toMatchObject({
      unread_count: 0,
      last_read_seq: 3,
      last_delivered_seq: 3,
    });
  });

  test('the same message again, or an older one, changes nothing', () => {
    const after = apply(conversation(), message(1), message(2));
    expect(apply(after, message(2), message(1))).toBe(after);
  });

  test('only what came before joining counts as unread', () => {
    const joined = conversation(
      { head: { last_seq: 7, last_mod_seq: 0, membership_version: 1 } },
      { joined_at_seq: 7 },
    );
    expect(apply(joined, message(8)).me.unread_count).toBe(1);
  });

  test('a former member learns nothing about how it goes on (BR-008)', () => {
    const left = conversation({}, { left_at_seq: 0 });
    expect(apply(left, message(1))).toBe(left);
  });

  test('a recalled last message changes the preview and the number of changes only', () => {
    const before = apply(conversation(), message(1), message(2));
    const after = apply(before, message(2, 1, { content: null }));
    expect(after).toEqual({
      ...before,
      head: { ...before.head, last_mod_seq: 1 },
      last_message: message(2, 1, { content: null }),
    });
    // An answer of the server from before the change does not take it back.
    expect(newerConversation(after, before)).toBe(after);
  });

  test('changes of the members count once, also when they arrive again', () => {
    const added = event(1, 'member_added', { target_ids: ['a', 'b'] });
    const removed = event(2, 'member_removed', { target_ids: ['a'] });
    const left = event(3, 'member_left', {});
    const after = apply(conversation(), added, added, removed, left, removed);
    expect(after).toMatchObject({ member_count: 3, head: { membership_version: 4 } });
  });

  test('roles follow the system messages about me', () => {
    const admin = event(1, 'role_changed', { target_ids: [ME], data: { role: 'admin' } });
    const other = event(2, 'role_changed', { target_ids: ['a'], data: { role: 'member' } });
    const unknown = event(3, 'role_changed', { target_ids: [ME], data: { role: 'king' } });
    expect(apply(conversation(), admin, other, unknown)).toMatchObject({
      head: { membership_version: 4 },
      me: { role: 'admin' },
    });
    const toMe = event(1, 'owner_transferred', { target_ids: [ME] });
    expect(apply(conversation(), toMe).me.role).toBe('owner');
    const fromMe = event(1, 'owner_transferred', { actor_id: ME, target_ids: ['a'] });
    expect(apply(conversation({}, { role: 'owner' }), fromMe).me.role).toBe('admin');
  });

  test.each([
    ['unknown here', undefined, {}, 'received'],
    ['more messages', { last_seq: 5 }, { last_seq: 6 }, 'received'],
    ['as many messages', { last_seq: 5 }, { last_seq: 5 }, 'received'],
    ['older than an event', { last_seq: 6 }, { last_seq: 5 }, 'stored'],
    ['a new membership', { last_seq: 9 }, { last_seq: 5, joined_at_seq: 5 }, 'received'],
    ['an earlier membership', { joined_at_seq: 5 }, { last_seq: 9, left_at_seq: 4 }, 'stored'],
    ['the end of the membership', { last_seq: 9 }, { last_seq: 8, left_at_seq: 8 }, 'received'],
    ['from before the end', { left_at_seq: 8, last_seq: 8 }, { last_seq: 9 }, 'stored'],
  ] as const)('which state counts: %s', (_, stored, received, expected) => {
    const make = ({
      last_seq: last = 0,
      ...me
    }: { last_seq?: number } & Partial<Conversation['me']>) =>
      conversation({ head: { last_seq: last, last_mod_seq: 0, membership_version: 1 } }, me);
    const both = { stored: stored && make(stored), received: make(received) };
    expect(newerConversation(both.stored, both.received)).toBe(both[expected]);
  });

  test('own settings follow their own number of changes, whichever state has the newer messages', () => {
    const at = (last: number, me: Partial<Conversation['me']>) =>
      conversation({ head: { last_seq: last, last_mod_seq: 0, membership_version: 1 } }, me);
    const muted = { settings_version: 2, muted_until: 'infinity' } as const;
    const off = { settings_version: 3, muted_until: null };
    // A message came before the news of the other device.
    expect(newerConversation(at(6, {}), at(5, muted))).toMatchObject({
      head: { last_seq: 6 },
      me: muted,
    });
    // An answer that is older than the last change, with or without a newer message.
    expect(newerConversation(at(5, off), at(5, muted)).me).toMatchObject(off);
    expect(newerConversation(at(5, off), at(6, muted))).toMatchObject({
      head: { last_seq: 6 },
      me: off,
    });
    expect(newerConversation(at(5, muted), at(5, off)).me).toMatchObject(off);
  });

  test('the list has the order of the server: pinned, then activity to the microsecond, then ID', async () => {
    const at = (id: string, activity: string, pinned: string | null = null) =>
      conversation(
        { id, last_activity_at: `2026-12-26T00:00:${activity}Z` },
        { pinned_at: pinned },
      );
    const sorted = [
      at('p2', '01', '2026-12-01T00:00:00Z'),
      at('p1', '00', '2026-12-25T00:00:00Z'),
      at('e', '03'),
      at('d', '02.123457'),
      at('c', '02.12345'),
      at('b', '02'),
      at('a', '02'),
    ];
    await fc.assert(
      fc.property(fc.shuffledSubarray(sorted, { minLength: sorted.length }), (any) => {
        expect(any.toSorted(compareConversations)).toEqual(sorted);
      }),
    );
  });
});

describe('trying again (ADR-0008)', () => {
  test('waits at most 1, 2, 4 … 30 s, and at least as long as the server says', () => {
    const longest = [1, 2, 3, 5, 6, 60].map((attempts) =>
      pauseBefore(attempts, { code: 'network' }, 1),
    );
    expect(longest).toEqual([1_000, 2_000, 4_000, 16_000, 30_000, 30_000]);
    expect(pauseBefore(9, { code: 'network' }, 0)).toBe(0);
    expect(pauseBefore(1, { code: 'rate_limited', retryAfterSeconds: 7 }, 0)).toBe(7_000);
  });

  test.each([
    ['no answer', { code: 'network' }, true],
    ['a page of something in between with 200', { code: 'unknown' }, true],
    ['a server error with a code of its own', { code: 'hook_timeout', status: 503 }, true],
    ['too many requests', { code: 'rate_limited', status: 429 }, true],
    ['an expired token', { code: 'unauthorized', status: 401 }, true],
    ['the 404 of the proxy while no api runs', { code: 'unknown', status: 404 }, true],
    ['a refusal', { code: 'not_found', status: 404 }, false],
    ['a page of a firewall', { code: 'unknown', status: 403 }, false],
  ])('%s: tried again by itself %j %s', (_, answer, expected) => {
    expect(isTemporary(answer)).toBe(expected);
  });
});
