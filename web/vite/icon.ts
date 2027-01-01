// The icon of the installed app: the mark of the product on the ground of the account screens, as in the approved sketch.
import { readFileSync } from 'node:fs';
import { MARK } from '../src/shared/mark.ts';

const tokens = readFileSync(new URL('../src/shared/styles/tokens.css', import.meta.url), 'utf8');

/** Both themes of a colour in tokens.css. */
export function colour(name: string) {
  const found = new RegExp(`--${name}: light-dark\\((#\\w{6}), (#\\w{6})\\)`).exec(tokens);
  if (found?.[1] === undefined || found[2] === undefined) throw new Error(`No colour ${name}`);
  return { light: found[1], dark: found[2] };
}

/**
 * The ground fills the whole square: iOS rounds the corners itself, and Android cuts a circle of 80% (maskable). The mark
 * stays inside that circle, so one drawing is right for every size and purpose.
 */
export function iconSvg() {
  const { size, path, dot } = MARK;
  const room = 13;
  const field = size + 2 * room;
  const ground = colour('account').light;
  const ink = colour('on-accent').light;
  return (
    `<svg xmlns="http://www.w3.org/2000/svg" viewBox="${[-room, -room, field, field].join(' ')}">` +
    `<path fill="${ground}" d="M-${String(room)}-${String(room)}h${String(field)}v${String(field)}h-${String(field)}z"/>` +
    `<path fill="${ink}" d="${path}"/>` +
    `<circle fill="${ground}" cx="${String(dot.cx)}" cy="${String(dot.cy)}" r="${String(dot.r)}"/></svg>\n`
  );
}

/** Made by `npm run icons`, which has to run again when the mark or its colours change (e2e/installable.e2e.ts checks). */
export const PNG_ICONS = [
  { file: 'icon-192.png', size: 192 },
  { file: 'icon-512.png', size: 512 },
  { file: 'apple-touch-icon.png', size: 180 },
];
