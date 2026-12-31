import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { FakeChannel, withoutTurns } from '../test/tabs';
import { createTurns, type TurnNews } from './turns';

// STORY-0405: one tab at a time, also when the browser has frozen the one whose turn it is.

const stops: (() => void)[] = [];
/** A tab that wants the turn. `log` has every time that it got it. */
function openTab(name: string, log: string[], work = () => new Promise<void>(() => undefined)) {
  const channel = new FakeChannel('turns');
  const turns = createTurns((news) => {
    channel.postMessage(news);
  });
  channel.addEventListener('message', (event) => {
    turns.hear((event as MessageEvent<TurnNews>).data);
  });
  const tab = {
    turns,
    channel,
    /** It believes that it is its turn. */
    isActive: false,
    take: () =>
      turns.take('it', async (lost) => {
        log.push(name);
        tab.isActive = true;
        lost.addEventListener('abort', () => {
          tab.isActive = false;
        });
        await work();
        tab.isActive = false;
      }),
    close: () => {
      turns.close();
      channel.close();
    },
  };
  void tab.take();
  stops.push(tab.close);
  return tab;
}
const pass = (milliseconds: number) => vi.advanceTimersByTimeAsync(milliseconds);

beforeEach(() => {
  vi.useFakeTimers();
});
afterEach(() => {
  for (const stop of stops.splice(0)) stop();
  vi.useRealTimers();
});

test('tabs that start at the same moment: one has the turn, and when it closes the next one', async () => {
  const log: string[] = [];
  const [a, b] = [openTab('a', log), openTab('b', log), openTab('c', log)];
  await pass(0);
  expect(log).toEqual(['a']);
  a.close();
  await pass(0);
  expect(log).toEqual(['a', 'b']);
  b.close();
  await pass(0);
  expect(log).toEqual(['a', 'b', 'c']);
});

test('nobody takes the turn of a tab that answers, however long it has it', async () => {
  const log: string[] = [];
  openTab('a', log);
  openTab('b', log);
  openTab('c', log);
  await pass(3_600_000);
  expect(log).toEqual(['a']);
});

test('a frozen tab loses its turn within 25 s, to one of the others, and gets in line again', async () => {
  const log: string[] = [];
  const a = openTab('a', log);
  const [b, c] = [openTab('b', log), openTab('c', log)];
  await pass(60_000);
  a.channel.freeze();
  // The last answer may have come a moment ago.
  await pass(25_000 + 10);
  expect(log).toHaveLength(2);
  expect([b.isActive, c.isActive].filter(Boolean)).toHaveLength(1);
  a.channel.thaw();
  await pass(600_000);
  expect(log).toHaveLength(2);
  expect(a.isActive).toBe(false);
  (b.isActive ? b : c).close();
  await pass(0);
  (b.isActive ? b : c).close();
  await pass(0);
  expect(log.at(-1)).toBe('a');
  expect(a.isActive).toBe(true);
});

test('one answer that is missing is not enough', async () => {
  const random = vi.spyOn(Math, 'random').mockReturnValue(0);
  const log: string[] = [];
  const a = openTab('a', log);
  openTab('b', log);
  await pass(10_500); // It has asked, and got an answer.
  a.channel.freeze();
  await pass(16_500); // It has asked after 20 s, and again after 25 s.
  a.channel.thaw();
  await pass(600_000);
  expect(log).toEqual(['a']);
  random.mockRestore();
});

test('a tab that is told that it will be frozen passes the turn on at once', async () => {
  const log: string[] = [];
  const a = openTab('a', log);
  openTab('b', log);
  await pass(0);
  a.turns.pause();
  expect(a.isActive).toBe(false);
  await pass(0);
  expect(log).toEqual(['a', 'b']);
  a.turns.resume();
  await pass(600_000);
  expect(log).toEqual(['a', 'b']);
});

test('a tab that is frozen while it waits is left out', async () => {
  const log: string[] = [];
  const a = openTab('a', log);
  const b = openTab('b', log);
  openTab('c', log);
  await pass(0);
  b.turns.pause();
  a.close();
  await pass(0);
  expect(log).toEqual(['a', 'c']);
});

test('work that is done or fails is not done again', async () => {
  const log: string[] = [];
  openTab('a', log, () => Promise.resolve());
  openTab('b', log, () => Promise.reject(new Error('No')));
  await pass(60_000);
  expect(log).toEqual(['a', 'b']);
});

test('a page that is closing gets no locks, and does not ask for ever', async () => {
  const request = vi
    .spyOn(navigator.locks, 'request')
    .mockRejectedValue(new DOMException('Closing', 'InvalidStateError'));
  openTab('a', []);
  await pass(60_000);
  expect(request).toHaveBeenCalledOnce();
  request.mockRestore();
});

test('without Web Locks every tab has its own turn', async () => {
  withoutTurns();
  const log: string[] = [];
  const a = openTab('a', log);
  openTab('b', log);
  await pass(60_000);
  expect(log).toEqual(['a', 'b']);
  a.close();
  expect(a.isActive).toBe(false);
});
