import { act, renderHook } from '@testing-library/react';
import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import { useToday } from './useToday';

beforeEach(() => {
  vi.useFakeTimers();
});
afterEach(() => {
  vi.useRealTimers();
});

test.each([
  ['the page becomes visible', () => document.dispatchEvent(new Event('visibilitychange'))],
  ['the window gets the focus', () => window.dispatchEvent(new Event('focus'))],
  ['a minute has passed', () => vi.advanceTimersByTime(60_000)],
])('notices the next day when %s', (_, happens) => {
  vi.setSystemTime(new Date('2026-12-23T22:00:00'));
  const { result } = renderHook(useToday);
  vi.setSystemTime(new Date('2026-12-24T08:00:00'));
  act(() => {
    happens();
  });
  expect(new Date(result.current)).toEqual(new Date('2026-12-24T00:00:00'));
});
