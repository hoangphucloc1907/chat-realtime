import { authorized } from './authorized';
import type { Schema } from './generated/contract';
import { resultOf } from './problem';

export type Message = Schema<'Message'>;

/** ADR-0008: how long a request waits for its answer. */
const timeout = () => AbortSignal.timeout(10_000);
/** The largest seq of the contract: the page before it is the newest one. */
const NEWEST = Number.MAX_SAFE_INTEGER;

/** Sends a message; repeating it with the same `client_msg_id` returns the stored one (ADR-0008). */
export const sendMessage = (conversationId: string, draft: Schema<'MessageDraft'>) =>
  resultOf<Message>(
    authorized.POST('/v1/conversations/{conversation_id}/messages', {
      params: { path: { conversation_id: conversationId } },
      body: draft,
      signal: timeout(),
    }),
  );

async function readPage(
  conversationId: string,
  query: { after_seq: number; limit: number } | { before_seq: number },
) {
  const result = await resultOf(
    authorized.GET('/v1/conversations/{conversation_id}/messages', {
      params: { path: { conversation_id: conversationId }, query },
      signal: timeout(),
    }),
  );
  // Something in between may answer 200 with a page of its own.
  return result.data === null || Array.isArray(result.data.items)
    ? result
    : { data: null, problem: { code: 'unknown' } };
}

/** 50 messages before this seq, by default the newest ones, in ascending order (FR-042). */
export const readMessagesBefore = (conversationId: string, seq = NEWEST) =>
  readPage(conversationId, { before_seq: seq });

/** At most 100 messages after this seq, the oldest ones first. */
export const readMessagesAfter = (conversationId: string, seq: number) =>
  readPage(conversationId, { after_seq: seq, limit: 100 });
