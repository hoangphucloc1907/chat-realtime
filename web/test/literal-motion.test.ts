// design.md §2: durations and easing have names in tokens.css; components only use the names. Like literal-colours.test.ts.
import { globSync, readFileSync } from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vitest';

const src = path.join(import.meta.dirname, '../src');
const TOKENS = 'shared/styles/tokens.css';

const TIME = /(?<![\w.#-])[+-]?(?:\d+\.?\d*|\.\d+)m?s(?![\w-])/gi;
const EASING =
  /(?<![\w-])(?:(?:cubic-bezier|steps|linear)\([^)]*\)|(?:ease(?:-in)?(?:-out)?|linear|step-(?:start|end))(?![\w(-]))/gi;

function inCss(text: string) {
  const css = text.replace(/\/\*[^]*?\*\/|url\([^)]*\)|"[^"]*"|'[^']*'/g, ' ');
  return [...css.matchAll(/([\w-]+)\s*:([^;{}]+)(?=[;}])/g)].flatMap(
    ([, name = '', value = '']) => [
      ...(value.match(TIME) ?? []),
      // Elsewhere "linear" is part of a gradient; a value of its own could be used by any of these.
      ...(/^(?:--|(?:-webkit-)?(?:animation|transition))/.test(name)
        ? (value.match(EASING) ?? [])
        : []),
    ],
  );
}

/** The rule for reduced motion is CSS, so it does not reach effects that a script runs. */
const inScript = (text: string) =>
  text
    .replace(/\/\*[^]*?\*\/|(?<!:)\/\/.*/g, ' ')
    .match(
      /\.animate\(|startViewTransition\(|behavior:\s*['"]smooth['"]|\b(?:animation|transition)\w*:\s*[`'"][^`'"]*/g,
    ) ?? [];

const literalMotion = (file: string, text: string) =>
  file.endsWith('.css') ? inCss(text) : inScript(text);

test('no file under src/ writes a duration or an easing of its own', () => {
  const files = globSync('**/*.{css,ts,tsx}', { cwd: src })
    .map((file) => file.replaceAll('\\', '/'))
    .filter((file) => !/\.test\.tsx?$|^test\/|generated\//.test(file));
  expect(files).toContain(TOKENS);
  const found = files
    .filter((file) => file !== TOKENS)
    .map((file) => [file, literalMotion(file, readFileSync(path.join(src, file), 'utf8'))] as const)
    .filter(([, motion]) => motion.length > 0);
  expect(Object.fromEntries(found)).toEqual({});
});

test.each([
  ['a.css', '.a { animation: rise 200ms var(--ease-move); }', ['200ms']],
  ['a.css', '.a { transition: opacity .2s ease-in-out }', ['.2s', 'ease-in-out']],
  [
    'a.css',
    '.a { animation: x var(--motion-move) cubic-bezier(0.2, 0.8, 0.2, 1); }',
    ['cubic-bezier(0.2, 0.8, 0.2, 1)'],
  ],
  ['a.css', '.a { --own: 1s; transition-delay: 0s; }', ['1s', '0s']],
  ['a.tsx', 'row.animate([{ opacity: 0 }], 200);', ['.animate(']],
  ['a.tsx', "list.scrollTo({ top: 0, behavior: 'smooth' });", ["behavior: 'smooth'"]],
  ['a.tsx', "const a = <p style={{ transition: 'opacity 1s' }} />;", ["transition: 'opacity 1s"]],
])('%s with %s is reported', (file, text, motion) => {
  expect(literalMotion(file, text)).toEqual(motion);
});

test.each([
  ['a.css', '.a { animation: rise var(--motion-move) var(--ease-move); }'],
  ['a.css', '.a { animation: none !important; transition: none; }'],
  ['a.css', '/* 200ms ease */ .a1s { color: var(--s2s); width: 200px; }'],
  ['a.tsx', '// 200ms\nsetTimeout(check, 200); requestAnimationFrame(check);'],
])('%s with %s is allowed', (file, text) => {
  expect(literalMotion(file, text)).toEqual([]);
});
