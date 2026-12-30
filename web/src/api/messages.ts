import { authorized } from './authorized';
import type { Schema } from './generated/contract';
import { resultOf } from './problem';

export type Message = Schema<'Message'>;

/** ADR-0008: how long a request waits for its answer. */
const timeout = () => AbortSignal.timeout(10_000);
/** The largest seq of the contract: the page before it is the newest one. */
const NEWEST = Number.MAX_SAFE_INTEGER;

/** Sends a message; repeating it with the same `client_msg_id` returns the stored one (ADR-0008). */
export async function sendMessage(conversationId: string, draft: Schema<'MessageDraft'>) {
  const result = await resultOf<Message | null>(
    authorized.POST('/v1/conversations/{conversation_id}/messages', {
      params: { path: { conversation_id: conversationId } },
      body: draft,
      signal: timeout(),
    }),
  );
  if (result.problem !== null) return result;
  // Only an answer with a seq says that the message is stored. Something in between may answer 200, too.
  return typeof result.data?.seq === 'number'
    ? { data: result.data, problem: null }
    : { data: null, problem: { code: 'unknown' } };
}

async function readPage(
  conversationId: string,
  query:
    | { after_seq: number; limit: number }
    | { around_seq: number; limit: number }
    | { before_seq: number },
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

/** At most 100 messages with this seq in the middle. */
export const readMessagesAround = (conversationId: string, seq: number) =>
  readPage(conversationId, { around_seq: seq, limit: 100 });

/** At most 100 messages that were changed after this mod_seq, in the order of mod_seq, as they are now (ADR-0009). */
export async function readChanges(conversationId: string, modSeq: number) {
  const result = await resultOf(
    authorized.GET('/v1/conversations/{conversation_id}/changes', {
      params: {
        path: { conversation_id: conversationId },
        query: { after_mod_seq: modSeq, limit: 100 },
      },
      signal: timeout(),
    }),
  );
  return result.data === null || Array.isArray(result.data.items)
    ? result
    : { data: null, problem: { code: 'unknown' } };
}

/** Who has received and who has read one message (FR-061); in a large group only how many (BR-015). */
export async function readMessageReceipts(conversationId: string, messageId: string) {
  const result = await resultOf(
    authorized.GET('/v1/conversations/{conversation_id}/messages/{message_id}/receipts', {
      params: { path: { conversation_id: conversationId, message_id: messageId } },
      signal: timeout(),
    }),
  );
  return result.data === null || typeof result.data.read_count === 'number'
    ? result
    : { data: null, problem: { code: 'unknown' } };
}
export type MessageReceipts = NonNullable<Awaited<ReturnType<typeof readMessageReceipts>>['data']>;
