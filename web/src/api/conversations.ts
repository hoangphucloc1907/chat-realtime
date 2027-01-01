import { authorized } from './authorized';
import type { Schema } from './generated/contract';
import { problemOf, resultOf } from './problem';
import { learnServerTime } from '../shared/serverClock';

/** ADR-0008: how long a request waits for its answer. */
const timeout = () => AbortSignal.timeout(10_000);

/** One page of the conversation list, by latest activity (FR-027). */
export async function readInbox(cursor: string | null) {
  const result = await resultOf(
    authorized.GET('/v1/sync/inbox', {
      params: { query: cursor === null ? {} : { cursor } },
      signal: timeout(),
    }),
  );
  if (result.data?.server_time !== undefined) learnServerTime(result.data.server_time);
  // Something in between may answer 200 with a page of its own.
  return result.data === null || Array.isArray(result.data.items)
    ? result
    : { data: null, problem: { code: 'unknown' } };
}

/** So many seconds from now, until turned on again, or not at all. */
export type MuteTime = number | 'infinity' | null;

/** Only for this user, on all their devices (FR-028). Returns the conversation as it is now. */
export async function muteConversation(conversationId: string, time: MuteTime) {
  const result = await resultOf<Schema<'ConversationSummary'>>(
    authorized.PATCH('/v1/conversations/{conversation_id}/me', {
      params: { path: { conversation_id: conversationId } },
      // The server counts the seconds: the clock of this device may be wrong.
      body: typeof time === 'number' ? { muted_for_seconds: time } : { muted_until: time },
      signal: timeout(),
    }),
  );
  // The flag is off, or this user has just left. The general text for 404 is the one of the registration.
  return result.problem?.code === 'not_found'
    ? { data: null, problem: { ...result.problem, code: 'muting.closed' } }
    : result;
}

/** The person with exactly this username (FR-020). */
export async function findPerson(username: string) {
  const result = await resultOf<Schema<'UserPublic'>>(
    authorized.GET('/v1/users/lookup', { params: { query: { username } }, signal: timeout() }),
  );
  // Nobody can have a name that is no username, so the user does not need to know the difference.
  const isNobody =
    result.problem?.code === 'not_found' || result.problem?.code.startsWith('username.');
  return isNobody ? { data: null, problem: { code: 'person.not_found' } } : result;
}

/** The 1-1 with this person, which is created if there is none. Safe to repeat (FR-021). */
export async function openDirect(userId: string) {
  const result = await resultOf<Schema<'ConversationSummary'>>(
    authorized.POST('/v1/conversations/direct', { body: { user_id: userId }, signal: timeout() }),
  );
  return result.problem?.code === 'not_found'
    ? { data: null, problem: { code: 'person.not_found' } }
    : result;
}

/** One page of the current members with their names (FR-024). */
export async function readMembers(conversationId: string, cursor: string | null) {
  const result = await resultOf(
    authorized.GET('/v1/conversations/{conversation_id}/members', {
      params: {
        path: { conversation_id: conversationId },
        query: { limit: 100, ...(cursor !== null && { cursor }) },
      },
      signal: timeout(),
    }),
  );
  return result.data === null || Array.isArray(result.data.items)
    ? result
    : { data: null, problem: { code: 'unknown' } };
}

/** What the others have received and read (FR-060). */
export async function readReceipts(conversationId: string) {
  const result = await resultOf(
    authorized.GET('/v1/conversations/{conversation_id}/receipts', {
      params: { path: { conversation_id: conversationId } },
      signal: timeout(),
    }),
  );
  return result.data === null || Array.isArray(result.data.items ?? result.data.counts)
    ? result
    : { data: null, problem: { code: 'unknown' } };
}

/** Says without a WebSocket up to where this user has received and read (ADR-0010 §1). Safe to repeat. */
export const reportReached = (conversationId: string, delivered: number, read: number) =>
  problemOf(
    authorized.POST('/v1/conversations/{conversation_id}/read', {
      params: { path: { conversation_id: conversationId } },
      body: { delivered_seq: Math.max(delivered, read), read_seq: read },
      signal: timeout(),
      keepalive: true, // It may be the last thing before the page closes.
    }),
  );
