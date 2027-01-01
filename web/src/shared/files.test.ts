import { expect, test } from 'vitest';
import { kindOf, MOST_BYTES, obstacleOf, typeOf } from './files';

const file = (name: string, type = '', size = 1) => ({ name, type, size });

test.each([
  ['a.JPG', '', 'image/jpeg'],
  ['a.b.csv', 'application/vnd.ms-excel', 'text/csv'],
  ['Plan.pdf', 'application/octet-stream', 'application/pdf'],
  ['notes', 'text/plain', 'text/plain'],
  ['photo.heic', 'image/heic', null],
  ['page.html', 'text/plain', null],
  ['constructor', '', null],
  ['a.constructor', '', null],
  ['', '', null],
])('%s (%s) is sent as %s', (name, type, mime) => {
  expect(typeOf(file(name, type))).toBe(mime);
});

test('what stands against a file is known before it is uploaded', () => {
  expect(obstacleOf(file('a.pdf', '', MOST_BYTES))).toBeNull();
  expect(obstacleOf(file('a.pdf', '', MOST_BYTES + 1))).toBe('size');
  expect(obstacleOf(file('a.pdf', '', 0))).toBe('empty');
  expect(obstacleOf(file('a.mov', 'video/quicktime'))).toBe('video');
  expect(obstacleOf(file('a.exe'))).toBe('type');
});

test('people read the type as the end of the name', () => {
  expect(kindOf('Plan.Pdf', undefined)).toBe('PDF');
  expect(kindOf('notes', 'text/plain')).toBe('TXT');
});
