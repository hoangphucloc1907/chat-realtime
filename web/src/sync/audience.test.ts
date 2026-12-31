import { beforeEach, expect, test, vi } from 'vitest';
import { createAudience } from './audience';
import type { PresenceNews } from './presence';

// STORY-0405: the tabs of a browser share one list of at most 100 people (realtime-protocol §12).

const people = (from: number, count: number) =>
  Array.from({ length: count }, (_, index) => `p${String(from + index)}`);
let asked: string[][];
let told: PresenceNews[];
let audience: ReturnType<typeof createAudience>;
const online = (id: string): PresenceNews => ({ data: { user_id: id, status: 'online' }, ts: 't' });

beforeEach(() => {
  asked = [];
  told = [];
  audience = createAudience({
    ask: (list) => asked.push(list),
    tell: (news) => told.push(news),
  });
});

test('everybody on screen in any tab, each once, and only when that changes', () => {
  audience.set('a', ['anh', 'thu']);
  audience.set('b', ['thu', 'huy']);
  audience.set('c', ['thu']);
  expect(asked).toEqual([
    ['anh', 'thu'],
    ['anh', 'thu', 'huy'],
  ]);
  audience.set('b', []);
  expect(asked.at(-1)).toEqual(['anh', 'thu']);
});

test('at most 100: those of the tab that has changed last stay, and nobody shows the others any more', () => {
  audience.set('a', people(0, 80));
  audience.hear(online('p0'));
  told.length = 0;
  audience.set('b', people(200, 60));
  const list = asked.at(-1) ?? [];
  expect(list).toHaveLength(100);
  expect(list).toEqual(expect.arrayContaining(people(200, 60)));
  expect(told.map(({ data }) => data)).toEqual(
    people(0, 40).map((id) => ({ user_id: id, status: 'hidden' })),
  );
  // They come back when there is room again.
  audience.set('b', []);
  expect(asked.at(-1)).toEqual(expect.arrayContaining(people(0, 80)));
});

test('a tab that only says that it is still there does not count as changed', () => {
  audience.set('a', people(0, 80));
  audience.set('b', people(200, 60));
  const before = asked.length;
  for (let round = 0; round < 3; round++) {
    audience.sweep();
    audience.set('b', people(200, 60));
    audience.set('a', people(0, 80));
  }
  expect(asked).toHaveLength(before);
  expect(asked.at(-1)).toEqual(expect.arrayContaining(people(200, 60)));
});

test('a tab that asks later learns what is known, and how old it is', () => {
  vi.useFakeTimers({ toFake: ['performance'] });
  try {
    audience.set('a', ['anh']);
    audience.hear(online('anh'));
    audience.hear(online('somebody else'));
    expect(told).toEqual([online('anh')]);
    vi.advanceTimersByTime(5_000);
    audience.set('b', ['anh']);
    expect(told.at(-1)).toEqual({ ...online('anh'), ago: 5_000 });
    expect(asked).toHaveLength(1);
    audience.set('b', ['anh']); // Only says that it is still there.
    expect(told).toHaveLength(2);
  } finally {
    vi.useRealTimers();
  }
});

test('a tab that has crashed is forgotten after two rounds, one that answers is not', () => {
  audience.set('a', ['anh']);
  audience.set('b', ['thu']);
  audience.sweep();
  audience.set('a', ['anh']);
  expect(asked.at(-1)).toHaveLength(2);
  audience.sweep();
  expect(asked.at(-1)).toEqual(['anh']);
});

test('another connection begins with nothing', () => {
  audience.set('a', ['anh']);
  audience.hear(online('anh'));
  audience.forget();
  told.length = 0;
  audience.set('b', ['anh']);
  expect(asked).toEqual([['anh'], ['anh']]);
  expect(told).toEqual([]);
});
