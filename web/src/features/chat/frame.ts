import type { CSSProperties } from 'react';

/** design.md §3: how large a picture is among the messages, in pixels. */
const WIDEST = 360;
const HIGHEST = 320;
const NARROWEST = 120;
const LOWEST = 80;
/** ASSUMPTION: of a picture whose size nobody knows yet. */
const UNKNOWN = { width: 280, height: 187 };

const between = (least: number, value: number, most: number) =>
  Math.min(Math.max(value, least), most);

/**
 * The size of a picture among the messages, known before the picture is there, so that nothing moves when it comes. Never
 * enlarged; a very long one is cut, and the viewer shows all of it.
 */
export function frameOf(width: number | null | undefined, height: number | null | undefined) {
  if (!width || !height) return { ...UNKNOWN, isSmall: false };
  const scale = Math.min(1, WIDEST / width, HIGHEST / height);
  return {
    width: Math.round(between(NARROWEST, width * scale, WIDEST)),
    height: Math.round(between(LOWEST, height * scale, HIGHEST)),
    /** It has less than the space that a picture takes at least. */
    isSmall: width < NARROWEST && height < LOWEST,
  };
}

export const styleOf = ({ width, height }: { width: number; height: number }) =>
  ({
    '--width': `${String(width)}px`,
    '--ratio': `${String(width)} / ${String(height)}`,
  }) as CSSProperties;
