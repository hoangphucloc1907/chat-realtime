import { Dexie } from 'dexie';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { session } from '../api/session';
import { createHistory, type History } from '../test/history';
import { ME, problem, serve } from '../test/server';
import { FakeSocket, withoutTurns } from '../test/tabs';
import { createEngine, type Engine } from './engine';
import { deleteStores } from './store';

// STORY-0409: many frames at once are few changes of the store, and still count one by one.

const stops: (() => void)[] = [];
beforeEach(() => {
  vi.stubGlobal('WebSocket', FakeSocket);
  FakeSocket.all = [];
});
afterEach(async () => {
  vi.restoreAllMocks();
  for (const stop of stops.splice(0)) stop();
  await deleteStores();
});

const hello = (history: History, capabilities: string[] = ['receipts.v1']) => {
  const socket = FakeSocket.all.at(-1);
  if (socket === undefined) throw new Error('No WebSocket');
  socket.say('hello_ok', { data_epoch: history.epoch, capabilities });
  return socket;
};
const isCurrent = (engine: Engine) =>
  vi.waitFor(
    () => {
      expect(engine.isCurrent()).toBe(true);
    },
    { timeout: 4_000 },
  );

async function open(history: History) {
  const sent = serve(history.routes);
  stops.push(session.start());
  await session.refresh();
  const engine = createEngine(ME);
  const stop = engine.start();
  stops.push(stop);
  await engine.loadInbox();
  await engine.connect();
  const socket = hello(history);
  // The sync asks for the receipts of whatever is open, too. Afterwards only opening the conversation does, once.
  await isCurrent(engine);
  stops.push(engine.openThread(history.id));
  // The last thing that opening asks for. Later it would look like a request because of the messages of a test.
  await vi.waitFor(
    async () => {
      expect((await engine.store.sync_state.get(history.id))?.receipts?.people).toEqual({});
    },
    { timeout: 4_000 },
  );
  return { engine, socket, stop, sent };
}

const seqsOf = async ({ store }: Engine) => (await store.messages.toArray()).map(({ seq }) => seq);
const upTo = (last: number) => Array.from({ length: last }, (_, index) => index + 1);
const expectAll = (engine: Engine, last: number) =>
  vi.waitFor(
    async () => {
      expect((await engine.store.sync_state.get('c1'))?.last).toBe(last);
      expect(await seqsOf(engine)).toEqual(upTo(last));
    },
    { timeout: 8_000 },
  );
/** The largest seq that this device has reported as received. */
const reported = (socket: FakeSocket) =>
  Math.max(
    0,
    ...(socket.sent as { type: string; data?: { items?: { seq: number }[] } }[])
      .filter(({ type }) => type === 'ack_delivered')
      .flatMap(({ data }) => (data?.items ?? []).map(({ seq }) => seq)),
  );

/** Nothing that arrives is stored until the returned function is called. */
function holdBack({ store }: Engine) {
  const together = store.together.bind(store);
  let goOn: () => void = () => undefined;
  const isReady = new Promise<void>((resolve) => (goOn = resolve));
  const held = vi.spyOn(store, 'together').mockImplementation(async (work) => {
    await isReady;
    return together(work);
  });
  return { goOn, held };
}

describe('many frames at once', () => {
  test('1,000 messages are few changes of the store, without a request', async () => {
    const history = createHistory(5, 5);
    const { engine, socket, sent } = await open(history);
    const before = sent.length;
    let changes = 0;
    const count = () => changes++;
    Dexie.on('storagemutated', count);
    stops.push(() => {
      Dexie.on('storagemutated').unsubscribe(count);
    });
    for (let index = 0; index < 1_000; index++)
      socket.say('message.new', { message: history.add() });
    await expectAll(engine, 1_005);
    expect(changes).toBeGreaterThan(5);
    expect(changes).toBeLessThan(30);
    expect(sent.slice(before)).toEqual([]);
    await vi.waitFor(
      () => {
        expect(reported(socket)).toBe(1_005);
      },
      { timeout: 3_000 },
    );
  });

  test('a single message does not wait for others', async () => {
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    const together = vi.spyOn(engine.store, 'together');
    socket.say('message.new', { message: history.add() });
    expect(together).toHaveBeenCalledTimes(1);
    await expectAll(engine, 6);
  });

  test('a frame that is not as in the contract does not take the others with it', async () => {
    const history = createHistory(5, 5);
    const { engine, socket, sent } = await open(history);
    const before = sent.length;
    for (let count = 0; count < 60; count++) {
      if (count === 20) socket.say('message.new', {});
      if (count === 40) socket.say('membership.changed', { conversation: { id: 'c1' } });
      socket.say('message.new', { message: history.add() });
    }
    await expectAll(engine, 65);
    expect(sent.slice(before)).toEqual([]);
  });

  test('a change that fails is no change at all, and nothing of it is reported', async () => {
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    const { store } = engine;
    let isFull = true;
    const put = store.messages.bulkPut.bind(store.messages);
    vi.spyOn(store.messages, 'bulkPut').mockImplementation((...all: Parameters<typeof put>) => {
      // In the middle: what came before it is written already.
      if (isFull && all[0].some(({ seq }) => seq >= 30)) throw new Error('No space left');
      return put(...all);
    });
    const together = vi.spyOn(store, 'together');
    for (let count = 0; count < 50; count++) socket.say('message.new', { message: history.add() });
    await vi.waitFor(async () => {
      expect((await store.sync_state.get('c1'))?.last).toBe(29);
      expect(together.mock.calls.length).toBeGreaterThan(25);
    });
    await new Promise((resolve) => setTimeout(resolve, 1_100));
    expect(await seqsOf(engine)).toEqual(upTo(29));
    expect((await store.conversations.get('c1'))?.head.last_seq).toBe(29);
    expect(reported(socket)).toBe(29);
    isFull = false;
    await engine.refresh();
    await expectAll(engine, 55);
  });

  test('nothing is reported as received before the change that has it is stored', async () => {
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    const { store } = engine;
    const together = store.together.bind(store);
    let isFull = true;
    // The browser says only at the very end that there is no space left.
    vi.spyOn(store, 'together').mockImplementation((work) =>
      together(async (epoch) => {
        await work(epoch);
        if (isFull) throw new Error('No space left');
      }),
    );
    for (let index = 0; index < 20; index++) socket.say('message.new', { message: history.add() });
    // Longer than a report waits for its turn.
    await new Promise((resolve) => setTimeout(resolve, 1_200));
    expect(await seqsOf(engine)).toEqual(upTo(5));
    expect(reported(socket)).toBe(0);
    isFull = false;
    await engine.refresh();
    await expectAll(engine, 25);
    await vi.waitFor(() => {
      expect(reported(socket)).toBe(25);
    });
  });

  test('only a message that is really missing is asked for', async () => {
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    const asked = history.asked.length;
    const later = () => new Promise((resolve) => setTimeout(resolve, 500));
    const [six, seven, eight] = [history.add(), history.add(), history.add()];
    // The first one is stored alone, the others together: only between those one overtakes the other.
    for (const message of [six, eight, seven]) socket.say('message.new', { message });
    await expectAll(engine, 8);
    await later();
    expect(history.asked.slice(asked)).toEqual([]);

    for (let index = 0; index < 50; index++) {
      const message = history.add();
      if (index !== 20) socket.say('message.new', { message });
    }
    await expectAll(engine, 58);
    expect(history.asked.slice(asked)).toEqual(['?after_seq=28&limit=100']);
  });

  test('what goes wrong after a change does not stop the next ones', async () => {
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    const stop = engine.subscribe(() => {
      throw new Error('A screen that cannot be drawn');
    });
    socket.say('membership.changed', { conversation_id: 'another' });
    await vi.waitFor(() => {
      expect(engine.current().searches.get('another')).toBe('missing');
    });
    stop();
    socket.say('message.new', { message: history.add() });
    await expectAll(engine, 6);
  });

  test('of too many the full sync brings what they would have said', async () => {
    const history = createHistory(5, 5);
    const { engine, socket, sent } = await open(history);
    const before = sent.length;
    const together = vi.spyOn(engine.store, 'together');
    // In one go, so that none of them can be stored meanwhile. The last ones do not say that something is missing.
    const frames = Array.from({ length: 900 }, () => history.add());
    for (const message of frames) socket.say('message.new', { message });
    for (let count = 0; count < 1_300; count++) socket.say('typing', {});
    await expectAll(engine, 905);
    expect(sent.slice(before).map(({ route }) => route)).toContain('GET /v1/sync/inbox');
    expect(together.mock.calls.length).toBeLessThan(30);
  });
});

describe('what ends while many frames wait', () => {
  test('after signing out nothing is written any more (FR-004)', async () => {
    const history = createHistory(5, 5);
    const { engine, socket, stop } = await open(history);
    const together = engine.store.together.bind(engine.store);
    let calls = 0;
    const hasStopped = new Promise<void>((resolve) => {
      vi.spyOn(engine.store, 'together').mockImplementation((work) => {
        // In the middle: the second change is on its way, and others wait.
        if (++calls === 2) {
          stop();
          resolve();
        }
        return together(work);
      });
    });
    for (let count = 0; count < 500; count++) socket.say('message.new', { message: history.add() });
    await hasStopped;
    await deleteStores();
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(calls).toBe(2);
    const names = (await indexedDB.databases()).map(({ name }) => name);
    expect(names.filter((name) => name?.startsWith('chat-core.data.'))).toEqual([]);
  });

  test('messages from before a restore are not stored among the restored ones (RB-07)', async () => {
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    const { store } = engine;
    const { goOn, held } = holdBack(engine);
    const old = Array.from({ length: 400 }, () => ({ ...history.add(), id: crypto.randomUUID() }));
    for (const message of old) socket.say('message.new', { message });
    // The server has fewer messages now, and another one has the number of an old one.
    history.messages.length = 5;
    history.epoch = 2;
    history.add();
    const stored = async () => (await store.messages.toArray()).map(({ id }) => id);
    const expectRestored = () =>
      vi.waitFor(async () => {
        expect(await store.epoch()).toBe(2);
        expect(await stored()).toEqual(history.messages.map(({ id }) => id));
      });
    // The list tells it first, as it does for another tab.
    await engine.refresh();
    await expectRestored();
    goOn();
    await vi.waitFor(() => {
      expect(held.mock.calls.length).toBeGreaterThan(4);
    });
    socket.onclose?.({ code: 1006 });
    await engine.connect();
    hello(history).say('message.new', { message: history.add() });
    await expectRestored();
    expect((await store.conversations.get('c1'))?.head.last_seq).toBe(7);
  });

  test('a removal from before an interruption does not take away what came after it', async () => {
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    const { goOn } = holdBack(engine);
    socket.say('membership.changed', { conversation_id: 'c1' });
    // Somebody adds this user again while there is no connection, so no frame says so.
    socket.onclose?.({ code: 1006 });
    history.add();
    await engine.connect();
    hello(history);
    await new Promise((resolve) => setTimeout(resolve, 50));
    goOn();
    await isCurrent(engine);
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect((await engine.store.conversations.get('c1'))?.head.last_seq).toBe(6);
    await engine.readThread('c1');
    expect(await seqsOf(engine)).toEqual(upTo(6));
  });

  test('of too many also the end of an access counts, far down the list (BR-007)', async () => {
    const history = createHistory(5, 5);
    let isMember = true;
    let isDown = false;
    const far = () => ({
      ...history.summary(),
      id: 'far',
      last_activity_at: '2026-12-01T00:00:00Z',
      last_message: null,
    });
    history.routes['GET /v1/sync/inbox'] = ({ url }) => {
      if (isDown) return problem(503, { code: 'unavailable' });
      const answer = { data_epoch: 1, server_time: '2026-12-31T00:00:00Z' };
      return new URL(url).searchParams.has('cursor')
        ? Response.json({ ...answer, items: isMember ? [far()] : [] })
        : Response.json({ ...answer, items: [history.summary()], next_cursor: 'next' });
    };
    history.routes['GET /v1/conversations/far/messages'] = () =>
      isMember
        ? Response.json({ items: [], has_more_before: false, has_more_after: false })
        : problem(404, { code: 'not_found' });
    const { engine, socket } = await open(history);
    await engine.find('far');
    expect(await engine.store.conversations.get('far')).toBeDefined();
    isMember = false;
    isDown = true;
    socket.say('typing', {});
    socket.say('membership.changed', { conversation_id: 'far' });
    for (let count = 0; count < 2_100; count++) socket.say('typing', {});
    await vi.waitFor(() => {
      expect(engine.current().inboxProblem).not.toBeNull();
    });
    // The first attempt has failed; the next one still knows what it has to look for.
    isDown = false;
    await engine.refresh();
    await vi.waitFor(async () => {
      expect(await engine.store.conversations.get('far')).toBeUndefined();
    });
  });

  test('after leaving nothing more is stored, and without access nothing stays (BR-007, BR-008)', async () => {
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    const { store } = engine;
    for (let count = 0; count < 150; count++) socket.say('message.new', { message: history.add() });
    const summary = history.summary();
    socket.say('membership.changed', {
      conversation: { ...summary, me: { ...summary.me, left_at_seq: 155 } },
    });
    for (let count = 0; count < 150; count++) socket.say('message.new', { message: history.add() });
    await vi.waitFor(
      async () => {
        expect((await store.sync_state.get('c1'))?.last).toBeGreaterThanOrEqual(155);
        expect((await store.conversations.get('c1'))?.me.left_at_seq).toBe(155);
      },
      { timeout: 4_000 },
    );
    expect((await store.conversations.get('c1'))?.head.last_seq).toBe(155);

    for (let count = 0; count < 150; count++) socket.say('message.new', { message: history.add() });
    // As the server does it: whoever has no access any more finds nothing there either. The messages after a gap make the
    // client ask for the list again a moment later, and what the list names is stored.
    let answer: () => void = () => undefined;
    const isAnswered = new Promise<void>((resolve) => (answer = resolve));
    history.routes['GET /v1/sync/inbox'] = async () => {
      await isAnswered;
      return Response.json({ items: [], data_epoch: history.epoch });
    };
    history.routes['GET /v1/conversations/c1/messages'] = () => problem(404, { code: 'not_found' });
    socket.say('membership.changed', { conversation_id: 'c1' });
    const expectNothing = async () => {
      expect(engine.current().searches.get('c1')).toBe('missing');
      expect(await store.messages.count()).toBe(0);
      expect(await store.conversations.count()).toBe(0);
    };
    // The event alone deletes everything, before the list can say the same.
    await vi.waitFor(expectNothing, { timeout: 4_000 });
    answer();
    await engine.loadInbox();
    await expectNothing();
  });

  test('two tabs that get the same frames have each message once', async () => {
    withoutTurns(); // Or only one of them would connect.
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    const other = createEngine(ME);
    stops.push(other.start());
    await other.connect();
    const socketOfOther = hello(history);
    expect(socketOfOther).not.toBe(socket);
    stops.push(other.openThread(history.id));
    await isCurrent(other);
    const before = history.asked.length;
    for (let count = 0; count < 600; count++) {
      const message = history.add();
      socket.say('message.new', { message });
      socketOfOther.say('message.new', { message });
    }
    await expectAll(engine, 605);
    await expectAll(other, 605);
    expect((await other.store.conversations.get('c1'))?.head.last_seq).toBe(605);
    expect(history.asked.slice(before)).toEqual([]);
  });

  test('messages before a new membership are gone, those after it stay (BR-008)', async () => {
    const history = createHistory(5, 5);
    const { engine, socket } = await open(history);
    for (let count = 0; count < 50; count++) socket.say('message.new', { message: history.add() });
    history.joinedAt = 60;
    history.add(5);
    history.read = 60;
    socket.say('membership.changed', { conversation: history.summary() });
    for (let count = 0; count < 50; count++) socket.say('message.new', { message: history.add() });
    await vi.waitFor(
      async () => {
        expect(await seqsOf(engine)).toEqual(upTo(110).slice(60));
      },
      { timeout: 4_000 },
    );
  });
});
