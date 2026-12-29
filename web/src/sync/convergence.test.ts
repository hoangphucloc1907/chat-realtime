import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import type { Schema } from '../api/generated/contract';
import { session } from '../api/session';
import { problem, serve, signedIn, TICKET } from '../test/server';
import { FakeSocket } from '../test/tabs';
import { createEngine, type Engine } from './engine';
import type { Receipts } from './core/receipts';
import { deleteStores } from './store';

// State convergence (test-strategy §2): StateConvergenceTests.cs records these files against the real API.

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;
interface State {
  conversations: Conversation[];
  messages: Record<string, Message[]>;
  /** Not for conversations the user has left (BR-008). */
  receipts: Record<string, Schema<'ConversationReceipts'>>;
}
interface Case {
  user_id: string;
  before: State;
  frames: { type: string; data: { message?: Message; conversation_id?: string } }[];
  after: State;
}

const files = import.meta.glob<Case>('../../../tests/StateConvergence/*.json', {
  eager: true,
  import: 'default',
});
const cases = Object.entries(files).map(([path, recorded]) => ({
  name: path.split('/').at(-1)?.replace('.json', '') ?? path,
  recorded,
}));

/** What the api says about a recorded state. */
const answers = (state: State) =>
  Object.fromEntries([
    ['GET /v1/sync/inbox', () => Response.json({ items: state.conversations })],
    ...state.conversations.map(({ id }) => [
      `GET /v1/conversations/${id}/changes`,
      ({ url }: Request) => {
        const after = Number(new URL(url).searchParams.get('after_mod_seq'));
        const items = (state.messages[id] ?? [])
          .filter(({ mod_seq: version }) => version > after)
          .sort((a, b) => a.mod_seq - b.mod_seq);
        return Response.json({ items, has_more: false });
      },
    ]),
    ...state.conversations.map(({ id, head }) => [
      `GET /v1/conversations/${id}/messages`,
      ({ url }: Request) => {
        const after = new URL(url).searchParams.get('after_seq');
        const items = (state.messages[id] ?? []).filter(({ seq }) => seq > Number(after ?? 0));
        return Response.json({ items, has_more_before: false, has_more_after: false, head });
      },
    ]),
    ...state.conversations.map(({ id }) => [
      `GET /v1/conversations/${id}/receipts`,
      () => {
        const known = state.receipts[id];
        return known === undefined ? problem(404, { code: 'not_found' }) : Response.json(known);
      },
    ]),
  ]) as Parameters<typeof serve>[0];

async function stateOf({ store }: Engine): Promise<State> {
  const conversations = await store.conversations.toArray();
  const messages: State['messages'] = {};
  const receipts: State['receipts'] = {};
  for (const { id, me } of conversations) {
    const known = (await store.sync_state.get(id))?.receipts;
    if (known !== undefined && me.left_at_seq == null) receipts[id] = asAnswer(known);
    messages[id] = await store.messages
      .where('[conversation_id+seq]')
      .between([id, 0], [id, Infinity])
      .toArray();
  }
  return { conversations, messages, receipts };
}
/** What is stored in the form of the api. */
const asAnswer = ({ people, counts }: Receipts): Schema<'ConversationReceipts'> =>
  people === null
    ? {
        counts: Object.entries(counts ?? {}).map(([seq, { delivered, read }]) => ({
          seq: Number(seq),
          delivered_count: delivered,
          read_count: read,
        })),
      }
    : {
        items: Object.entries(people).map(([id, { delivered, read }]) => ({
          user_id: id,
          last_delivered_seq: delivered,
          last_read_seq: read,
        })),
      };
const byId = ({ conversations, messages, receipts }: State): State => ({
  conversations: conversations.toSorted((a, b) => a.id.localeCompare(b.id)),
  messages,
  receipts: Object.fromEntries(
    Object.entries(receipts).map(([id, { items, counts }]) => [
      id,
      items === undefined
        ? { counts }
        : { items: items.toSorted((a, b) => a.user_id.localeCompare(b.user_id)) },
    ]),
  ),
});

const stops: (() => void)[] = [];
beforeEach(() => {
  vi.stubGlobal('WebSocket', FakeSocket);
  FakeSocket.all = [];
});
afterEach(async () => {
  for (const stop of stops.splice(0)) stop();
  await deleteStores();
});

async function start({ user_id: userId, before }: Case) {
  const signIn = async () => {
    const answer = (await signedIn().json()) as { user: object };
    return Response.json({ ...answer, user: { ...answer.user, id: userId } });
  };
  const routes = {
    'POST /v1/auth/refresh': signIn,
    [TICKET]: () => Response.json({ ticket: 't', url: 'ws://host/rt/v1' }, { status: 201 }),
  };
  serve(routes);
  stops.push(session.start());
  await session.refresh();
  serve({ ...routes, ...answers(before) });
  const engine = createEngine(userId);
  stops.push(engine.start());
  await engine.loadInbox();
  await engine.connect();
  FakeSocket.all[0]?.say('hello_ok', { capabilities: ['receipts.v1'] });
  for (const { id } of before.conversations) {
    engine.openThread(id);
    await engine.readThread(id);
  }
  await engine.refresh();
  await vi.waitFor(() => {
    expect(engine.isCurrent()).toBe(true);
  });
  await vi.waitFor(async () => {
    expect(byId(await stateOf(engine))).toEqual(byId(before));
  });
  return { engine, routes, socket: FakeSocket.all[0] };
}

test('the backend has recorded cases', () => {
  const names = cases.map(({ name }) => name);
  expect(names).toEqual(
    expect.arrayContaining(['text', 'read_marker', 'receipt', 'receipt.summary']),
  );
});

describe.each(cases)('$name', ({ recorded }) => {
  const { before, frames, after } = recorded;

  test.each([
    ['in the recorded order', frames],
    ['in the other order', frames.toReversed()],
    ['twice', [...frames, ...frames]],
  ])('the frames %s lead to the state of the server', async (_, arriving) => {
    const { engine, routes, socket } = await start(recorded);
    const sent = serve({ ...routes, ...answers(after) });
    for (const { type, data } of arriving) socket?.say(type, data);
    await vi.waitFor(async () => {
      expect(await engine.store.conversations.count()).toBe(after.conversations.length);
    });
    // The messages of a new conversation are read when somebody opens it.
    const isNew = ({ id }: Conversation) => before.conversations.every((each) => each.id !== id);
    for (const { id } of after.conversations.filter(isNew)) engine.openThread(id);
    await vi.waitFor(async () => {
      expect(byId(await stateOf(engine))).toEqual(byId(after));
    });

    // What is known here already changes by the frames alone; only a new read window has to be read.
    const isKnown = after.conversations.every(({ id, me }) =>
      before.conversations.some(
        (each) => each.id === id && each.me.joined_at_seq === me.joined_at_seq,
      ),
    );
    if (isKnown) expect(sent).toEqual([]);
  });

  test('after an interruption the full sync leads to it by itself', async () => {
    const { engine, routes, socket } = await start(recorded);
    socket?.onclose?.({ code: 1006 });
    serve({ ...routes, ...answers(after) });
    await engine.connect();
    FakeSocket.all[1]?.say('hello_ok', { capabilities: ['receipts.v1'] });
    await vi.waitFor(async () => {
      expect(await engine.store.conversations.count()).toBe(after.conversations.length);
    });
    const isNew = ({ id }: Conversation) => before.conversations.every((each) => each.id !== id);
    for (const { id } of after.conversations.filter(isNew)) engine.openThread(id);
    await vi.waitFor(async () => {
      expect(byId(await stateOf(engine))).toEqual(byId(after));
    });
  });

  test('without the frames the next load leads to it as well', async () => {
    const { engine, routes } = await start(recorded);
    serve({ ...routes, ...answers(after) });
    await engine.refresh();
    for (const { id } of after.conversations) engine.openThread(id);
    await vi.waitFor(async () => {
      expect(byId(await stateOf(engine))).toEqual(byId(after));
    });
  });
});

test('a state that is wrong would be noticed', async () => {
  const [first] = cases;
  if (first === undefined) throw new Error('No case');
  const { engine } = await start(first.recorded);
  serve({ 'GET /v1/sync/inbox': () => problem(503, { code: 'unavailable' }) });
  expect(byId(await stateOf(engine))).not.toEqual(byId(first.recorded.after));
});
