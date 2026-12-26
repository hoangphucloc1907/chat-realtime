import { expect, test } from 'vitest';
import { linkify } from './linkify';

const linksIn = (text: string) =>
  linkify(text)
    .filter(({ href }) => href !== undefined)
    .map(({ text: shown }) => shown);

test.each([
  ['Xem https://example.com/a?b=c#d nhé', ['https://example.com/a?b=c#d']],
  ['http://a.example,https://b.example.', ['http://a.example', 'https://b.example']],
  [
    'https://archive.example/web/https://b.example/x',
    ['https://archive.example/web/https://b.example/x'],
  ],
  ['http://a.example, https://b.example.', ['http://a.example', 'https://b.example']],
  ['HTTPS://EXAMPLE.COM', ['HTTPS://EXAMPLE.COM']],
  ['(https://example.com/x)', ['https://example.com/x']],
  ['https://vi.example/wiki/Huế_(thành_phố)', ['https://vi.example/wiki/Huế_(thành_phố)']],
  ['“https://example.com”', ['https://example.com']],
  ['Đi chưa? https://example.com/x?', ['https://example.com/x']],
  [
    'https://youtu.example/abcdefghij_ https://example.com/~',
    ['https://youtu.example/abcdefghij_', 'https://example.com/~'],
  ],
  ['*https://example.com*', ['https://example.com']],
  ['https://example.com\nhttps://example.org', ['https://example.com', 'https://example.org']],
  ['http://localhost:18080/x http://[::1]/', ['http://localhost:18080/x', 'http://[::1]/']],
])('%j has the links %j', (text, links) => {
  expect(linksIn(text)).toEqual(links);
});

test.each([
  'javascript:alert(1)',
  'JaVaScRiPt:alert(1)//https',
  'data:text/html,<script>alert(1)</script>',
  'vbscript:x file:///etc/passwd ftp://example.com blob:x',
  'example.com www.example.com mailto:a@example.com',
  'https:// http:///',
  'https://a,b.example https://%00.example',
  'xhttps://example.com',
  // The part before the @ looks like the target.
  'https://bank.example@evil.example/login',
  'https://bank.example:x@evil.example',
  // Letters and signs that look like others.
  'https://bank.example\u2044login.evil.example/',
  'https://bank.example\u2215login.evil.example/',
  'https://раypal.example',
  'https://bank.example。evil.example',
  'https://example.com:99999/',
  // Characters that turn the direction of the text around, or that nobody sees.
  'https://example.com/\u202Egnp.exe',
  'https://example.com\u2066/x',
  'https://exam\u200Bple.com',
  'https://bank.example\uFEFF.evil.example/login',
  'https://example.com/\u0000x',
])('%j has no link', (text) => {
  expect(linkify(text)).toEqual([{ text }]);
});

test('a script in an address stays an address of the web', () => {
  expect(linkify('https://example.com/?x=javascript:alert(1)')[0]?.href).toBe(
    'https://example.com/?x=javascript:alert(1)',
  );
});

test('the parts are the whole text, unchanged', () => {
  const text =
    'a https://example.com/%20?q=ế, (http://b.example) javascript:x \u202Ehttps://c.example\u202C z';
  expect(
    linkify(text)
      .map((part) => part.text)
      .join(''),
  ).toBe(text);
});

test('the longest message is split at once, whatever it contains', () => {
  for (const text of [
    'https://'.repeat(500),
    `https://a.example/${'('.repeat(3980)}`,
    `https://a.example/${')'.repeat(3980)}`,
    `https://a.example/${'.'.repeat(3980)}x`,
  ]) {
    const start = performance.now();
    linkify(text.slice(0, 4000));
    expect(performance.now() - start).toBeLessThan(100);
  }
});
