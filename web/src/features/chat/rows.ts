import type { Message } from '../../api/messages';
import type { Outgoing } from '../../data/threads';

/** ASSUMPTION: after such a pause the time is shown again, so that it does not speak for messages of hours later. */
const PAUSE = 10 * 60 * 1000;

interface Place {
  key: string;
  at: string;
  /** Midnight of a new day, which gets a line above; null on the same day. */
  day: number | null;
  /** The first message of a group shows name and time, the last one the picture (design.md §3). */
  isFirst: boolean;
  isLast: boolean;
  /** The first of the messages that were new when the user came here: a line above says so. */
  isFirstNew: boolean;
}
export type MessageRow = Place &
  ({ message: Message; outgoing?: never } | { outgoing: Outgoing; message?: never });

const midnight = (iso: string) => new Date(iso).setHours(0, 0, 0, 0);
const isEvent = (message: Message | undefined) => message?.type.startsWith('system.') ?? false;

/** One row for each message, in the order of seq, and after them those that are still on their way. */
export function toRows(
  messages: Message[],
  outgoing: Outgoing[],
  myId: string,
  hasOlder: boolean,
  /** What the user had read when they came here; null when there was nothing new. */
  readBefore: number | null = null,
): MessageRow[] {
  const all = [
    ...messages.map((message) => ({
      // The same key before and after the answer of the server, so that the row stays.
      key: message.client_msg_id ?? message.id,
      at: message.created_at,
      sender: message.sender_id,
      message,
    })),
    ...outgoing.map((item) => ({
      key: item.clientMsgId,
      at: item.writtenAt,
      sender: myId,
      outgoing: item,
    })),
  ];
  type Entry = (typeof all)[number];
  const messageOf = (entry: Entry) => ('message' in entry ? entry.message : undefined);
  // Only when the message before it is here as well, or the line would stand where the loaded messages begin.
  const isFirstNew = (entry: Entry | undefined, before: Entry | undefined) => {
    const seq = entry && messageOf(entry)?.seq;
    if (readBefore === null || seq === undefined || seq <= readBefore) return false;
    return seq === readBefore + 1 || (before && messageOf(before)?.seq) === readBefore;
  };
  const belongTogether = (one: Entry | undefined, next: Entry | undefined) =>
    one !== undefined &&
    one.sender === next?.sender &&
    !isFirstNew(next, one) &&
    !isEvent(messageOf(one)) &&
    !isEvent(messageOf(next)) &&
    midnight(one.at) === midnight(next.at) &&
    Math.abs(Date.parse(next.at) - Date.parse(one.at)) < PAUSE;

  return all.map((entry, index) => {
    const before = all[index - 1];
    const day = midnight(entry.at);
    // Whether the oldest message here begins a day is not known while there are older ones.
    const isNewDay = before === undefined ? !hasOlder : midnight(before.at) !== day;
    return {
      ...entry,
      day: isNewDay ? day : null,
      isFirst: !belongTogether(before, all[index]),
      isLast: !belongTogether(all[index], all[index + 1]),
      isFirstNew: isFirstNew(entry, before),
    };
  });
}

/** The last message at or above this row; 0 when there is none. Those that are on their way have no seq yet. */
export function lastSeqAt(rows: readonly MessageRow[], index: number): number {
  return (
    rows.slice(0, index + 1).findLast(({ message }) => message !== undefined)?.message?.seq ?? 0
  );
}
