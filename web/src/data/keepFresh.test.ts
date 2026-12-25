import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { keepFresh } from './keepFresh';

const pass = (milliseconds: number) => vi.advanceTimersByTimeAsync(milliseconds);
const show = (visibility: 'visible' | 'hidden') =>
  vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(visibility);

let stop: () => void = () => undefined;
function start(load: () => Promise<void>) {
  stop = keepFresh(load);
}

beforeEach(() => {
  vi.useFakeTimers();
});
afterEach(() => {
  stop();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

test.each([
  ['the window gets the focus', () => window.dispatchEvent(new Event('focus'))],
  ['the network is back', () => window.dispatchEvent(new Event('online'))],
  ['the page becomes visible', () => document.dispatchEvent(new Event('visibilitychange'))],
])('loads at once when %s, and then 15 s later', async (_, happens) => {
  const load = vi.fn(() => Promise.resolve());
  start(load);
  await pass(10_000);
  expect(load).toHaveBeenCalledTimes(1);
  happens();
  await pass(14_999);
  expect(load).toHaveBeenCalledTimes(2);
  await pass(1);
  expect(load).toHaveBeenCalledTimes(3);
});

test('waits while nobody looks at the page', async () => {
  show('hidden');
  const load = vi.fn(() => Promise.resolve());
  start(load);
  await pass(60_000);
  expect(load).not.toHaveBeenCalled();
});

test('does not start a second load while one is running', async () => {
  const load = vi.fn(() => new Promise<void>(() => undefined));
  start(load);
  window.dispatchEvent(new Event('focus'));
  await pass(60_000);
  expect(load).toHaveBeenCalledTimes(1);
});

test('goes on after a load that throws', async () => {
  const load = vi.fn(() => Promise.reject(new Error('Unexpected')));
  start(load);
  await pass(30_000);
  expect(load).toHaveBeenCalledTimes(3);
});

test('after stopping, neither the timer nor an event loads', async () => {
  const load = vi.fn(() => Promise.resolve());
  start(load);
  await pass(1_000);
  stop();
  for (const name of ['focus', 'online']) window.dispatchEvent(new Event(name));
  document.dispatchEvent(new Event('visibilitychange'));
  await pass(60_000);
  expect(load).toHaveBeenCalledTimes(1);
});

test('a load that ends after stopping is the last one', async () => {
  let finish: () => void = () => undefined;
  const load = vi.fn(
    () =>
      new Promise<void>((resolve) => {
        finish = resolve;
      }),
  );
  start(load);
  stop();
  finish();
  await pass(60_000);
  expect(load).toHaveBeenCalledTimes(1);
});
