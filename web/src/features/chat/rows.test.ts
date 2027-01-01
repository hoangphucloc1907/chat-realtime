import { expect, test } from 'vitest';
import type { Message } from '../../api/messages';
import type { Outgoing } from '../../data/threads';
import { lastSeqAt, toRows } from './rows';

const message = (seq: number): Message => ({
  id: String(seq),
  conversation_id: 'c',
  seq,
  mod_seq: 0,
  sender_id: 'anh',
  type: 'text',
  status: 'completed',
  created_at: '2026-12-29T00:00:00Z',
});
const failed: Outgoing = {
  clientMsgId: 'mine',
  text: 'x',
  writtenAt: '2026-12-29T00:00:00Z',
  state: 'failed',
  file: null,
  attachment: null,
  part: null,
  problem: null,
  canDiscard: true,
};

test('messages above an own one that was not sent are on screen as well', () => {
  const rows = toRows([message(7), message(8)], [failed], 'me', false);
  expect([0, 1, 2, 3].map((index) => lastSeqAt(rows, index))).toEqual([7, 8, 8, 8]);
  expect(lastSeqAt(toRows([], [failed], 'me', false), 0)).toBe(0);
});

test('the line for new messages stands above the first of them, once that place is known', () => {
  const lineIn = (seqs: number[], readBefore: number) =>
    toRows(seqs.map(message), [], 'me', true, readBefore).find(({ isFirstNew }) => isFirstNew)
      ?.message?.seq;
  expect(lineIn([7, 8, 9], 7)).toBe(8);
  expect(lineIn([8, 9], 7)).toBe(8);
  expect(lineIn([8, 9], 3)).toBeUndefined(); // Older new messages are not loaded yet.
  expect(lineIn([7, 8], 8)).toBeUndefined();
});
