import { act, render, screen } from '@testing-library/react';
import { useState } from 'react';
import { afterEach, expect, test, vi } from 'vitest';
import { VirtualRows } from './VirtualRows';

// What only a real layout shows is in web/e2e/. Here 640 px are on screen (test/setup.ts).

/** As a browser measures them: each row has the height of its text, which is not the estimated one. */
const HEIGHTS = [43, 38, 84, 59, 105, 38, 43];
function withRealHeights() {
  vi.spyOn(HTMLElement.prototype, 'offsetHeight', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    const index = this.getAttribute('data-index');
    return index === null ? 640 : (HEIGHTS[Number(index) % HEIGHTS.length] ?? 64);
  });
  // When a list becomes shorter, a browser takes those who are at its end up with it.
  const places = new WeakMap<Element, number>();
  vi.spyOn(HTMLElement.prototype, 'scrollTop', 'get').mockImplementation(function (
    this: HTMLElement,
  ) {
    const place = Math.min(places.get(this) ?? 0, this.scrollHeight - this.clientHeight);
    places.set(this, place);
    return place;
  });
  vi.spyOn(HTMLElement.prototype, 'scrollTop', 'set').mockImplementation(function (
    this: HTMLElement,
    place: number,
  ) {
    places.set(this, place);
  });
}
afterEach(() => {
  vi.restoreAllMocks();
});

function List({ count, onStay }: { count: number; onStay: () => void }) {
  const [scroller, setScroller] = useState<HTMLElement | null>(null);
  return (
    <div ref={setScroller} role="log">
      <VirtualRows
        rows={Array.from({ length: count }, (_, index) => `Row ${String(index + 1)}`)}
        keyOf={(row) => row}
        scroller={scroller}
        estimate={64}
        fromEnd
        onStay={onStay}
      >
        {(row, props) => (
          <p key={row} {...props}>
            {row}
          </p>
        )}
      </VirtualRows>
    </div>
  );
}
const list = () => screen.getByRole('log');
const toEnd = () => list().scrollHeight - list().scrollTop - list().clientHeight;
const frame = () =>
  act(async () => {
    await new Promise(requestAnimationFrame);
  });
/** Until the list has arrived, and the library (150 ms after the last scroll event) does not count it as scrolling. */
const rest = () =>
  act(async () => {
    await new Promise((resolve) => setTimeout(resolve, 250));
  });

test.each([0, 1, 2, 3, 4, 5, 6, 8])(
  'rows that turn out lower or higher do not take the end away, %i frames apart',
  async (pause) => {
    withRealHeights();
    const onStay = vi.fn();
    const { rerender } = render(<List count={30} onStay={onStay} />);
    await rest();
    let count = 30;
    for (let step = 0; step < 24; step++) {
      count += 1 + (step % 3);
      rerender(<List count={count} onStay={onStay} />);
      for (let waited = 0; waited < pause; waited++) await frame();
    }
    await rest();
    expect(toEnd()).toBe(0);
    // Nobody has scrolled.
    expect(onStay).not.toHaveBeenCalled();
  },
);

test('a reader who scrolls up keeps the place, also when rows come before the browser says so', async () => {
  withRealHeights();
  const onStay = vi.fn();
  const { rerender } = render(<List count={30} onStay={onStay} />);
  await rest();
  const place = list().scrollTop - 100;
  list().scrollTop = place;
  rerender(<List count={31} onStay={onStay} />);
  await rest();
  rerender(<List count={33} onStay={onStay} />);
  await rest();
  expect(list().scrollTop).toBe(place);
  expect(onStay).toHaveBeenCalled();
});
