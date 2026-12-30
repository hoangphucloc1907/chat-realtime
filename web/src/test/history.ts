import type { Schema } from '../api/generated/contract';
import { ME, problem, signedIn, TICKET, type serve } from './server';

// One group with a long history as the server keeps it, with every way of asking for a page of it.

type Message = Schema<'Message'>;
type Routes = Parameters<typeof serve>[0];

export function createHistory(last: number, read: number, id = 'c1') {
  const messages: Message[] = [];
  const history = {
    id,
    epoch: 1,
    read,
    joinedAt: 0,
    mods: 0,
    messages,
    /** The queries of all questions for messages. */
    asked: [] as string[],
    /** Questions for messages that fail, by a part of their query. */
    failing: null as string | null,
    add(count = 1, sender = 'anh'): Message {
      const seq = messages.length + 1;
      const message: Message = {
        id: `m${String(seq)}`,
        conversation_id: id,
        seq,
        mod_seq: 0,
        sender_id: sender,
        client_msg_id: null,
        type: 'text',
        status: 'completed',
        content: [{ type: 'text', text: `Text ${String(seq)}` }],
        fallback: null,
        created_at: '2026-12-30T00:00:00Z',
      };
      messages.push(message);
      if (sender === ME) history.read = seq;
      return count > 1 ? history.add(count - 1, sender) : message;
    },
    edit(seq: number): Message {
      const before = messages[seq - 1];
      if (before === undefined) throw new Error(`No message ${String(seq)}`);
      const version = ++history.mods;
      const text = `Text ${String(seq)}, version ${String(version)}`;
      const after = { ...before, mod_seq: version, content: [{ type: 'text' as const, text }] };
      messages[seq - 1] = after;
      return after;
    },
    head: () => ({
      last_seq: messages.length,
      last_mod_seq: history.mods,
      membership_version: 1,
    }),
    summary: (): Schema<'ConversationSummary'> => ({
      id,
      kind: 'group',
      title: 'Group',
      status: 'active',
      head: history.head(),
      last_activity_at: '2026-12-30T00:00:00Z',
      member_count: 3,
      last_message: messages.at(-1) ?? null,
      me: {
        role: 'member',
        member_type: 'user',
        joined_at_seq: history.joinedAt,
        last_read_seq: history.read,
        last_delivered_seq: history.read,
        unread_count: messages.length - Math.max(history.read, history.joinedAt),
        request_state: 'none',
      },
    }),
    /** As HistoryRange.cs does it. */
    page(query: URLSearchParams) {
      const [oldest, newest] = [history.joinedAt + 1, messages.length];
      const limit = Number(query.get('limit') ?? 50);
      const [after, around, before] = ['after_seq', 'around_seq', 'before_seq'].map((name) =>
        query.has(name) ? Number(query.get(name)) : null,
      );
      let [first, last] = [oldest, newest];
      if (after != null) {
        first = Math.max(after + 1, oldest);
        last = Math.min(first + limit - 1, newest);
      } else if (around != null) {
        last = Math.min(Math.max(around - limit / 2, oldest) + limit - 1, newest);
        first = Math.max(last - limit + 1, oldest);
      } else if (before != null) {
        last = Math.min(before - 1, newest);
        first = Math.max(last - limit + 1, oldest);
      }
      return {
        items: messages.slice(first - 1, last),
        has_more_before: first > oldest,
        has_more_after: last < newest,
        head: history.head(),
      };
    },
    routes: {} as Routes,
  };
  if (last > 0) history.add(last);
  history.read = read;
  const path = `/v1/conversations/${id}`;
  history.routes = {
    'POST /v1/auth/refresh': () => signedIn(),
    [TICKET]: () => Response.json({ ticket: 't', url: 'ws://host/rt/v1' }, { status: 201 }),
    'GET /v1/sync/inbox': () =>
      Response.json({ items: [history.summary()], data_epoch: history.epoch }),
    [`GET ${path}/messages`]: ({ url }) => {
      const { search, searchParams } = new URL(url);
      history.asked.push(search);
      return history.failing !== null && search.includes(history.failing)
        ? problem(503, { code: 'unavailable' })
        : Response.json(history.page(searchParams));
    },
    [`GET ${path}/changes`]: ({ url }) => {
      const after = Number(new URL(url).searchParams.get('after_mod_seq'));
      const changed = messages
        .filter(({ mod_seq: version }) => version > after)
        .sort((a, b) => a.mod_seq - b.mod_seq);
      return Response.json({ items: changed.slice(0, 100), has_more: changed.length > 100 });
    },
    [`GET ${path}/receipts`]: () => Response.json({ items: [] }),
    [`GET ${path}/members`]: () => Response.json({ items: [] }),
    [`POST ${path}/read`]: () => new Response(null, { status: 202 }),
  };
  return history;
}
export type History = ReturnType<typeof createHistory>;
