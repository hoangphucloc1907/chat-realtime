import { expect, test } from 'vitest';
import design from '../../../../docs/03-design/ui/design.md?raw';
import css from './tokens.css?raw';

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

  expect(wanted).toHaveLength(25);
  expect(declared.filter(([name]) => name !== 'on-person')).toEqual(wanted);
});
