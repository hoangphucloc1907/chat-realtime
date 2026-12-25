// The code points that DisplayName.cs lists because .NET does not know the properties, compared with the Unicode data of
// Node.js. Run: node --test "scripts/tests/*.test.mjs"
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import path from 'node:path';
import { test } from 'node:test';

const source = readFileSync(
  path.resolve(
    import.meta.dirname,
    '../../src/Modules/Identity/ChatCore.Identity/Domain/DisplayName.cs',
  ),
  'utf8',
);

function* codePoints(pattern) {
  for (let value = 0; value <= 0x10ffff; value++) {
    if (pattern.test(String.fromCodePoint(value))) yield value;
  }
}

function numbersIn(name) {
  const [, list] = source.match(new RegExp(`${name} =[^;]*?[[{]([^;]*);`)) ?? [];
  assert.ok(list, `${name} is in DisplayName.cs`);
  return [...list.matchAll(/0x([0-9A-F]+)/g)].map(([, digits]) => Number.parseInt(digits, 16));
}

const hex = (values) => values.map((value) => value.toString(16));

test('the ranges are exactly Default_Ignorable_Code_Point, apart from format characters', () => {
  const limits = numbersIn('_ignorable');
  const ranges = Array.from({ length: limits.length / 2 }, (_, i) =>
    limits.slice(2 * i, 2 * i + 2),
  );
  const isListed = (value) => ranges.some(([first, last]) => value >= first && value <= last);

  const missing = [...codePoints(/(?!\p{Cf})\p{Default_Ignorable_Code_Point}/u)].filter(
    (value) => !isListed(value),
  );
  const tooMany = [...codePoints(/\P{Default_Ignorable_Code_Point}/u)].filter(isListed);

  assert.deepEqual(hex(missing), []);
  assert.deepEqual(hex(tooMany), []);
});

test('every character that controls the text direction is a format character', () => {
  assert.deepEqual([...codePoints(/(?!\p{Cf})\p{Bidi_Control}/u)], []);
});

test('the listed emoji are those that are neither symbols nor ASCII', () => {
  const expected = [...codePoints(/(?![\p{So}\p{Sm}\p{Sk}\p{ASCII}])\p{Emoji}/u)];
  assert.deepEqual(hex(numbersIn('_emojiPunctuation')), hex(expected));
});
