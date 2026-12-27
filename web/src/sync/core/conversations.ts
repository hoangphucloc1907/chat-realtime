import type { Schema } from '../../api/generated/contract';

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;

/**
 * What a new message changes in the summary of its conversation (realtime-protocol §7), so that it is the same as after
 * asking the server again. Without an effect when the summary contains the message already.
 */
export function applyToConversation(
  conversation: Conversation,
  message: Message,
  myId: string,
): Conversation {
  const { head, me, last_message: last } = conversation;
  if (message.seq <= head.last_seq) {
    // Changed or recalled. A former member gets no number of changes from the server (BR-008).
    const isLast = last?.seq === message.seq && last.id === message.id;
    const isNewer = message.mod_seq > head.last_mod_seq && me.left_at_seq == null;
    if (!isNewer && !(isLast && message.mod_seq > last.mod_seq)) return conversation;
    return {
      ...conversation,
      ...(isNewer && { head: { ...head, last_mod_seq: message.mod_seq } }),
      ...(isLast && message.mod_seq > last.mod_seq && { last_message: message }),
    };
  }
  // A former member does not see how it goes on (BR-008).
  if (me.left_at_seq != null) return conversation;
  // Whoever writes has read everything before (BR-013).
  const lastRead = message.sender_id === myId ? message.seq : me.last_read_seq;
  const { versions, members, role } = membersChangedBy(message, myId);
  return {
    ...conversation,
    head: {
      ...head,
      last_seq: message.seq,
      last_mod_seq: Math.max(head.last_mod_seq, message.mod_seq),
      membership_version: head.membership_version + versions,
    },
    ...(conversation.member_count !== undefined && {
      member_count: conversation.member_count + members,
    }),
    last_activity_at: message.created_at,
    last_message: message,
    me: {
      ...me,
      role: role ?? me.role,
      last_read_seq: lastRead,
      last_delivered_seq: Math.max(me.last_delivered_seq, lastRead),
      unread_count: message.seq - Math.max(lastRead, me.joined_at_seq),
    },
  };
}

/**
 * Which state of a conversation counts: the stored one or one that the server has sent, in a page of the list or in a
 * frame (realtime-protocol §7, `membership.changed`). An answer can be older than an event that came before it.
 */
export function newerConversation(
  stored: Conversation | undefined,
  received: Conversation,
): Conversation {
  const [has, last] = [received.me, received.head.last_seq]; // Throws for something that is no conversation.
  if (stored === undefined) return received;
  const had = stored.me;
  if (has.joined_at_seq !== had.joined_at_seq) {
    return has.joined_at_seq > had.joined_at_seq ? received : stored;
  }
  // A membership ends once.
  if (has.left_at_seq != null) return received;
  if (had.left_at_seq != null) return stored;
  if (last !== stored.head.last_seq) return last > stored.head.last_seq ? received : stored;
  return received.head.last_mod_seq >= stored.head.last_mod_seq ? received : stored;
}

/** Whether the server says the same about what is in the conversation (ADR-0009). */
export const isSameHead = (a: Conversation, b: Conversation) =>
  a.head.last_seq === b.head.last_seq &&
  a.head.last_mod_seq === b.head.last_mod_seq &&
  a.head.membership_version === b.head.membership_version &&
  a.me.joined_at_seq === b.me.joined_at_seq &&
  a.me.left_at_seq == b.me.left_at_seq;

/**
 * Whether nothing further down the list can have changed since the last sync: this page reaches back to before it, and
 * everything on it is as stored. One that is not stored has never been read, and needs nothing while it is quiet. Pinned
 * conversations are first whenever they were active, so they do not say how far back the page reaches.
 *
 * @param since When the last sync began, by the clock of the server, with a margin (ADR-0009 §1).
 */
export function isPageOld(
  page: readonly Conversation[],
  stored: ReadonlyMap<string, Conversation>,
  since: string,
): boolean {
  const isQuiet = ({ last_activity_at: at }: Conversation) => compare(at, since) < 0;
  const oldest = page.findLast(({ me }) => me.pinned_at == null);
  if (oldest === undefined || !isQuiet(oldest)) return false;
  return page.every((item) => {
    const known = stored.get(item.id);
    return known === undefined ? isQuiet(item) : isSameHead(known, item);
  });
}

/** Members who stay get no other frame about these changes. */
function membersChangedBy(
  message: Message,
  myId: string,
): { versions: number; members: number; role?: Conversation['me']['role'] | undefined } {
  const nothing = { versions: 0, members: 0 };
  const block = message.content?.[0];
  if (!message.type.startsWith('system.') || block?.type !== 'system') return nothing;
  const { event, actor_id: actor, target_ids: ids, data } = block as Schema<'SystemBlock'>;
  const targets = Array.isArray(ids) ? ids : [];
  switch (event) {
    case 'member_added':
      return { ...nothing, versions: 1, members: targets.length };
    case 'member_removed':
    case 'member_left':
      return { ...nothing, versions: 1, members: -1 };
    case 'role_changed': {
      const { role } = (data ?? {}) as { role?: unknown };
      const isKnown = role === 'admin' || role === 'member';
      return {
        ...nothing,
        versions: 1,
        role: isKnown && targets.includes(myId) ? role : undefined,
      };
    }
    case 'owner_transferred': {
      const mine = targets.includes(myId) ? ('owner' as const) : undefined;
      return { ...nothing, versions: 1, role: actor === myId ? ('admin' as const) : mine };
    }
    default:
      return nothing;
  }
}

/** What decides about the place of a conversation in the list. */
export type Place = Pick<Conversation, 'id' | 'last_activity_at'> & {
  me: Pick<Conversation['me'], 'pinned_at'>;
};

export const placeOf = ({ id, last_activity_at, me }: Place): Place => ({
  id,
  last_activity_at,
  me: { pinned_at: me.pinned_at ?? null },
});

/** The order of the server: pinned ones first, then by activity (FR-027). */
export function compareConversations(a: Place, b: Place): number {
  const pinned = Number(b.me.pinned_at != null) - Number(a.me.pinned_at != null);
  return pinned || compare(b.last_activity_at, a.last_activity_at) || compare(b.id, a.id);
}

/** Timestamps are all in the same form (RFC 3339, UTC), except that zeros at the end are left out. */
function compare(a: string, b: string): number {
  const [x, y] = [a.replace(/Z$/, ''), b.replace(/Z$/, '')];
  return x === y ? 0 : x < y ? -1 : 1;
}
