import type { Schema } from '../../api/generated/contract';
import type { Reached } from './receipts';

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
  // The pointer may be ahead, because another device has read a message that is not here yet.
  const lastRead =
    message.sender_id === myId ? Math.max(message.seq, me.last_read_seq) : me.last_read_seq;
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
      unread_count: unreadCount(message.seq, lastRead, me),
    },
  };
}

/** BR-013. Of a former member only what is inside their window, where `last` stops. */
const unreadCount = (last: number, read: number, me: Conversation['me']) =>
  Math.max(0, last - Math.max(read, me.joined_at_seq));

/** My pointers, which only move forward (INV-18): the same conversation when they are there already. */
export function withPointers(
  conversation: Conversation,
  { delivered, read }: Reached,
): Conversation {
  const { me, head } = conversation;
  if (delivered <= me.last_delivered_seq && read <= me.last_read_seq) return conversation;
  const lastRead = Math.max(me.last_read_seq, read);
  return {
    ...conversation,
    me: {
      ...me,
      last_read_seq: lastRead,
      last_delivered_seq: Math.max(me.last_delivered_seq, delivered, lastRead),
      unread_count: unreadCount(head.last_seq, lastRead, me),
    },
  };
}

/**
 * Which state of a conversation counts: the stored one or one that the server has sent, in a page of the list or in a
 * frame (realtime-protocol §7, `membership.changed`). An answer can be older than an event that came before it. The larger
 * pointers count in any case: what was read here may not have reached the server yet.
 */
export function newerConversation(
  stored: Conversation | undefined,
  received: Conversation,
): Conversation {
  const state = newerState(stored, received);
  const older = state === received ? stored : received;
  const newer = withSettings(state, older);
  // The pointers of another membership say nothing about this one.
  if (older?.me.joined_at_seq !== newer.me.joined_at_seq) return newer;
  const { last_delivered_seq: delivered, last_read_seq: read } = older.me;
  return withPointers(newer, { delivered, read });
}

/**
 * What the user has set for themselves, such as muting, changes without a message. So it is not the newer head that counts
 * but the larger number of changes: a message that came meanwhile does not undo it, and neither does an older answer.
 */
function withSettings(state: Conversation, other: Conversation | undefined): Conversation {
  const versionOf = ({ me }: Conversation) => me.settings_version ?? 0;
  if (other === undefined || versionOf(other) <= versionOf(state)) return state;
  const { settings_version, muted_until, pinned_at, archived_at } = other.me;
  const settings = { settings_version, muted_until, pinned_at, archived_at };
  return { ...state, me: { ...state.me, ...settings } };
}

function newerState(stored: Conversation | undefined, received: Conversation): Conversation {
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

interface MembersChange {
  versions: number;
  members: number;
  role?: Conversation['me']['role'] | undefined;
  /** The others who have come or gone. */
  came: string[];
  left: string[];
}

/** Members who stay get no other frame about these changes. */
export function membersChangedBy(message: Message, myId: string): MembersChange {
  const nothing = { versions: 0, members: 0, came: [], left: [] };
  const block = message.content?.[0];
  if (!message.type.startsWith('system.') || block?.type !== 'system') return nothing;
  const { event, actor_id: actor, target_ids: ids, data } = block as Schema<'SystemBlock'>;
  const targets = Array.isArray(ids) ? ids : [];
  const others = targets.filter((id) => id !== myId);
  switch (event) {
    case 'member_added':
      return { ...nothing, versions: 1, members: targets.length, came: others };
    case 'member_removed':
      return { ...nothing, versions: 1, members: -1, left: others };
    case 'member_left': // Names only the actor.
      return { ...nothing, versions: 1, members: -1, left: actor == null ? [] : [actor] };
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
