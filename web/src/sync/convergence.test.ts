import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import type { Schema } from '../api/generated/contract';
import { session } from '../api/session';
import { createHistory } from '../test/history';
import { ME, problem, serve, signedIn, TICKET } from '../test/server';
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

/** The same numbers for the same seed, so that a failure can be repeated. */
function randomOf(seed: number) {
  let state = seed;
  return (below: number) => {
    state = (state * 48_271) % 2_147_483_647;
    return state % below;
  };
}
const isCurrent = (engine: Engine) =>
  vi.waitFor(
    () => {
      expect(engine.isCurrent()).toBe(true);
    },
    { timeout: 4_000 },
  );
async function openAt(history: ReturnType<typeof createHistory>) {
  serve(history.routes);
  stops.push(session.start());
  await session.refresh();
  const engine = createEngine(ME);
  const stop = engine.start();
  stops.push(stop);
  await engine.loadInbox();
  await engine.connect();
  const socket = FakeSocket.all.at(-1);
  socket?.say('hello_ok', { data_epoch: history.epoch });
  engine.openThread(history.id);
  await isCurrent(engine);
  return { engine, socket, stop };
}

// STORY-0508: the same for messages in two parts with a gap between them.
describe('two parts of a conversation', () => {
  test.each(Array.from({ length: 12 }, (_, index) => index + 1))(
    'random frames, losses and pages lead to what loading again brings (%i)',
    async (seed) => {
      const random = randomOf(seed * 7_919);
      const history = createHistory(320 + random(200), 60 + random(80));
      const { engine, socket, stop } = await openAt(history);
      const held = async () => {
        const it = await engine.store.sync_state.get(history.id);
        if (it === undefined) throw new Error('Nothing is stored');
        return it;
      };
      await vi.waitFor(async () => {
        expect((await held()).apart).toBeDefined();
      });
      /** Everything between the ends of a part is there, and nothing else. */
      const check = async () => {
        const [{ first, last, apart }, stored] = await engine.store.transaction(
          'r',
          engine.store.sync_state,
          engine.store.messages,
          async () => [await held(), await engine.store.messages.toArray()] as const,
        );
        const seqs = new Set(stored.map(({ seq }) => seq));
        const parts = [apart, { first: first ?? 0, last }].filter((part) => part !== undefined);
        for (const part of parts)
          for (let seq = part.first; seq <= part.last; seq++) expect(seqs.has(seq)).toBe(true);
        const count = parts.reduce((sum, part) => sum + part.last - part.first + 1, 0);
        expect(stored.filter(({ seq }) => seq <= last)).toHaveLength(count);
        if (apart) expect(apart.last + 1).toBeLessThan(first ?? 0);
      };

      const late: { type: string; message: Message }[] = [];
      for (let step = 0; step < 40; step++) {
        const chance = random(10);
        const { first, apart } = await held();
        if (chance < 5) {
          const type = chance < 2 ? 'message.new' : 'message.updated';
          const message =
            type === 'message.new'
              ? history.add()
              : history.edit(1 + random(history.messages.length));
          const fate = random(4);
          if (fate !== 0) late.push({ type, message }); // Otherwise it is lost.
          if (fate === 1) late.push({ type, message });
        } else if (chance < 8) {
          const [frame] = late.splice(random(Math.max(late.length, 1)), 1);
          if (frame) socket?.say(frame.type, { message: frame.message });
        } else if (chance === 8 && apart) void engine.loadNewer(history.id, apart.last);
        else if (first !== null) void engine.loadOlder(history.id, first);
        if (random(3) === 0) await new Promise((resolve) => setTimeout(resolve, 2));
        await check();
      }
      for (const { type, message } of late) socket?.say(type, { message });
      await engine.refresh();
      await isCurrent(engine);

      const changesArrive = () =>
        vi.waitFor(
          async () => {
            const stored = await engine.store.messages.toArray();
            expect(stored).toEqual(stored.map(({ seq }) => history.messages[seq - 1]));
            expect((await held()).last).toBe(history.messages.length);
          },
          { timeout: 4_000 },
        );
      await changesArrive();
      await check();
      for (let page = 0; page < 20; page++) {
        const { apart } = await held();
        if (apart === undefined) break;
        await engine.loadNewer(history.id, apart.last);
      }
      for (;;) {
        const { first, hasOlder } = await held();
        if (!hasOlder || first === null) break;
        await engine.loadOlder(history.id, first);
      }
      await check();
      const [before, summary] = [
        await engine.store.messages.toArray(),
        await engine.store.conversations.toArray(),
      ];
      expect(before).toHaveLength(history.messages.length);

      // Nothing is stored any more, and everything is loaded again.
      stop();
      await new Promise((resolve) => setTimeout(resolve, 5));
      await deleteStores();
      const again = await openAt(history);
      for (;;) {
        const it = await again.engine.store.sync_state.get(history.id);
        if (it?.first == null || (!it.hasOlder && it.apart === undefined)) break;
        await again.engine.loadOlder(history.id, it.first);
      }
      expect(before).toEqual(await again.engine.store.messages.toArray());
      expect(summary).toEqual(await again.engine.store.conversations.toArray());
    },
  );
});

// STORY-0409: the same for many frames of all kinds that arrive faster than they can be stored.
describe('many frames at once', () => {
  test.each(Array.from({ length: 12 }, (_, index) => index + 1))(
    'in random order, twice, with losses and a change that fails, lead to what loading again brings (%i)',
    async (seed) => {
      const random = randomOf(seed * 6_131);
      const history = createHistory(40, 40);
      const people = new Map([
        ['anh', 0],
        ['thu', 0],
      ]);
      let questions = 0;
      history.routes[`GET /v1/conversations/${history.id}/receipts`] = () => {
        questions++;
        return Response.json({
          items: [...people].map(([user_id, seq]) => ({
            user_id,
            last_delivered_seq: seq,
            last_read_seq: seq,
          })),
        });
      };
      const { engine, socket, stop } = await openAt(history);
      const { store } = engine;
      const frames: { type: string; data: object }[] = [];
      for (let step = 0; step < 400; step++) {
        const chance = random(20);
        let frame: (typeof frames)[number];
        if (chance < 12) {
          const sender = ['anh', 'thu', ME][random(8)] ?? 'anh';
          frame = { type: 'message.new', data: { message: history.add(1, sender) } };
          if (sender !== ME) people.set(sender, history.messages.length);
        } else if (chance < 15) {
          const message = history.edit(1 + random(history.messages.length));
          frame = { type: 'message.updated', data: { message } };
        } else if (chance < 17) {
          const seq = history.messages.length;
          people.set('thu', seq);
          const receipt = { user_id: 'thu', last_delivered_seq: seq, last_read_seq: seq };
          frame = { type: 'receipt', data: { conversation_id: history.id, receipt } };
        } else if (chance === 17) {
          history.read = history.messages.length;
          const pointers = { last_delivered_seq: history.read, last_read_seq: history.read };
          frame = { type: 'read_marker', data: { conversation_id: history.id, ...pointers } };
        } else if (chance === 18) {
          frame = { type: 'conversation.updated', data: { conversation: history.summary() } };
        } else frame = { type: 'message.new', data: random(2) === 0 ? {} : { message: null } };
        const fate = random(12);
        if (fate !== 0) frames.push(frame); // Otherwise it is lost.
        if (fate === 1) frames.push(frame);
      }
      for (let index = frames.length - 1; index > 0; index--) {
        const other = Math.max(0, index - random(20));
        [frames[index], frames[other]] = [frames[other], frames[index]] as [never, never];
      }
      // One change of the store fails when half of it is written.
      let changes = 0;
      const put = store.messages.bulkPut.bind(store.messages);
      const failing = vi
        .spyOn(store.messages, 'bulkPut')
        .mockImplementation((...all: Parameters<typeof put>) => {
          if (++changes === 70) throw new Error('Not now');
          return put(...all);
        });

      for (const [index, { type, data }] of frames.entries()) {
        socket?.say(type, data);
        if (random(60) === 0) await new Promise((resolve) => setTimeout(resolve, random(4)));
        if (index % 50 !== 0) continue;
        // Whatever is here has no gap up to `last`.
        const [held, stored] = await store.transaction('r', store.sync_state, store.messages, () =>
          Promise.all([store.sync_state.get(history.id), store.messages.toArray()]),
        );
        const seqs = new Set(stored.map(({ seq }) => seq));
        for (let seq = held?.first ?? 1; seq <= (held?.last ?? 0); seq++)
          expect(seqs.has(seq)).toBe(true);
      }
      await vi.waitFor(
        () => {
          expect(changes).toBeGreaterThan(70);
        },
        { timeout: 4_000 },
      );
      failing.mockRestore();
      const before = questions;
      socket?.say('resync_required', { reason: 'stream_trimmed' });
      // It waits behind all other frames. Until its turn a load because of a gap may have brought all messages, and the
      // engine calls itself current, while frames about receipts are still to be stored.
      await vi.waitFor(
        () => {
          expect(questions).toBeGreaterThan(before);
        },
        { timeout: 4_000 },
      );
      await vi.waitFor(
        async () => {
          expect(await store.messages.toArray()).toEqual(history.messages);
          expect((await store.sync_state.get(history.id))?.lastModSeq).toBe(history.mods);
        },
        { timeout: 4_000 },
      );
      await isCurrent(engine);
      const state = () => stateOf(engine);
      await vi.waitFor(async () => {
        const items = (await state()).receipts[history.id]?.items ?? [];
        // Also what a frame would have said that was lost.
        expect(new Map(items.map((each) => [each.user_id, each.last_read_seq]))).toEqual(people);
      });
      const reached = byId(await state());

      stop();
      await new Promise((resolve) => setTimeout(resolve, 5));
      await deleteStores();
      const again = await openAt(history);
      for (;;) {
        const held = await again.engine.store.sync_state.get(history.id);
        if (held?.first == null || !held.hasOlder) break;
        await again.engine.loadOlder(history.id, held.first);
      }
      await vi.waitFor(async () => {
        expect(byId(await stateOf(again.engine))).toEqual(reached);
      });
    },
  );
});
