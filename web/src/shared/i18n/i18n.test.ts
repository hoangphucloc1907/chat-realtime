import { afterEach, expect, test, vi } from 'vitest';
import { en } from './en';
import { initialLocale } from './locale';
import { vi as vietnamese } from './vi';

const flatten = (value: object, prefix = ''): [string, string][] =>
  Object.entries(value).flatMap(([key, child]: [string, unknown]) =>
    typeof child === 'object' && child !== null
      ? flatten(child, `${prefix}${key}.`)
      : [[prefix + key, String(child)] as [string, string]],
  );
const placeholders = (text: string) => (text.match(/\{\w+|<\w+>/g) ?? []).sort();

afterEach(() => vi.restoreAllMocks());

test('both languages use the same placeholders, and no text is empty', () => {
  const other = new Map(flatten(vietnamese));
  for (const [key, text] of flatten(en)) {
    expect(text, key).not.toBe('');
    expect(other.get(key), key).toBeTruthy();
    expect(placeholders(other.get(key) ?? ''), key).toEqual(placeholders(text));
  }
});

test.each([
  [['vi-VN', 'en'], 'vi'],
  [['fr', 'en-GB', 'vi'], 'en'],
  [['fr'], 'en'],
])('the browser languages %j give %s', (languages, expected) => {
  vi.spyOn(navigator, 'languages', 'get').mockReturnValue(languages);
  expect(initialLocale()).toBe(expected);
});

test('the choice of the user comes before the browser, a value from elsewhere does not', () => {
  vi.spyOn(navigator, 'languages', 'get').mockReturnValue(['en']);
  localStorage.setItem('chat-core.locale', 'vi');
  expect(initialLocale()).toBe('vi');
  localStorage.setItem('chat-core.locale', 'xx');
  expect(initialLocale()).toBe('en');
});
