import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { createPresence } from './presence';

// STORY-0504: who is online, as the gateway says it (realtime-protocol §5, §7, flow F08).

const id = (number: number) => `0193b0e4-7c1a-7d32-9f0e-${String(number).padStart(12, '0')}`;
const [ANH, HUY] = [id(1), id(2)];
const TS = '2026-12-31T10:00:00.000Z';

function start({ isOpen = true } = {}) {
  const state = { isOpen, isSeen: true };
  const lists: string[][] = [];
  const presence = createPresence({
    canAsk: () => state.isOpen,
    isSeen: () => state.isSeen,
    send: (people) => {
      lists.push(people);
    },
  });
  const tell = (user: string, status: string, seen: string | null = null) => {
    presence.tell({ data: { user_id: user, status, last_seen_at: seen }, ts: TS });
  };
  return { state, lists, presence, tell };
}
const pass = (milliseconds = 1_000) => vi.advanceTimersByTime(milliseconds);

beforeEach(() => {
  vi.useFakeTimers();
});
afterEach(() => {
  vi.useRealTimers();
});

describe('whom it asks for', () => {
  test('everybody on screen, once, and again when they change', () => {
    const { presence, lists } = start();
    const leave = presence.watch(ANH);
    presence.watch(HUY);
    presence.watch(ANH); // In the list and in the header.
    pass();
    expect(lists).toEqual([[ANH, HUY]]);
    leave();
    pass();
    expect(lists).toHaveLength(1); // Still in the other place.
    presence.watch(id(3));
    pass();
    expect(lists.at(-1)).toEqual([ANH, HUY, id(3)]);
  });

  test('nobody any more ends it with an empty list', () => {
    const { presence, lists } = start();
    const leave = presence.watch(ANH);
    pass();
    leave();
    pass();
    expect(lists).toEqual([[ANH], []]);
  });

  test('rows that only pass by are not asked for one by one', () => {
    const { presence, lists } = start();
    for (let row = 0; row < 40; row++) {
      const leave = presence.watch(id(row));
      if (row < 30) leave();
    }
    pass();
    expect(lists).toEqual([Array.from({ length: 10 }, (_, index) => id(30 + index))]);
  });

  test('at most 100, those who came last, and the frame is not too long for the gateway', () => {
    const { presence, lists } = start();
    for (let row = 0; row < 130; row++) presence.watch(id(row));
    pass();
    expect(lists[0]).toHaveLength(100);
    expect(lists[0]).toContain(id(129));
    const data = { user_ids: lists[0] };
    const frame = { v: 1, type: 'presence_subscribe', id: id(0), data };
    expect(JSON.stringify(frame).length).toBeLessThanOrEqual(4096);
  });

  test('nobody without a connection, or when the gateway does not know presence', () => {
    const { state, presence, lists } = start({ isOpen: false });
    presence.watch(ANH);
    pass();
    expect(lists).toEqual([]);
    state.isOpen = true;
    presence.begin();
    expect(lists).toEqual([[ANH]]);
  });

  test('nobody while the page is in the background', () => {
    const { state, presence, lists, tell } = start();
    presence.watch(ANH);
    pass();
    tell(ANH, 'online');
    state.isSeen = false;
    presence.look();
    expect(lists.at(-1)).toEqual([]);
    state.isSeen = true;
    expect(presence.of(ANH)).toBeUndefined(); // It may be old by now.
    presence.look();
    expect(lists.at(-1)).toEqual([ANH]);
  });
});

describe('what it knows', () => {
  test('the last frame about a person counts', () => {
    const { presence, tell } = start();
    presence.watch(ANH);
    pass();
    expect(presence.of(ANH)).toBeUndefined();
    tell(ANH, 'online');
    expect(presence.of(ANH)).toEqual({ status: 'online' });
    tell(ANH, 'offline', '2026-12-31T09:55:00.000Z');
    expect(presence.of(ANH)).toMatchObject({ status: 'offline', age: 300_000 });
    tell(ANH, 'offline');
    expect(presence.of(ANH)).toMatchObject({ status: 'offline', seenAt: null });
  });

  test.each(['hidden', 'busy'])('"%s" shows nothing, and takes away what was there', (status) => {
    const { presence, tell } = start();
    presence.watch(ANH);
    pass();
    tell(ANH, 'online');
    tell(ANH, status, '2026-12-31T09:55:00.000Z');
    expect(presence.of(ANH)).toBeUndefined();
  });

  test('is gone with the connection, and comes back only with an answer', () => {
    const { state, presence, lists, tell } = start();
    presence.watch(ANH);
    pass();
    tell(ANH, 'online');
    const listener = vi.fn();
    presence.subscribe(listener);
    state.isOpen = false;
    presence.end();
    expect(presence.of(ANH)).toBeUndefined();
    expect(listener).toHaveBeenCalledOnce();
    state.isOpen = true;
    presence.begin();
    expect(lists).toEqual([[ANH], [ANH]]);
    expect(presence.of(ANH)).toBeUndefined();
    tell(ANH, 'online');
    expect(presence.of(ANH)).toEqual({ status: 'online' });
  });

  test('somebody who has left the screen is forgotten; a late frame about them too', () => {
    const { presence, tell } = start();
    const leave = presence.watch(ANH);
    presence.watch(HUY);
    pass();
    tell(ANH, 'online');
    leave();
    pass();
    tell(ANH, 'online');
    expect(presence.of(ANH)).toBeUndefined();
  });

  test('"last seen" comes from the clock of the server, and is never in the future', () => {
    vi.setSystemTime('2031-05-05T00:00:00Z'); // The clock of this computer is years ahead.
    const { presence, tell } = start();
    presence.watch(ANH);
    pass();
    tell(ANH, 'offline', '2026-12-31T09:57:00.000Z');
    expect(presence.of(ANH)).toMatchObject({ age: 180_000 });
    tell(ANH, 'offline', '2026-12-31T10:03:00.000Z');
    expect(presence.of(ANH)).toMatchObject({ age: 0 });
  });

  test('a broken frame is ignored', () => {
    const { presence, tell } = start();
    presence.watch(ANH);
    pass();
    presence.tell({ data: { user_id: 7, status: 'online' }, ts: TS });
    tell(ANH, 'offline', 'yesterday');
    expect(presence.of(ANH)).toMatchObject({ status: 'offline', seenAt: null });
  });
});
