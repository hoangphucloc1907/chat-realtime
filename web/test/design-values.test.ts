// Outside src/, because it reads files with Node, which the code of the browser must not know.
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { expect, test } from 'vitest';

const read = (file: string) => readFileSync(path.join(import.meta.dirname, '../..', file), 'utf8');
const design = read('docs/03-design/ui/design.md');
const css = read('web/src/shared/styles/tokens.css');

// design.md §2: "The table and the CSS change in the same PR."
test('the colours are those of the table in design.md', () => {
  const colours = (text: string) => text.match(/#[0-9a-f]{6}/g) ?? [];
  const rows = [...design.matchAll(/^\| (`[^|]+) \| ([^|]+) \| ([^|]+) \|/gm)].map(
    ([, names = '', light = '', dark = '']) => ({
      names: names.includes('…')
        ? Array.from({ length: 8 }, (_, index) => `person-${String(index + 1)}`)
        : [...names.matchAll(/`([\w-]+)`/g)].map(([, name = '']) => name),
      light: colours(light),
      dark: dark.startsWith('The same') ? colours(light) : colours(dark),
    }),
  );
  const wanted = rows.flatMap(({ names, light, dark }) =>
    light.length === 0 ? [] : names.map((name, index) => [name, light[index], dark[index]]),
  );
  const declared = [
    ...css.matchAll(/--([\w-]+): (?:light-dark\((#\w{6}), (#\w{6})\)|(#\w{6}));/g),
  ].map(([, name, light, dark, both]) => [name, light ?? both, dark ?? both]);

  expect(wanted).toHaveLength(27);
  expect(declared.filter(([name]) => name !== 'on-person')).toEqual(wanted);
});

test('the durations and easings are those of design.md', () => {
  const declared = [...css.matchAll(/--((?:motion|ease)-[\w-]+): ([^;]+);/g)];
  expect(declared).toHaveLength(4);
  for (const [, name = '', value = ''] of declared) {
    expect(design).toContain(`\`${name}\` (\`${value}\`)`);
  }
});
