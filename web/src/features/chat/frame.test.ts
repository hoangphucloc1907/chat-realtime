import { expect, test } from 'vitest';
import { frameOf } from './frame';

test.each([
  [3000, 2000, 360, 240],
  [1200, 1600, 240, 320],
  [1000, 1000, 320, 320],
  [200, 150, 200, 150], // Never enlarged.
  [9000, 300, 360, 80], // Cut, so that there is something to see and to click.
  [100, 4000, 120, 320],
  [16, 16, 120, 80],
])('%i × %i takes %i × %i', (width, height, shownWidth, shownHeight) => {
  expect(frameOf(width, height)).toMatchObject({ width: shownWidth, height: shownHeight });
});

test('a picture whose size nobody knows has a place as well', () => {
  expect(frameOf(null, undefined).height).toBeGreaterThan(0);
});
