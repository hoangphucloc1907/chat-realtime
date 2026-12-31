import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { session } from '../api/session';
import { createHistory, type History } from '../test/history';
import { ME, problem, serve } from '../test/server';
import { FakeChannel, FakeSocket, withoutTurns } from '../test/tabs';
import { createEngine, type Engine } from './engine';
import { deleteStores } from './store';

// STORY-0405: the tabs of one browser share one connection (ADR-0018). Each engine here is a tab.

const stops: (() => void)[] = [];
const sockets = () => FakeSocket.all;
const until = (check: () => Promise<void> | void) => vi.waitFor(check, { timeout: 5_000 });
const quietly = () => new Promise((resolve) => setTimeout(resolve, 50));

function openTab() {
  const engine = createEngine(ME);
  const stop = engine.start();
  const channel = FakeChannel.all.at(-1);
  const leave = engine.openThread('c1');
  void engine.refresh();
  void engine.connect();
  let isClosed = false;
  const tab = {
    engine,
    /** The browser stops this tab without a word: the others hear nothing of it, and its connection is dead. */
    freeze: () => channel?.freeze(),
    thaw: () => channel?.thaw(),
    close: () => {
      if (isClosed) return;
      isClosed = true;
      leave();
      stop();
    },
  };
  stops.push(tab.close);
  return tab;
}
/** The gateway accepts the connection with this number. */
async function welcome(history: History, number = sockets().length) {
  await until(() => {
    expect(sockets().length).toBeGreaterThanOrEqual(number);
  });
  const socket = sockets()[number - 1];
  if (socket === undefined) throw new Error('No WebSocket');
  const capabilities = ['receipts.v1', 'presence.v1'];
  socket.say('hello_ok', { data_epoch: history.epoch, capabilities });
  return socket;
}
const isCurrent = (...engines: Engine[]) =>
  until(() => {
    expect(engines.map((engine) => engine.isCurrent())).toEqual(engines.map(() => true));
  });
async function start(count: number, history = createHistory(3, 3)) {
  const sent = serve(history.routes);
  stops.push(session.start());
  await session.refresh();
  const tabs = Array.from({ length: count }, openTab);
  const socket = await welcome(history, 1);
  await isCurrent(...tabs.map(({ engine }) => engine));
  return { history, sent, tabs, socket };
}
const seqsOf = async ({ store }: Engine) => (await store.messages.toArray()).map(({ seq }) => seq);
const expectAll = (engine: Engine, last: number) =>
  until(async () => {
    expect(await seqsOf(engine)).toEqual(Array.from({ length: last }, (_, index) => index + 1));
  });
const get = <Item>(items: Item[], index: number) => {
  const item = items[index];
  if (item === undefined) throw new Error(`Nothing at ${String(index)}`);
  return item;
};
const asksOf = (socket: FakeSocket | undefined) =>
  (socket?.sent as { type: string; data: { user_ids: string[] } }[])
    .filter(({ type }) => type === 'presence_subscribe')
    .map(({ data }) => data.user_ids);

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'], shouldAdvanceTime: true });
  vi.stubGlobal('WebSocket', FakeSocket);
  vi.stubGlobal('BroadcastChannel', FakeChannel);
  FakeSocket.all = [];
  vi.spyOn(Math, 'random').mockReturnValue(0.01);
});
afterEach(async () => {
  vi.useRealTimers();
  for (const stop of stops.splice(0).reverse()) stop();
  FakeChannel.all = [];
  vi.restoreAllMocks();
  await deleteStores();
});

describe('one connection', () => {
  test('three tabs that start at the same moment have one, and all of them are current', async () => {
    const { history, tabs, socket, sent } = await start(3);
    await quietly();
    expect(sockets()).toHaveLength(1);
    const before = sent.length;
    socket.say('message.new', { message: history.add() });
    for (const { engine } of tabs) {
      await expectAll(engine, 4);
      expect(engine.isCurrent()).toBe(true); // So nobody asks every 15 s.
    }
    expect(sent.slice(before).filter(({ route }) => route.startsWith('GET'))).toEqual([]);
  });

  test('a tab that comes later uses the one that is there', async () => {
    const { tabs } = await start(1);
    const { engine } = openTab();
    await isCurrent(engine, get(tabs, 0).engine);
    expect(sockets()).toHaveLength(1);
  });

  test('its end and its return are known in all tabs', async () => {
    const { history, tabs, socket } = await start(2);
    const engines = tabs.map(({ engine }) => engine);
    vi.mocked(Math.random).mockReturnValue(1);
    socket.onclose?.({ code: 1006 });
    await until(() => {
      expect(engines.map((engine) => engine.isLive())).toEqual([false, false]);
    });
    history.add();
    // Somebody looks at the other tab: nobody waits for the pause any more.
    document.dispatchEvent(new Event('visibilitychange'));
    await welcome(history, 2);
    await isCurrent(...engines);
    for (const engine of engines) await expectAll(engine, 4);
  });

  test('somebody who looks at any tab shortens the pause of the one with the connection', async () => {
    const { history, tabs, socket } = await start(2);
    const another = new FakeChannel(`chat-core.tabs.${ME}`);
    const heard: string[] = [];
    another.addEventListener('message', (event) => {
      heard.push((event as MessageEvent<{ type: string }>).data.type);
    });
    document.dispatchEvent(new Event('visibilitychange'));
    await quietly();
    expect(heard.filter((type) => type === 'look')).toHaveLength(1); // Of the tab without it.
    vi.mocked(Math.random).mockReturnValue(1);
    socket.onclose?.({ code: 1006 });
    await quietly();
    expect(sockets()).toHaveLength(1);
    another.postMessage({ type: 'look' });
    await quietly();
    expect(sockets()).toHaveLength(2);
    await welcome(history, 2);
    await isCurrent(...tabs.map(({ engine }) => engine));
  });

  test('a tab whose version is too old lets the next one try (4009)', async () => {
    const { history, tabs, socket } = await start(2);
    socket.onclose?.({ code: 4009 });
    await welcome(history, 2);
    await isCurrent(get(tabs, 1).engine);
    expect(tabs.map(({ engine }) => engine.current().isOutdated)).toEqual([true, false]);
    await quietly();
    expect(sockets()).toHaveLength(2);
  });

  test('something else in this browser has connected (4002): back only when somebody looks', async () => {
    const { history, tabs, socket } = await start(1);
    socket.onclose?.({ code: 4002 });
    dispatchEvent(new Event('online'));
    await quietly();
    expect(sockets()).toHaveLength(1);
    document.dispatchEvent(new Event('visibilitychange'));
    await welcome(history, 2);
    await isCurrent(get(tabs, 0).engine);
  });
});

describe('another tab takes over', () => {
  test('when the one with the connection closes: nothing in between is lost or there twice', async () => {
    const { history, tabs, socket } = await start(3);
    const message = history.add();
    socket.say('message.new', { message });
    history.add(); // On its way when the tab closes.
    get(tabs, 0).close();
    expect(socket.isClosed).toBe(true);
    history.add();
    const next = await welcome(history, 2);
    for (const each of [message, history.add()]) next.say('message.new', { message: each });
    for (const { engine } of tabs.slice(1)) await expectAll(engine, 7);
    await isCurrent(...tabs.slice(1).map(({ engine }) => engine));
    await quietly();
    expect(sockets()).toHaveLength(2);
  });

  test('when it is frozen without a word: within 25 s, and it does not come back when it wakes up', async () => {
    const { history, tabs, socket } = await start(3);
    get(tabs, 0).freeze();
    history.add();
    for (let second = 0; second < 25; second++) await vi.advanceTimersByTimeAsync(1_000);
    expect(sockets()).toHaveLength(2);
    const next = await welcome(history, 2);
    next.say('message.new', { message: history.add() });
    await expectAll(get(tabs, 1).engine, 5);

    get(tabs, 0).thaw();
    socket.onclose?.({ code: 4002 });
    await isCurrent(...tabs.map(({ engine }) => engine));
    next.say('message.new', { message: history.add() });
    for (const { engine } of tabs) await expectAll(engine, 6);
    expect(sockets()).toHaveLength(2);
  });

  test('what waits in a connection that slept too long is not applied: it may be out of date', async () => {
    const { history, tabs, socket } = await start(1);
    vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 61_000);
    // Removed, and added again since: another tab has stored that.
    socket.say('membership.changed', { conversation_id: 'c1', change: 'removed' });
    await quietly();
    const { engine } = get(tabs, 0);
    expect(await engine.store.conversations.get('c1')).toBeDefined();
    expect(socket.isClosed).toBe(true);
    await welcome(history, 2);
    await isCurrent(engine);
  });

  test('the gateway says how long a connection may be silent', async () => {
    const history = createHistory(3, 3);
    serve(history.routes);
    stops.push(session.start());
    await session.refresh();
    const { engine } = openTab();
    await until(() => {
      expect(sockets()).toHaveLength(1);
    });
    const [socket] = sockets();
    const now = Date.now();
    socket?.say('hello_ok', { heartbeat_interval_ms: 5_000, idle_timeout_ms: 60_000 });
    // In the background a ping is late.
    const clock = vi.spyOn(Date, 'now').mockReturnValue(now + 31_000);
    socket?.say('pong');
    expect(engine.isLive()).toBe(true);
    clock.mockReturnValue(now + 31_000 + 61_000);
    socket?.say('pong');
    expect(engine.isLive()).toBe(false);
  });

  test.each([
    ['the tab with the connection', 0],
    ['another tab', 1],
  ])('what %s was sending when it stopped is sent, once and in order', async (_, writer) => {
    const history = createHistory(3, 3);
    const stored: string[] = [];
    const attempts: string[] = [];
    let isStuck = true;
    history.routes['POST /v1/conversations/c1/messages'] = async (_request, body) => {
      const { client_msg_id: id, content } = body as {
        client_msg_id: string;
        content: { text: string }[];
      };
      attempts.push(id);
      // Stored, but the tab that has sent it never sees the answer.
      if (!stored.includes(id)) {
        stored.push(id);
        history.add(1, ME);
        Object.assign(history.messages.at(-1) ?? {}, { client_msg_id: id, content });
      }
      if (isStuck) {
        isStuck = false;
        await new Promise(() => undefined);
      }
      return Response.json(history.messages.find(({ client_msg_id: each }) => each === id));
    };
    const { tabs } = await start(2, history);
    const [dying, other] = [get(tabs, writer), get(tabs, 1 - writer)];
    await dying.engine.send('c1', 'One');
    await dying.engine.send('c1', 'Two');
    await until(() => {
      expect(attempts).toHaveLength(1);
    });
    await quietly();
    dying.freeze();
    for (let second = 0; second < 30; second++) await vi.advanceTimersByTimeAsync(1_000);
    await until(async () => {
      expect(await other.engine.store.pending_messages.count()).toBe(0);
    });
    await expectAll(other.engine, 5);
    const texts = history.messages.slice(3).map(({ content }) => content?.[0]);
    expect(texts).toMatchObject([{ text: 'One' }, { text: 'Two' }]);
    expect(stored).toHaveLength(2);
    expect(attempts[1]).toBe(attempts[0]);
  });
});

describe('what a tab leaves behind', () => {
  test('a message whose answer never came may be stored: nobody can delete it', async () => {
    const history = createHistory(3, 3);
    let attempts = 0;
    history.routes['POST /v1/conversations/c1/messages'] = async () => {
      if (++attempts === 1) await new Promise(() => undefined);
      return problem(429, { code: 'rate_limited', retry_after_seconds: 60 });
    };
    const { tabs } = await start(2, history);
    const other = get(tabs, 1).engine;
    await get(tabs, 0).engine.send('c1', 'One');
    await until(() => {
      expect(attempts).toBe(1);
    });
    await quietly();
    get(tabs, 0).close();
    await until(async () => {
      const [pending] = await other.store.pending_messages.toArray();
      expect(pending?.problem?.code).toBe('rate_limited');
      expect(pending?.mayBeStored).toBe(true);
    });
  });

  test('a conversation without access does not come back with an answer that another tab waits for (BR-007)', async () => {
    const { history, tabs, socket } = await start(2);
    const { engine } = get(tabs, 1);
    let answer: () => void = () => undefined;
    const isAnswered = new Promise<void>((resolve) => {
      answer = resolve;
    });
    const old = { items: [history.summary()], data_epoch: 1 };
    serve({
      ...history.routes,
      'GET /v1/sync/inbox': async () => {
        await isAnswered;
        return Response.json(old);
      },
      'GET /v1/conversations/c1/messages': () => problem(404, { code: 'not_found' }),
    });
    const loading = engine.loadInbox();
    await quietly();
    socket.say('membership.changed', { conversation_id: 'c1', change: 'removed' });
    await until(async () => {
      expect(await engine.store.conversations.count()).toBe(0);
    });
    await quietly();
    answer();
    await loading;
    await quietly();
    expect(await engine.store.conversations.count()).toBe(0);
    expect(engine.current().searches.get('c1')).toBe('missing');
  });

  test('a tab that learns late that its turn is lost still knows of the new connection', async () => {
    // As in a browser: what the others have said comes out before the lock is known to be lost.
    let tellIt: () => void = () => undefined;
    const isTold = new Promise<void>((resolve) => {
      tellIt = resolve;
    });
    const { locks } = navigator;
    const request = Reflect.get(locks, 'request') as (...args: unknown[]) => Promise<unknown>;
    vi.spyOn(locks, 'request').mockImplementation(async (...args: unknown[]) => {
      try {
        return await Reflect.apply(request, locks, args);
      } catch (error) {
        if (String(args[0]).includes('connection')) await isTold;
        throw error;
      }
    });
    const { history, tabs } = await start(2);
    get(tabs, 0).freeze();
    for (let second = 0; second < 25; second++) await vi.advanceTimersByTimeAsync(1_000);
    await welcome(history, 2);
    await quietly();
    get(tabs, 0).thaw();
    await quietly();
    tellIt();
    await quietly();
    await isCurrent(...tabs.map(({ engine }) => engine));
    expect(sockets()).toHaveLength(2);
  });

  test('a tab without the connection reports again after a new one, also when the server had refused', async () => {
    const history = createHistory(6, 3);
    let isOff = true;
    const reported: number[] = [];
    history.routes['POST /v1/conversations/c1/read'] = (_request, body) => {
      if (isOff) return problem(404, { code: 'not_found' });
      reported.push((body as { read_seq: number }).read_seq);
      return new Response(null, { status: 202 });
    };
    const { tabs, socket } = await start(2, history);
    const { engine } = get(tabs, 1);
    await engine.markRead('c1', 4);
    await vi.advanceTimersByTimeAsync(1_500);
    isOff = false;
    socket.onclose?.({ code: 1012 });
    await welcome(history, 2);
    await isCurrent(engine);
    await engine.markRead('c1', 6);
    await vi.advanceTimersByTimeAsync(1_500);
    await until(() => {
      expect(reported).toContain(6);
    });
  });
});

describe('what the tabs tell each other', () => {
  test('a restore from a backup that one tab has noticed (data_epoch, RB-07)', async () => {
    const { history, tabs, socket } = await start(3);
    history.epoch = 2;
    history.messages.length = 2;
    await get(tabs, 1).engine.loadInbox(); // Only this one asks.
    for (const { engine } of tabs) await expectAll(engine, 2);
    // The events of the old connection have the old numbers: until there is a new one all tabs ask.
    await until(() => {
      expect(tabs.map(({ engine }) => engine.isCurrent())).toEqual([false, false, false]);
    });
    socket.onclose?.({ code: 1006 });
    await welcome(history, 2);
    await isCurrent(...tabs.map(({ engine }) => engine));
    for (const { engine } of tabs) await expectAll(engine, 2);
  });

  test('a new read window: the tab that shows the conversation reads it again (BR-008)', async () => {
    const history = createHistory(3, 3);
    serve(history.routes);
    stops.push(session.start());
    await session.refresh();
    const first = createEngine(ME); // Has the connection, and shows the list only.
    stops.push(first.start());
    void first.connect();
    void first.refresh();
    const socket = await welcome(history, 1);
    const { engine } = openTab();
    await isCurrent(first, engine);
    history.joinedAt = 3;
    history.add(2);
    socket.say('membership.changed', { conversation: history.summary() });
    await until(async () => {
      expect(await seqsOf(engine)).toEqual([4, 5]);
    });
  });

  test('members who come and go: the tab that shows the conversation reads the receipts again', async () => {
    const history = createHistory(3, 3);
    let asked = 0;
    history.routes['GET /v1/conversations/c1/receipts'] = () => {
      asked++;
      return Response.json({ items: [] });
    };
    serve(history.routes);
    stops.push(session.start());
    await session.refresh();
    const first = createEngine(ME); // Has the connection, and shows the list only.
    stops.push(first.start());
    void first.connect();
    void first.refresh();
    const socket = await welcome(history, 1);
    const { engine } = openTab();
    await isCurrent(first, engine);
    await until(async () => {
      expect((await engine.store.sync_state.get('c1'))?.receipts?.people).toEqual({});
    });
    await quietly();
    const before = asked;
    // The members have changed in a way that no message tells.
    const summary = history.summary();
    summary.head.membership_version = 2;
    socket.say('conversation.updated', { conversation: summary });
    socket.say('message.new', { message: history.add() });
    await until(() => {
      expect(asked).toBe(before + 1);
    });
  });

  test('what the others say while the page is frozen counts once it goes on', async () => {
    const { tabs } = await start(1);
    const { engine } = get(tabs, 0);
    const other = new FakeChannel(`chat-core.tabs.${ME}`);
    document.dispatchEvent(new Event('freeze'));
    other.postMessage({ type: 'gone', id: 'c9' });
    await quietly();
    expect(engine.current().searches.get('c9')).toBeUndefined();
    document.dispatchEvent(new Event('resume'));
    await until(() => {
      expect(engine.current().searches.get('c9')).toBe('missing');
    });
  });

  test('a tab that has crashed is no longer asked for after two rounds', async () => {
    vi.useRealTimers();
    vi.useFakeTimers({
      toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'],
      shouldAdvanceTime: true,
    });
    const { tabs, socket } = await start(3);
    get(tabs, 0).engine.presence.watch('anh'); // The one with the connection does not forget itself.
    get(tabs, 1).engine.presence.watch('thu');
    get(tabs, 2).engine.presence.watch('huy');
    await until(() => {
      expect(asksOf(socket).at(-1)).toHaveLength(3);
    });
    get(tabs, 1).freeze(); // It says nothing any more, not even that it goes.
    get(tabs, 1).close();
    for (let second = 0; second < 61; second++) {
      await vi.advanceTimersByTimeAsync(1_000);
      if (second % 10 === 0) socket.say('pong');
    }
    expect([...(asksOf(socket).at(-1) ?? [])].sort()).toEqual(['anh', 'huy']);
  });

  test('the people on screen in all tabs are asked for, and all tabs learn about them', async () => {
    const { history, tabs, socket } = await start(3);
    const [a, b] = [get(tabs, 0).engine.presence, get(tabs, 1).engine.presence];
    a.watch('anh');
    b.watch('thu');
    b.watch('anh');
    await until(() => {
      expect([...(asksOf(socket).at(-1) ?? [])].sort()).toEqual(['anh', 'thu']);
    });
    socket.say('presence', { user_id: 'anh', status: 'online' });
    socket.say('presence', { user_id: 'thu', status: 'online' });
    await until(() => {
      expect([a.of('anh'), b.of('anh'), b.of('thu')].map((each) => each?.status)).toEqual([
        'online',
        'online',
        'online',
      ]);
    });
    expect(a.of('thu')).toBeUndefined(); // Not on screen there.
    // One that comes later does not have to wait for the next change.
    const late = get(tabs, 2).engine.presence;
    late.watch('thu');
    await until(() => {
      expect(late.of('thu')?.status).toBe('online');
    });

    get(tabs, 0).close();
    await until(() => {
      expect(b.of('thu')).toBeUndefined();
    });
    const next = await welcome(history, 2);
    await until(() => {
      expect([...(asksOf(next).at(-1) ?? [])].sort()).toEqual(['anh', 'thu']);
    });
    get(tabs, 1).close();
    get(tabs, 2).close();
  });
});

describe('who has the page in front of them (STORY-0505, BR-020)', () => {
  const statesOf = (socket: FakeSocket) =>
    (socket.sent as { type: string; data: { state: string } }[])
      .filter(({ type }) => type === 'activity')
      .map(({ data }) => data.state);
  function look(state: 'visible' | 'hidden') {
    vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(state);
    document.dispatchEvent(new Event('visibilitychange'));
  }
  const expectStates = (socket: FakeSocket, states: string[]) =>
    until(() => {
      expect(statesOf(socket)).toEqual(states);
    });
  /** Another tab, in the hands of the test. */
  function otherTab() {
    const channel = new FakeChannel(`chat-core.tabs.${ME}`);
    const heard: { type: string; tab?: string; isVisible?: boolean }[] = [];
    channel.addEventListener('message', (event) => {
      heard.push((event as MessageEvent<(typeof heard)[number]>).data);
    });
    const say = (isVisible: boolean) => {
      channel.postMessage({ type: 'visible', tab: 'other', isVisible });
    };
    return { channel, heard, say };
  }

  test('changes of the page, and the state again on a new connection', async () => {
    const { history, socket } = await start(1);
    await expectStates(socket, ['visible']);
    look('hidden');
    await expectStates(socket, ['visible', 'hidden']);
    look('visible');
    await expectStates(socket, ['visible', 'hidden', 'visible']);
    socket.onclose?.({ code: 1006 });
    await expectStates(await welcome(history, 2), ['visible']);
  });

  test('a frame that the gateway has dropped is sent again', async () => {
    const { socket } = await start(1);
    await expectStates(socket, ['visible']);
    look('hidden');
    await expectStates(socket, ['visible', 'hidden']);
    socket.say('error', { code: 'rate_limited', retryable: true, retry_after_ms: 1_000 });
    await expectStates(socket, ['visible', 'hidden', 'hidden']);
  });

  test('a page that was opened in the background says nothing until somebody looks at it', async () => {
    look('hidden');
    const { socket } = await start(1);
    await quietly();
    expect(statesOf(socket)).toEqual([]);
    look('visible');
    await expectStates(socket, ['visible']);
  });

  test('another tab is visible, then closes: the one in the background tells it', async () => {
    look('hidden');
    const { socket } = await start(1);
    const other = otherTab();
    other.say(true);
    await expectStates(socket, ['visible']);
    other.say(false);
    await expectStates(socket, ['visible', 'hidden']);
  });

  test('a visible tab without the connection tells whoever has it, also when it has just got it', async () => {
    const other = otherTab();
    let release: () => void = () => undefined;
    const held = new Promise<void>((resolve) => (release = resolve));
    void navigator.locks.request(`chat-core.connection.${ME}`, () => held);
    const history = createHistory(3, 3);
    serve(history.routes);
    stops.push(session.start());
    await session.refresh();
    const { close } = openTab();
    const said = () => other.heard.filter(({ type }) => type === 'visible');
    const connection = { id: 'one', hasPresence: true, epoch: history.epoch };
    other.channel.postMessage({ type: 'connection', connection });
    await until(() => {
      expect(said().at(-1)?.isVisible).toBe(true);
    });
    // Another tab has the connection now, before it has a new one.
    let before = said().length;
    other.channel.postMessage({ type: 'connection', connection: { ...connection, id: null } });
    await until(() => {
      expect(said().length).toBeGreaterThan(before);
    });
    before = said().length;
    other.channel.postMessage({ type: 'who' });
    await until(() => {
      expect(said().length).toBeGreaterThan(before);
    });
    look('hidden');
    await until(() => {
      expect(said().at(-1)?.isVisible).toBe(false);
    });
    close();
    release();
  });

  test('the tab with the connection closes: the next one says at once that it is visible', async () => {
    const { history, tabs, socket } = await start(2);
    await expectStates(socket, ['visible']);
    get(tabs, 0).close();
    await expectStates(await welcome(history, 2), ['visible']);
  });

  test('a visible tab that crashes counts for two rounds at most', async () => {
    vi.useRealTimers();
    vi.useFakeTimers({
      toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'],
      shouldAdvanceTime: true,
    });
    look('hidden');
    const { socket } = await start(1);
    otherTab().say(true);
    await expectStates(socket, ['visible']);
    for (let second = 0; second < 63; second++) {
      await vi.advanceTimersByTimeAsync(1_000);
      if (second % 10 === 0) socket.say('pong');
    }
    expect(statesOf(socket)).toEqual(['visible', 'hidden']);
  });

  test.each([
    ['Web Locks', withoutTurns],
    ['BroadcastChannel', () => vi.stubGlobal('BroadcastChannel', undefined)],
  ])('without %s each tab speaks for its own connection', async (_, take) => {
    take();
    const { socket } = await start(1);
    await expectStates(socket, ['visible']);
    look('hidden');
    await expectStates(socket, ['visible', 'hidden']);
  });
});

describe('a browser without the means to share', () => {
  test.each([
    ['Web Locks', withoutTurns],
    ['BroadcastChannel', () => vi.stubGlobal('BroadcastChannel', undefined)],
  ])('without %s every tab goes on by itself', async (_, take) => {
    take();
    const history = createHistory(3, 3);
    let isDown = true;
    history.routes['POST /v1/conversations/c1/messages'] = (_request, body) => {
      if (isDown) throw new TypeError('Failed to fetch');
      const { client_msg_id: id } = body as { client_msg_id: string };
      history.add(1, ME);
      return Response.json({ ...history.messages.at(-1), client_msg_id: id });
    };
    serve(history.routes);
    stops.push(session.start());
    await session.refresh();
    const first = openTab();
    const socket = await welcome(history, 1);
    await isCurrent(first.engine);
    const second = openTab();
    await until(() => {
      expect(sockets()).toHaveLength(2);
    });
    socket.onclose?.({ code: 4002 }); // A device has one connection.
    const newer = await welcome(history, 2);
    await isCurrent(second.engine);
    expect(first.engine.isCurrent()).toBe(false); // So it asks every 15 s.
    newer.say('message.new', { message: history.add() });
    await expectAll(first.engine, 4);
    await second.engine.send('c1', 'Mine');
    await quietly();
    isDown = false;
    dispatchEvent(new Event('online'));
    await expectAll(second.engine, 5);
    expect(await second.engine.store.pending_messages.count()).toBe(0);

    // The newer one is gone, and the user looks at the older one.
    second.close();
    document.dispatchEvent(new Event('visibilitychange'));
    await welcome(history, 3);
    await isCurrent(first.engine);
  });
});
