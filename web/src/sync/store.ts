import { Dexie, RangeSet, type Collection, type Table } from 'dexie';
import type { Schema } from '../api/generated/contract';
import type { Problem } from '../api/problem';
import type { Preview } from '../shared/preview';
import { applyMessages, applyPage, type Held } from './core/messages';
import {
  applyToConversation,
  compareConversations,
  newerConversation,
  placeOf,
  withPointers,
  type Place,
} from './core/conversations';
import { applyToReceipts, receiptsFrom, type Reached, type Receipts } from './core/receipts';

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;

/** One database for each account, so that no query can ever reach the data of another one. */
const PREFIX = 'chat-core.data.';

/** The pointers of one conversation (ADR-0018). */
interface StoredThread extends Held {
  conversation_id: string;
  /** Of the member list when messages were read last; 0 when the server does not tell (BR-008). */
  membershipVersion: number;
  /** All changes up to this mod_seq are applied; `M` in realtime-protocol §7. Missing in what earlier versions stored. */
  lastModSeq?: number;
  /**
   * The membership is over, and all changes until then were read. The server names no number of changes to former members,
   * so nothing else says that there is nothing left to ask for.
   */
  isClosed?: boolean;
  /** Of the others. Missing until they were asked for, and in what earlier versions stored. */
  receipts?: Receipts;
}

/** What is known of a file before the server has it. */
export interface PendingFile {
  name: string;
  mime: string;
  size: number;
  /** Of a picture that the browser can read, as it is shown. */
  width?: number;
  height?: number;
  /** The server has the file, and only the message is missing. */
  id?: string;
}

/** What somebody has chosen to send. `preview`: a small still copy of a picture, for this browser only. */
export interface FileContent {
  content: Blob;
  preview?: Blob;
}
interface PendingContent extends FileContent {
  client_msg_id: string;
}

/** A message on its way to the server (FR-050). It stays here until the server has it or the user deletes it. */
export interface Pending {
  /** Grows, so it is the order in which the messages were written. */
  order?: number;
  /** One for the whole life of the message, also when it is tried again (ADR-0008). */
  client_msg_id: string;
  conversation_id: string;
  /** With a file its caption, which may be empty. */
  text: string;
  /** One message has at most one file. Its content is in `pending_files`. */
  file?: PendingFile;
  written_at: string;
  /** Attempts without success since the user has last asked for one. */
  attempts: number;
  /** How often the storage has refused the file, or the server did not have it any more. */
  refusals?: number;
  /** Why the last attempt failed; null while one is running or waits for its turn. */
  problem: Problem | null;
  /** After an attempt nobody knew whether the server has stored it, so the others may have it already. */
  mayBeStored: boolean;
  /** The server does not want it. Only the user can try again or delete it. */
  isRefused: boolean;
}

/** How far down the list of conversations was read, and when. */
interface StoredInbox {
  id: 'inbox';
  /** The last place that was read; null when there are no others, missing when nothing was read. */
  until?: Place | null;
  /** When the last complete sync began, by the clock of the server (ADR-0009). */
  syncedAt?: string | undefined;
  /** Another one means that the server was restored from a backup, and what is stored here may be wrong (RB-07). */
  epoch?: number;
}

/** What an answer or an event has left open. */
export interface Missing {
  /** Messages after this seq are missing; null when there is no gap. */
  after: number | null;
  /** The summary of the conversation has to be read again. */
  isSummaryUnsure: boolean;
}

export interface Page {
  items: Message[];
  has_more_before: boolean;
  has_more_after: boolean;
  head?: { last_seq: number; last_mod_seq: number; membership_version: number } | undefined;
}

/**
 * The local store of one account (ADR-0018). Every change is one transaction that reads first and writes then, so two tabs
 * that apply the same event, or an event and an answer, one after the other come to the same state.
 */
export class LocalStore extends Dexie {
  declare conversations: Table<Conversation, string>;
  declare messages: Table<Message, [string, number]>;
  declare sync_state: Table<StoredThread, string>;
  declare pending_messages: Table<Pending, number>;
  /** The files of waiting messages, apart from them: these change with every attempt, and a file can be large. */
  declare pending_files: Table<PendingContent, string>;
  declare inbox: Table<StoredInbox, string>;

  constructor(private readonly userId: string) {
    super(PREFIX + userId);
    this.version(1).stores({
      conversations: 'id',
      messages: '[conversation_id+seq]',
      sync_state: 'conversation_id',
      pending_messages: '++order, &client_msg_id, conversation_id',
      inbox: 'id',
    });
    this.version(2).stores({ pending_files: 'client_msg_id' });
    // Another tab deletes the database because the user signs out. Dexie would open a new one with the next write.
    this.on('versionchange', () => {
      this.close({ disableAutoOpen: true });
      return false;
    });
  }

  /**
   * Stores what the server says about conversations, unless something newer is here. Returns those whose messages have to
   * be read again.
   */
  putConversations(received: Conversation[]): Promise<string[]> {
    return this.transaction('rw', this.conversations, this.sync_state, this.messages, async () => {
      const dropped: string[] = [];
      for (const item of received) {
        const stored = await this.conversations.get(item.id);
        const newer = newerConversation(stored, item);
        if (newer !== stored) await this.conversations.put(newer);
        // A new read window: the messages of the old one must not be read any more (BR-008).
        const held = await this.sync_state.get(item.id);
        if (held !== undefined && newer.me.joined_at_seq > held.joinedAt) {
          await this.dropMessages(item.id);
          dropped.push(item.id);
        }
      }
      return dropped;
    });
  }

  /** Stores pages of the list; `until` is the last place that was read. Returns the same as putConversations(). */
  putInbox(items: Conversation[], until: Place | null): Promise<string[]> {
    return this.transaction(
      'rw',
      this.conversations,
      this.sync_state,
      this.messages,
      this.inbox,
      async () => {
        await this.inbox.put({
          ...(await this.inbox.get('inbox')),
          id: 'inbox',
          until: until && placeOf(until),
        });
        return this.putConversations(items);
      },
    );
  }

  /** The whole list up to what the last sync had is here now, as it was at that time. */
  async setSynced(syncedAt: string) {
    await this.transaction('rw', this.inbox, async () => {
      const stored = await this.inbox.get('inbox');
      if (stored !== undefined) await this.inbox.put({ ...stored, syncedAt });
    });
  }

  /**
   * Deletes what the server has said when it has another epoch than before: a seq may belong to another message now. What
   * is on its way to the server stays (realtime-protocol §2). Returns whether anything was deleted.
   */
  adoptEpoch(epoch: number): Promise<boolean> {
    return this.transaction(
      'rw',
      this.conversations,
      this.sync_state,
      this.messages,
      this.inbox,
      async () => {
        const stored = await this.inbox.get('inbox');
        if (stored?.epoch === epoch) return false;
        const isOther = stored?.epoch !== undefined;
        if (isOther) {
          await this.conversations.clear();
          await this.sync_state.clear();
          await this.messages.clear();
        }
        await this.inbox.put({ ...(isOther ? {} : stored), id: 'inbox', epoch });
        return isOther;
      },
    );
  }

  /** Undefined until the server has named it for the first time. */
  async epoch() {
    return (await this.inbox.get('inbox'))?.epoch;
  }

  /**
   * Several changes as one: all of them are stored or none, and whoever watches the store reads it again only once. `work`
   * gets the epoch of what is stored.
   */
  together(work: (epoch: number | undefined) => Promise<void>): Promise<void> {
    return this.transaction('rw', this.tables, async () => work(await this.epoch()));
  }

  /** The conversations with messages here of which the server has more or newer ones. */
  behind(): Promise<string[]> {
    return this.transaction('r', this.conversations, this.sync_state, async () => {
      const ids: string[] = [];
      for (const held of await this.sync_state.toArray()) {
        const conversation = await this.conversations.get(held.conversation_id);
        if (conversation === undefined) continue;
        const { head, me } = conversation;
        const isBehind = head.last_seq > held.last || head.last_mod_seq > (held.lastModSeq ?? 0);
        const isUnread = me.left_at_seq != null && held.isClosed !== true;
        if (isBehind || isUnread) ids.push(held.conversation_id);
      }
      return ids;
    });
  }

  /**
   * So many are missing that the newest ones take the place of all that are here (FR-072). `line`: those around the place
   * where somebody stopped reading, asked for after `newest`.
   */
  startOver(id: string, newest: Page, line: Page | null) {
    const { conversations, sync_state, messages, pending_messages, pending_files } = this;
    return this.transaction(
      'rw',
      conversations,
      sync_state,
      messages,
      pending_messages,
      pending_files,
      async () => {
        await this.dropMessages(id);
        await this.putNewest(id, newest);
        const held = await this.sync_state.get(id);
        if (line !== null)
          await this.putPage(id, line, held?.lastModSeq ?? 0, { mayStandApart: true });
      },
    );
  }

  /**
   * Applies messages that were changed after `after`, the oldest change first. `until`: everything up to there is in this
   * answer, also when the last changes are not for this user; `isClosed`: there will be no more.
   */
  putChanges(
    id: string,
    received: Message[],
    { after, until, isClosed }: { after: number; until: number; isClosed: boolean },
  ): Promise<Missing> {
    const { conversations, sync_state, messages, pending_messages, pending_files } = this;
    return this.transaction(
      'rw',
      conversations,
      sync_state,
      messages,
      pending_messages,
      pending_files,
      async () => {
        const missing = await this.putMessages(id, received);
        const held = await this.sync_state.get(id);
        // Something else has taken the place of what was here; the changes before `after` may be missing.
        if (held === undefined || (held.lastModSeq ?? 0) < after) return missing;
        const newest = Math.max(until, ...received.map(({ mod_seq: version }) => version));
        await this.sync_state.put({
          ...held,
          lastModSeq: Math.max(held.lastModSeq ?? 0, newest),
          ...(isClosed && { isClosed }),
        });
        return missing;
      },
    );
  }

  /** One change from an event. `isNext`: no changes before it are missing. */
  putChange(id: string, message: Message): Promise<{ missing: Missing; isNext: boolean }> {
    const { conversations, sync_state, messages, pending_messages, pending_files } = this;
    return this.transaction(
      'rw',
      conversations,
      sync_state,
      messages,
      pending_messages,
      pending_files,
      async () => {
        const missing = await this.putMessages(id, [message]);
        const held = await this.sync_state.get(id);
        const known = held?.lastModSeq ?? 0;
        const isNext = held === undefined || message.mod_seq <= known + 1;
        if (held !== undefined && message.mod_seq === known + 1) {
          await this.sync_state.put({ ...held, lastModSeq: message.mod_seq });
        }
        return { missing, isNext };
      },
    );
  }

  /** The user has no access any more: nothing of the conversation may stay (BR-007). */
  forget(id: string) {
    return this.transaction(
      'rw',
      this.conversations,
      this.sync_state,
      this.messages,
      this.pending_messages,
      this.pending_files,
      async () => {
        await this.dropMessages(id);
        await this.conversations.delete(id);
        await this.dropPending(this.pending_messages.where('conversation_id').equals(id));
      },
    );
  }

  private async dropMessages(id: string) {
    await this.messages.where('[conversation_id+seq]').between([id, 0], [id, Infinity]).delete();
    await this.sync_state.delete(id);
  }

  /** My pointers, from another device or because this one shows the messages. Null when the conversation is not here. */
  movePointers(
    id: string,
    to: Reached,
  ): Promise<{ before: Conversation; now: Conversation } | null> {
    return this.transaction('rw', this.conversations, async () => {
      const before = await this.conversations.get(id);
      if (before === undefined) return null;
      const now = withPointers(before, to);
      if (now !== before) await this.conversations.put(now);
      return { before, now };
    });
  }

  /** What is known about where somebody stopped reading; null while no messages are stored. */
  placeOf(id: string) {
    return this.transaction('r', this.conversations, this.sync_state, async () => {
      const conversation = await this.conversations.get(id);
      const held = await this.sync_state.get(id);
      if (conversation === undefined || held === undefined) return null;
      const { head, me } = conversation;
      return {
        read: Math.max(me.last_read_seq, me.joined_at_seq),
        last: head.last_seq,
        held,
      };
    });
  }

  /**
   * Up to where this device has the messages of these conversations. Of one that was never opened the list is all there is,
   * and it shows the last message.
   */
  arrived(ids: string[]): Promise<Map<string, { me: Conversation['me']; arrived: number }>> {
    return this.transaction('r', this.conversations, this.sync_state, async () => {
      const [conversations, threads] = [
        await this.conversations.bulkGet(ids),
        await this.sync_state.bulkGet(ids),
      ];
      return new Map(
        conversations.flatMap((each, index) =>
          each === undefined
            ? []
            : [[each.id, { me: each.me, arrived: threads[index]?.last ?? each.head.last_seq }]],
        ),
      );
    });
  }

  /**
   * Before the receipts are asked for: what frames say from now on is newer than the answer. Returns the version of the
   * members for putReceipts(); null when there is nothing to ask for, also for a former member (BR-008).
   */
  askReceipts(id: string): Promise<number | null> {
    return this.transaction('rw', this.conversations, this.sync_state, async () => {
      const conversation = await this.conversations.get(id);
      const held = await this.sync_state.get(id);
      if (conversation === undefined || held === undefined) return null;
      if (conversation.me.left_at_seq != null) return null;
      const version = conversation.head.membership_version;
      const known = held.receipts ?? { version, people: null, counts: {} };
      await this.sync_state.put({ ...held, receipts: { ...known, since: {}, wrote: {} } });
      return version;
    });
  }

  putReceipts(id: string, answer: Schema<'ConversationReceipts'>, version: number) {
    return this.changeReceipts(id, (stored) => receiptsFrom(answer, stored, version));
  }

  /** False when the change does not fit to what is stored, so that it has to be asked for again. */
  changeReceipts(id: string, change: (stored: Receipts) => Receipts | null): Promise<boolean> {
    return this.transaction('rw', this.sync_state, async () => {
      const held = await this.sync_state.get(id);
      if (held?.receipts === undefined) return true; // Nobody has opened it. They are read when somebody does.
      const receipts = change(held.receipts);
      if (receipts !== null) await this.sync_state.put({ ...held, receipts });
      return receipts !== null;
    });
  }

  /** The members have changed in a way that says nothing about the receipts of those who are there now. */
  areReceiptsOld(id: string): Promise<boolean> {
    return this.transaction('r', this.conversations, this.sync_state, async () => {
      const conversation = await this.conversations.get(id);
      const receipts = (await this.sync_state.get(id))?.receipts;
      if (conversation === undefined || receipts === undefined) return false;
      const { head, me } = conversation;
      return me.left_at_seq == null && receipts.version !== head.membership_version;
    });
  }

  /** Applies messages from an event or from a page after the stored ones. */
  putMessages(id: string, received: Message[], page?: Page): Promise<Missing> {
    return this.transaction(
      'rw',
      this.conversations,
      this.sync_state,
      this.messages,
      this.pending_messages,
      this.pending_files,
      async () => {
        const conversation = await this.conversations.get(id);
        const known = conversation?.head.last_seq ?? 0;
        const inOrder = received.toSorted((a, b) => a.seq - b.seq);
        // One that is skipped may have changed the members, which the summary would never learn (realtime-protocol §7).
        const next = inOrder.find(({ seq }) => seq > known);
        const isSummaryUnsure = conversation !== undefined && (next?.seq ?? 0) > known + 1;
        const held = await this.sync_state.get(id);
        let newest = conversation;
        let receipts = held?.receipts;
        for (const message of inOrder) {
          if (newest === undefined) break;
          receipts &&= applyToReceipts(receipts, message, newest, this.userId);
          newest = applyToConversation(newest, message, this.userId);
        }
        if (newest !== undefined) {
          const { head } = newest;
          // Of the same moment: the page knows the version of the member list, too.
          if (page?.head?.last_seq === head.last_seq) {
            newest.head = {
              ...head,
              membership_version: Math.max(head.membership_version, page.head.membership_version),
            };
          }
          await this.conversations.put(newest);
        }
        await this.settle(received);

        // Never opened here: its messages are read when it is.
        if (held === undefined) return { after: null, isSummaryUnsure };
        const applied = applyMessages(held, await this.versions(id, held, received), received);
        await this.messages.bulkPut(applied.put);
        await this.sync_state.put({
          ...held,
          ...applied.held,
          ...(receipts && { receipts }),
          membershipVersion: page?.head?.membership_version ?? held.membershipVersion,
        });
        // The summary may know of messages that never came as an event.
        const { last } = applied.held;
        const isBehind = newest !== undefined && newest.head.last_seq > last;
        return { after: applied.gapAfter ?? (isBehind ? last : null), isSummaryUnsure };
      },
    );
  }

  /**
   * The first page of a conversation, the newest messages. Without an effect when there are messages already, or when
   * nobody has access to the conversation any more.
   */
  putNewest(id: string, page: Page): Promise<Missing> {
    const { conversations, sync_state, messages, pending_messages, pending_files } = this;
    return this.transaction(
      'rw',
      conversations,
      sync_state,
      messages,
      pending_messages,
      pending_files,
      async () => {
        const nothing = { after: null, isSummaryUnsure: false };
        if ((await this.sync_state.get(id)) !== undefined) return nothing;
        const conversation = await this.conversations.get(id);
        if (conversation === undefined) return nothing;
        const joinedAt = conversation.me.joined_at_seq;
        const seqs = page.items.map(({ seq }) => seq);
        // The answer to a question from before a new membership.
        if (seqs.some((seq) => seq <= joinedAt)) return nothing;
        const last = Math.max(joinedAt, ...seqs);
        await this.messages.bulkPut(page.items);
        await this.settle(page.items);
        await this.sync_state.put({
          conversation_id: id,
          joinedAt,
          first: seqs.length === 0 ? null : Math.min(...seqs),
          last,
          hasOlder: page.has_more_before,
          membershipVersion: page.head?.membership_version ?? 0,
          // The head is of a moment before the messages, so none of them is older than it says.
          lastModSeq: page.head?.last_mod_seq ?? 0,
        });
        // An event may have come while the page was on its way.
        return { ...nothing, after: conversation.head.last_seq > last ? last : null };
      },
    );
  }

  /**
   * A page of older messages, at one of the two parts of what is stored. False when it does not fit any more, or when
   * changes were applied since `lastModSeq`, when the page was asked for: one of its messages may have been recalled
   * meanwhile.
   */
  putPage(
    id: string,
    page: Page,
    lastModSeq: number,
    asked: { before?: number; mayStandApart?: boolean },
  ) {
    return this.transaction(
      'rw',
      this.sync_state,
      this.messages,
      this.pending_messages,
      this.pending_files,
      async () => {
        const held = await this.sync_state.get(id);
        if (held === undefined || (held.lastModSeq ?? 0) !== lastModSeq) return false;
        const applied = applyPage(held, page.items, page.has_more_before, asked);
        if (applied === null) return false;
        const { dropped, put } = applied;
        const all = this.messages.where('[conversation_id+seq]');
        if (dropped !== null)
          await all.between([id, dropped.first], [id, dropped.last], true, true).delete();
        // A change of one that is here already may have come as an event while the page was on its way.
        const stored = await this.messages.bulkGet(
          put.map(({ seq }) => [id, seq] as [string, number]),
        );
        await this.messages.bulkPut(
          put.filter((message, index) => message.mod_seq >= (stored[index]?.mod_seq ?? 0)),
        );
        await this.sync_state.put({ ...held, ...applied.held });
        await this.settle(page.items);
        return true;
      },
    );
  }

  /** The server has these messages, so they are no longer on their way: never twice on screen and never missing. */
  private async settle(messages: Message[]) {
    const mine = messages.flatMap(({ client_msg_id: id }) => (id == null ? [] : [id]));
    if (mine.length > 0)
      await this.dropPending(this.pending_messages.where('client_msg_id').anyOf(mine));
  }

  /** Messages and their files. */
  private async dropPending(which: Collection<Pending, number>) {
    const ids = (await which.toArray()).map(({ client_msg_id: id }) => id);
    await which.delete();
    await this.pending_files.bulkDelete(ids);
  }

  /** All of them wait now, in this order, or none. Throws when the browser does not store them. */
  async queue(messages: Pending[], files: ReadonlyMap<string, FileContent>) {
    await this.transaction('rw', this.pending_messages, this.pending_files, async () => {
      await this.pending_files.bulkAdd(
        [...files].map(([client_msg_id, file]) => ({ client_msg_id, ...file })),
      );
      await this.pending_messages.bulkAdd(messages);
    });
  }

  /** What the browser has found out about a picture after it began to wait. Without an effect once the server has it. */
  async addPreview(key: string, { width, height, image }: Preview) {
    await this.transaction('rw', this.pending_messages, this.pending_files, async () => {
      const message = await this.pending_messages.get({ client_msg_id: key });
      const stored = await this.pending_files.get(key);
      if (message?.file === undefined || stored === undefined) return;
      await this.pending_messages.put({ ...message, file: { ...message.file, width, height } });
      await this.pending_files.put({ ...stored, preview: image });
    });
  }

  /** Changes a message that waits. False when it is not there any more: the user has deleted it, or the server has it. */
  changePending(order: number, change: (stored: Pending) => Pending): Promise<boolean> {
    return this.transaction('rw', this.pending_messages, async () => {
      const stored = await this.pending_messages.get(order);
      if (stored === undefined) return false;
      await this.pending_messages.put(change(stored));
      return true;
    });
  }

  /** Deletes one that waits, with its file, if `canGo`. */
  discard(clientMsgId: string, canGo: (stored: Pending) => boolean): Promise<void> {
    return this.transaction('rw', this.pending_messages, this.pending_files, () =>
      this.dropPending(
        this.pending_messages.where('client_msg_id').equals(clientMsgId).filter(canGo),
      ),
    );
  }

  /** What applyMessages() has to know about the stored messages. */
  private async versions(id: string, { last }: Held, received: Message[]) {
    const waiting = await this.messages
      .where('[conversation_id+seq]')
      .between([id, last], [id, Infinity], false)
      .toArray();
    const same = await this.messages.bulkGet(
      received.map(({ seq }) => [id, seq] as [string, number]),
    );
    return new Map(
      [...waiting, ...same].flatMap((message) =>
        message === undefined ? [] : [[message.seq, message.mod_seq] as const],
      ),
    );
  }
}

/** Whether a conversation is within what was read of the list. */
export const isListed = (place: Place, until: Place | null) =>
  until === null || compareConversations(place, until) <= 0;

/**
 * Everybody who watches the store reads it again. Dexie does that by itself after a change, also in the other tabs, but
 * those hear of it only in a browser with BroadcastChannel.
 */
export function readStoreAgain() {
  Dexie.on.storagemutated.fire({ all: new RangeSet(-Infinity, [[]]) });
}

let isAsleep = false;
/**
 * The browser is about to freeze this page. It would still hear that another tab has stored something, but get no answer
 * from the database any more: a read that begins then never ends, and holds up what the other tabs want to write.
 */
export const letStoreSleep = () => {
  isAsleep = true;
};
export const isStoreAsleep = () => isAsleep;
export function wakeStore() {
  if (!isAsleep) return;
  isAsleep = false;
  readStoreAgain();
}

/** Deletes the data of every account, or of every one but this (FR-004). Other tabs close theirs by themselves. */
export async function deleteStores(except?: string) {
  const names = await Dexie.getDatabaseNames();
  const others = names.filter(
    (name) => name.startsWith(PREFIX) && name !== PREFIX + (except ?? ''),
  );
  await Promise.all(others.map((name) => Dexie.delete(name)));
}
