import { expect, test } from 'vitest';
import { openedConversations, rememberOpened } from './openedConversations';

test('keeps the 100 conversations that were opened last', () => {
  for (let number = 0; number < 101; number++) rememberOpened('me', String(number));
  expect(openedConversations('me')).toHaveLength(100);
  expect(openedConversations('me')).not.toContain('0');

  // Opened again, so it is no longer the oldest one.
  rememberOpened('me', '1');
  rememberOpened('me', '101');
  expect(openedConversations('me')).toContain('1');
  expect(openedConversations('me')).not.toContain('2');
});
