import { useVirtualizer } from '@tanstack/react-virtual';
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
  estimate: number;
  /** Room above the first row, in pixels. */
  paddingStart?: number;
  /**
   * For a chat: starts at the end and stays there when rows arrive, unless the reader has scrolled away. Then, and when
   * rows are added at the beginning, what they read stays where it is.
   */
  fromEnd?: boolean;
  /** The list goes to its end when this changes. */
  goToEnd?: unknown;
  onMove?: (place: { firstRow: number; lastRow: number; isAtEnd: boolean }) => void;
  as?: 'div' | 'ul';
  className?: string | undefined;
  children: (row: Row, props: RowProps, index: number) => ReactNode;
}

/** At most so far from the end, in pixels, still counts as being there. */
const END = 40;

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
  goToEnd,
  onMove,
  as: List = 'div',
  className,
  children,
}: VirtualRowsProps<Row> & { scroller: HTMLElement }) {
  const isAtEnd = useRef(fromEnd);
  const lastTop = useRef(0);
  const look = useCallback(() => {
    const top = scroller.scrollTop;
    const isThere = scroller.scrollHeight - top - scroller.clientHeight <= END;
    // On the way down the rows turn out to be higher than estimated, so the end moves away. Only going up leaves it.
    if (isThere || top < lastTop.current) isAtEnd.current = isThere;
    lastTop.current = top;
  }, [scroller]);
  // eslint-disable-next-line react-hooks/incompatible-library -- CG-61: this component exists to keep the call apart.
  const virtualizer = useVirtualizer({
    count: rows.length,
    getScrollElement: () => scroller,
    getItemKey: (index) => {
      const row = rows[index];
      return row === undefined ? index : keyOf(row);
    },
    estimateSize: () => estimate,
    overscan: 8,
    paddingStart,
    anchorTo: fromEnd ? 'end' : 'start',
    ...(fromEnd && { initialOffset: () => rows.length * estimate + paddingStart }),
    onChange: (instance, isScrolling) => {
      // Before anything is drawn because of it, or rows that arrive now would take the reader back to the end.
      if (isScrolling) look();
      const { startIndex = 0, endIndex = 0 } = instance.range ?? {};
      onMove?.({ firstRow: startIndex, lastRow: endIndex, isAtEnd: isAtEnd.current });
    },
  });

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
      if (isAtEnd.current) virtualizer.scrollToEnd();
    });
    scroller.addEventListener('scroll', look, { passive: true });
    resized.observe(scroller);
    return () => {
      scroller.removeEventListener('scroll', look);
      resized.disconnect();
    };
  }, [fromEnd, virtualizer, scroller, look]);

  useLayoutEffect(() => {
    if (!fromEnd) return;
    // The reader may have gone up a moment ago, and the browser tells it only with the next frame.
    look();
    if (isAtEnd.current) virtualizer.scrollToEnd();
  }, [fromEnd, virtualizer, look, rows]);

  useLayoutEffect(() => {
    if (!fromEnd) return;
    isAtEnd.current = true;
    virtualizer.scrollToEnd();
  }, [fromEnd, virtualizer, goToEnd]);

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
