import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { learnServerTime, serverNow, useIsAhead } from './serverClock';

const NOW = Date.parse('2027-01-02T10:00:00Z');
const after = (minutes: number) => new Date(NOW + minutes * 60_000).toISOString();

beforeEach(() => {
  vi.useFakeTimers({ now: NOW });
});
afterEach(() => {
  learnServerTime(new Date().toISOString());
  vi.useRealTimers();
});

test('a moment ends by itself, without a reload', () => {
  const { result } = renderHook(() => useIsAhead(after(60)));
  expect(result.current).toBe(true);
  act(() => {
    vi.advanceTimersByTime(59 * 60_000);
  });
  expect(result.current).toBe(true);
  act(() => {
    vi.advanceTimersByTime(65_000);
  });
  expect(result.current).toBe(false);
});

test('a computer that was asleep notices it when somebody comes back', () => {
  const { result } = renderHook(() => useIsAhead(after(60)));
  vi.setSystemTime(NOW + 9 * 60 * 60_000); // No timer has run meanwhile.
  act(() => {
    document.dispatchEvent(new Event('visibilitychange'));
  });
  expect(result.current).toBe(false);
});

test.each([-3 * 60, 3 * 60])('a clock that is wrong by %i minutes changes nothing', (wrong) => {
  vi.setSystemTime(NOW + wrong * 60_000);
  learnServerTime(after(0));
  expect(serverNow()).toBe(NOW);
  const { result } = renderHook(() => [useIsAhead(after(5)), useIsAhead(after(-5))]);
  expect(result.current).toEqual([true, false]);
});

test('what is no time is not learned, and no moment is never ahead', () => {
  learnServerTime('soon');
  expect(serverNow()).toBe(NOW);
  expect(renderHook(() => useIsAhead(null)).result.current).toBe(false);
});
