import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { createVisibility } from './visibility';

// STORY-0505, BR-020: the browser is in front of somebody while any of its tabs is.

let sent: string[];
let visibility: ReturnType<typeof createVisibility>;
beforeEach(() => {
  vi.useFakeTimers();
  sent = [];
  visibility = createVisibility((state) => sent.push(state));
});
afterEach(() => {
  vi.useRealTimers();
});

test('a new connection hears that a tab is visible, and nothing when none is', () => {
  visibility.begin();
  expect(sent).toEqual([]); // The gateway takes it for hidden.
  visibility.set('a', true);
  visibility.end();
  visibility.begin();
  expect(sent).toEqual(['visible', 'visible']);
});

test('from one tab to another nothing is sent, and several visible tabs count once', () => {
  visibility.begin();
  visibility.set('a', true);
  for (let turn = 0; turn < 10; turn++) {
    visibility.set('a', false);
    vi.advanceTimersByTime(50);
    visibility.set('b', true);
    vi.advanceTimersByTime(5_000);
    visibility.set('b', false);
    visibility.set('a', true);
    visibility.set('a', true);
  }
  visibility.set('b', true); // Two windows beside each other.
  visibility.set('a', false);
  vi.advanceTimersByTime(5_000);
  expect(sent).toEqual(['visible']);
});

test('when the last one is hidden, that is sent once', () => {
  visibility.begin();
  visibility.set('a', true);
  visibility.set('a', false);
  visibility.set('b', false);
  vi.advanceTimersByTime(1_000);
  visibility.set('b', false);
  vi.advanceTimersByTime(5_000);
  expect(sent).toEqual(['visible', 'hidden']);
});

test('without a connection nothing is sent, also not later what is over by then', () => {
  visibility.set('a', true);
  visibility.begin();
  visibility.set('a', false);
  visibility.end();
  vi.advanceTimersByTime(5_000);
  visibility.begin();
  vi.advanceTimersByTime(5_000);
  expect(sent).toEqual(['visible']);
});

test('a gateway that has dropped frames hears the state once more', () => {
  visibility.repeat();
  vi.advanceTimersByTime(5_000);
  expect(sent).toEqual([]); // There is no connection.
  visibility.begin();
  visibility.set('a', true);
  visibility.set('a', false);
  vi.advanceTimersByTime(1_000);
  visibility.repeat();
  visibility.repeat();
  vi.advanceTimersByTime(5_000);
  expect(sent).toEqual(['visible', 'hidden', 'hidden']);
});

test('a tab that says nothing for two rounds has crashed; one that answers stays', () => {
  visibility.begin();
  visibility.set('a', true);
  visibility.set('b', true);
  visibility.sweep();
  visibility.set('b', true);
  visibility.sweep();
  vi.advanceTimersByTime(5_000);
  expect(sent).toEqual(['visible']);
  visibility.sweep();
  vi.advanceTimersByTime(1_000);
  expect(sent).toEqual(['visible', 'hidden']);
});
