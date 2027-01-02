import { elementScroll, useVirtualizer } from '@tanstack/react-virtual';
import {
  useCallback,
  useEffect,
  useLayoutEffect,
  useRef,
  type CSSProperties,
  type ReactNode,
} from 'react';

export interface RowProps {
  ref: (element: HTMLElement | null) => void;
  style: CSSProperties;
  'data-index': number;
}

interface VirtualRowsProps<Row> {
  rows: readonly Row[];
  keyOf: (row: Row) => string;
  /** The element that scrolls; nothing is drawn before it is there. */
  scroller: HTMLElement | null;
  /** How high a row probably is, in pixels, until it has been measured. */
  estimate: number | ((row: Row) => number);
  /** Room above the first row, in pixels. */
  paddingStart?: number;
  /**
   * For a chat: starts at the end and stays there when rows arrive, unless the reader has scrolled away. Then, and when
   * rows are added at the beginning, what they read stays where it is.
   */
  fromEnd?: boolean;
  /** There are more rows after the last one that are not here yet: its end is not a place to be, and nothing follows it. */
  goesOn?: boolean;
  /** The list goes to its end when this changes. */
  goToEnd?: unknown;
  /**
   * Where the reader begins; a chat goes there whenever `id` changes, unless they have moved or were reading further up.
   * `row`: near the top of the screen, or the end when null, or when everything after it fits. `isFinal`: from then on
   * the end stays in sight when rows arrive; `followsFew`: before that, too, but only for a few. Null while nobody
   * reads, or while the place is not known.
   */
  begin?: { id: string; row: number | null; isFinal: boolean; followsFew?: boolean } | null;
  /** The reader has chosen the place, or was not at the end when `begin` became null. */
  onStay?: () => void;
  /** What is on screen, after every change of it, but not on the way to another place. */
  onMove?: (place: { firstRow: number; lastRow: number; isAtEnd: boolean }) => void;
  as?: 'div' | 'ul';
  className?: string | undefined;
  children: (row: Row, props: RowProps, index: number) => ReactNode;
}

/** At most so far from the end, in pixels, still counts as being there. */
const END = 40;
/** In frames: rows that have just been measured can still move the place. */
const STILL = 3;
const distanceToEnd = ({ scrollHeight, scrollTop, clientHeight }: HTMLElement) =>
  scrollHeight - scrollTop - clientHeight;
const AT_END = { id: '', row: null, isFinal: true };

/**
 * Draws only the rows that are on screen, and a few around them (CG-61). The only place that uses the virtualizer, since
 * React Compiler skips the component that calls it; the rows get their data through props.
 */
export function VirtualRows<Row>({ scroller, ...props }: VirtualRowsProps<Row>) {
  return scroller !== null && <Rows {...props} scroller={scroller} />;
}

function Rows<Row>({
  rows,
  keyOf,
  scroller,
  estimate,
  paddingStart = 0,
  fromEnd = false,
  goesOn = false,
  goToEnd,
  begin = AT_END,
  onStay,
  onMove,
  as: List = 'div',
  className,
  children,
}: VirtualRowsProps<Row> & { scroller: HTMLElement }) {
  const isAtEnd = useRef(fromEnd && !goesOn);
  const hasEnd = useRef(!goesOn);
  const isThere = useCallback(() => hasEnd.current && distanceToEnd(scroller) <= END, [scroller]);
  const lastTop = useRef(0);
  /** The reader has chosen the place, so it is not taken from them. */
  const hasMoved = useRef(false);
  /** They have chosen the end, by its button or by writing. */
  const wantsEnd = useRef(false);
  /** The way to another place that has not ended yet. */
  const way = useRef<{ toEnd: boolean } | null>(null);
  const stay = useRef(onStay);
  const isAway = begin === null;
  const hasBegun = useRef(false);
  const isFinal = begin?.isFinal === true;
  const followsFew = begin?.followsFew === true;
  const height = useRef(0);
  const look = useCallback(() => {
    if (way.current?.toEnd === false) return;
    const top = scroller.scrollTop;
    const isNowThere = isThere();
    // On the way down the rows turn out to be higher than estimated, so the end moves away. Only going up leaves it.
    if (isNowThere || top < lastTop.current) {
      if (isAtEnd.current && !isNowThere) {
        hasMoved.current = true;
        stay.current?.();
      }
      isAtEnd.current = isNowThere;
    }
    lastTop.current = top;
  }, [scroller, isThere]);
  const tell = useRef<() => void>(undefined);
  /**
   * After the next frame, not in it: the browser measures the rows that have just come on screen at the end of a frame.
   * Before that they stand where their estimated height puts them, and one that nobody gets to see would count as seen.
   */
  const frame = useRef(0);
  const afterFrame = useRef<number>(undefined);
  const tellSoon = useCallback(() => {
    cancelAnimationFrame(frame.current);
    frame.current = requestAnimationFrame(() => {
      clearTimeout(afterFrame.current);
      afterFrame.current = window.setTimeout(() => tell.current?.());
    });
  }, []);
  const heightOf = (row: Row | undefined) =>
    typeof estimate === 'number' ? estimate : row === undefined ? 0 : estimate(row);
  const heightOfAll = (all: readonly Row[]) => all.reduce((sum, row) => sum + heightOf(row), 0);
  // eslint-disable-next-line react-hooks/incompatible-library -- CG-61: this component exists to keep the call apart.
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroller,
    getItemKey: (index) => {
      const row = rows[index];
      return row === undefined ? index : keyOf(row);
    },
    estimateSize: (index) => heightOf(rows[index]),
    overscan: 8,
    paddingStart,
    anchorTo: fromEnd ? 'end' : 'start',
    scrollPaddingStart: paddingStart,
    ...(fromEnd && {
      initialOffset: () =>
        begin?.row == null
          ? heightOfAll(rows) + paddingStart
          : heightOfAll(rows.slice(0, begin.row)),
    }),
    scrollToFn: (offset, options, instance) => {
      const before = scroller.scrollTop;
      elementScroll(offset, options, instance);
      // When it goes up by itself, because a row is lower than estimated, that is not the reader.
      lastTop.current += Math.min(0, scroller.scrollTop - before);
    },
    onChange: (_, isScrolling) => {
      // Before anything is drawn because of it, or rows that arrive now would take the reader back to the end.
      if (isScrolling) look();
      tellSoon();
    },
  });

  const goTo = useCallback(
    (row: number | null) => {
      const mine = { toEnd: row === null };
      way.current = mine;
      isAtEnd.current = mine.toEnd && hasEnd.current;
      let ended = false;
      const end = () => {
        if (ended || way.current !== mine) return;
        ended = true;
        way.current = null;
        lastTop.current = scroller.scrollTop;
        isAtEnd.current = isThere();
        tellSoon();
      };
      // The library does not notice that it has arrived when nothing had to scroll, as in a short conversation.
      let still = 0;
      const check = () => {
        if (ended || way.current !== mine) return;
        const goal = row === null ? undefined : virtualizer.getOffsetForIndex(row, 'start')?.[0];
        const left = goal === undefined ? distanceToEnd(scroller) : goal - scroller.scrollTop;
        still = Math.abs(left) <= 1 ? still + 1 : 0;
        if (still < STILL) requestAnimationFrame(check);
        else {
          virtualizer.cancelScroll();
          end();
        }
      };
      // Also when the reader takes over on the way.
      if (row === null) virtualizer.scrollToEnd({ onSettled: end });
      else virtualizer.scrollToIndex(row, { align: 'start', onSettled: end });
      requestAnimationFrame(check);
    },
    [virtualizer, scroller, isThere, tellSoon],
  );

  // After everything that is drawn: a row that is measured lower than estimated takes the end, and who is there, up with
  // it. Otherwise, when another row follows before the next look, that would pass for a reader who scrolls up.
  useLayoutEffect(() => {
    if (isAtEnd.current && way.current?.toEnd !== false && isThere())
      lastTop.current = scroller.scrollTop;
  });
  // Before all others, which ask for it.
  useLayoutEffect(() => {
    hasEnd.current = !goesOn;
    if (goesOn) isAtEnd.current = false;
    stay.current = onStay;
  });
  useLayoutEffect(() => {
    tell.current = () => {
      const { range } = virtualizer;
      if (way.current !== null || range === null) return;
      onMove?.({
        firstRow: range.startIndex,
        lastRow: isAtEnd.current ? rows.length - 1 : range.endIndex,
        isAtEnd: isAtEnd.current,
      });
    };
  });
  useEffect(
    () => () => {
      cancelAnimationFrame(frame.current);
      clearTimeout(afterFrame.current);
    },
    [],
  );

  useLayoutEffect(() => {
    if (!fromEnd) return;
    // While older messages arrive, the rows at the upper edge change their height: the first one loses its name or its
    // day, and those before it are measured. All of that is above what is being read, which must not move; the library
    // by itself counts only rows that are completely out of sight.
    virtualizer.shouldAdjustScrollPositionOnItemSizeChange = ({ start }, _, instance) =>
      start < (instance.scrollOffset ?? 0) + 2 * paddingStart;
  }, [fromEnd, virtualizer, paddingStart]);

  useEffect(() => {
    if (!fromEnd) return;
    // Rows that arrive and a composer that grows move the end away without a scroll event, so only the reader can leave
    // it.
    const resized = new ResizeObserver(() => {
      if (isAtEnd.current) goTo(null);
      tellSoon();
    });
    const move = () => {
      hasMoved.current = true;
      stay.current?.();
    };
    const inputs = ['wheel', 'touchmove', 'pointerdown', 'keydown'];
    scroller.addEventListener('scroll', look, { passive: true });
    for (const input of inputs) scroller.addEventListener(input, move, { passive: true });
    resized.observe(scroller);
    return () => {
      scroller.removeEventListener('scroll', look);
      for (const input of inputs) scroller.removeEventListener(input, move);
      resized.disconnect();
    };
  }, [fromEnd, scroller, look, goTo, tellSoon]);

  // Before the next effect, which forgets that the reader was at the end when rows arrive meanwhile.
  useLayoutEffect(() => {
    if (!isAway) {
      hasBegun.current = true;
      return;
    }
    // Before they have begun anywhere there is no place to keep.
    if (!hasBegun.current) return;
    hasMoved.current = !isAtEnd.current;
    if (hasMoved.current) stay.current?.();
    wantsEnd.current = false;
  }, [isAway]);

  useLayoutEffect(() => {
    if (!fromEnd) return;
    tellSoon();
    const grown = scroller.scrollHeight - height.current;
    height.current = scroller.scrollHeight;
    // The reader may have gone up a moment ago, and the browser tells it only with the next frame.
    look();
    if (!isAtEnd.current) return;
    const isLittle = followsFew && grown <= scroller.clientHeight / 2;
    if (isFinal || wantsEnd.current || isLittle) goTo(null);
    // Nobody has seen what arrives now, so it must not count as if they had.
    else if (distanceToEnd(scroller) > END) {
      isAtEnd.current = false;
      way.current = null;
      virtualizer.cancelScroll();
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps -- `isFinal` and `followsFew` alone are no reason to go anywhere.
  }, [fromEnd, scroller, look, goTo, tellSoon, rows]);

  const place = begin?.id;
  useLayoutEffect(() => {
    if (!fromEnd || begin === null) return;
    if (hasMoved.current) tellSoon();
    else goTo(begin.row);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- Once for each place; its row moves with older messages.
  }, [fromEnd, goTo, tellSoon, place]);

  const asked = useRef(goToEnd);
  useLayoutEffect(() => {
    if (!fromEnd || asked.current === goToEnd) return;
    asked.current = goToEnd;
    hasMoved.current = true;
    wantsEnd.current = true;
    goTo(null);
  }, [fromEnd, goTo, goToEnd]);

  return (
    <List
      className={className}
      style={{ position: 'relative', height: virtualizer.getTotalSize() }}
    >
      {virtualizer.getVirtualItems().map(({ index, start }) => {
        const row = rows[index];
        return (
          row !== undefined &&
          children(
            row,
            {
              ref: virtualizer.measureElement,
              'data-index': index,
              style: {
                position: 'absolute',
                top: 0,
                left: 0,
                width: '100%',
                transform: `translateY(${String(start)}px)`,
              },
            },
            index,
          )
        );
      })}
    </List>
  );
}
