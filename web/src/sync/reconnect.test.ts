import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import type { Schema } from '../api/generated/contract';
import { session } from '../api/session';
import { ME, problem, serve, signedIn, TICKET } from '../test/server';
import { FakeSocket, withoutTurns } from '../test/tabs';
import { version } from '../../package.json';
import { createEngine, type Engine } from './engine';
import { deleteStores } from './store';

// STORY-0404: what the client does after an interruption (ADR-0009, realtime-protocol §9, flows F05 and F11).

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;
type Routes = Parameters<typeof serve>[0];

const HOUR = 3_600_000;
const START = Date.parse('2026-12-27T00:00:00Z');
const when = (milliseconds: number) => new Date(START + milliseconds).toISOString();

/** Any number of conversations as the server keeps them, with their own clock. */
function createServer() {
  const server = {
    now: 0,
    epoch: 1,
    isDown: false,
    all: new Map<string, { messages: Message[]; mods: number; left: number | null; at: number }>(),
    /** Path and query of every question. */
    asked: [] as string[],
    add(id: string, count = 1): Message {
      const it = server.all.get(id) ?? { messages: [], mods: 0, left: null, at: 0 };
      server.all.set(id, it);
      it.at = server.now;
      const seq = it.messages.length + 1;
      const message: Message = {
        id: `${id}-${String(seq)}-${String(server.epoch)}`,
        conversation_id: id,
        seq,
        mod_seq: 0,
        sender_id: 'friend',
        client_msg_id: null,
        type: 'text',
        status: 'completed',
        content: [{ type: 'text', text: `${id} ${String(seq)}` }],
        fallback: null,
        created_at: when(server.now),
      };
      it.messages.push(message);
      return count > 1 ? server.add(id, count - 1) : message;
    },
    edit(id: string, seq: number, text: string) {
      const it = server.all.get(id);
      const message = it?.messages[seq - 1];
      if (it === undefined || message === undefined) throw new Error('No such message');
      const edited = { ...message, mod_seq: ++it.mods, content: [{ type: 'text' as const, text }] };
      it.messages[seq - 1] = edited;
      return edited;
    },
    head(id: string) {
      const it = server.all.get(id);
      const last = it?.left ?? it?.messages.length ?? 0;
      return {
        last_seq: last,
        last_mod_seq: it?.left == null ? (it?.mods ?? 0) : 0,
        membership_version: 1,
      };
    },
    summary(id: string): Conversation {
      const it = server.all.get(id);
      const head = server.head(id);
      return {
        id,
        kind: 'group',
        title: id,
        status: 'active',
        head,
        last_activity_at: when(it?.at ?? 0),
        last_message: it?.messages[head.last_seq - 1] ?? null,
        me: {
          role: 'member',
          member_type: 'user',
          joined_at_seq: 0,
          left_at_seq: it?.left ?? null,
          last_read_seq: 0,
          last_delivered_seq: 0,
          unread_count: head.last_seq,
          request_state: 'none',
        },
      };
    },
    answer(request: Request): Response {
      const url = new URL(request.url);
      server.asked.push(url.pathname.replace('/v1/', '') + url.search);
      if (server.isDown) throw new TypeError('Failed to fetch');
      const query = url.searchParams;
      if (url.pathname === '/v1/sync/inbox') {
        const ids = [...server.all.keys()].sort(
          (a, b) =>
            (server.all.get(b)?.at ?? 0) - (server.all.get(a)?.at ?? 0) || b.localeCompare(a),
        );
        const from = Number(query.get('cursor') ?? 0);
        const next = from + 50 < ids.length ? String(from + 50) : null;
        return Response.json({
          items: ids.slice(from, from + 50).map((each) => server.summary(each)),
          next_cursor: next,
          server_time: when(server.now),
          data_epoch: server.epoch,
        });
      }
      const [, , , id = '', what] = url.pathname.split('/');
      const it = server.all.get(id);
      if (it === undefined) return problem(404, { code: 'not_found' });
      const visible = it.messages.slice(0, server.head(id).last_seq);
      if (what === 'changes') {
        const changed = visible
          .filter(({ mod_seq: mod }) => mod > Number(query.get('after_mod_seq')))
          .sort((a, b) => a.mod_seq - b.mod_seq);
        return Response.json({ items: changed.slice(0, 100), has_more: changed.length > 100 });
      }
      const after = query.get('after_seq');
      const items =
        after === null
          ? visible.filter(({ seq }) => seq < Number(query.get('before_seq'))).slice(-50)
          : visible.filter(({ seq }) => seq > Number(after)).slice(0, 100);
      return Response.json({
        items,
        has_more_before: (items[0]?.seq ?? 1) > 1,
        has_more_after: (items.at(-1)?.seq ?? visible.length) < visible.length,
        head: server.head(id),
      });
    },
  };
  return server;
}
type Server = ReturnType<typeof createServer>;

const routesOf = (server: Server) =>
  new Proxy<Routes>(
    {},
    {
      get: (_, route: string) => {
        if (route === 'POST /v1/auth/refresh') return () => signedIn();
        if (route === TICKET) {
          return () => {
            if (server.isDown) throw new TypeError('Failed to fetch');
            return Response.json({ ticket: 't', url: 'ws://host/rt/v1' }, { status: 201 });
          };
        }
        return route.startsWith('GET ') ? (request: Request) => server.answer(request) : undefined;
      },
    },
  );

const stops: (() => void)[] = [];
function openTab() {
  const engine = createEngine(ME);
  stops.push(engine.start());
  return engine;
}
async function signIn(server: Server) {
  serve(routesOf(server));
  stops.push(session.start());
  await session.refresh();
}
const until = (check: () => Promise<void> | void) => vi.waitFor(check, { timeout: 5_000 });
const sockets = () => FakeSocket.all;
async function welcome(number: number, epoch = 1) {
  await until(() => {
    expect(sockets().length).toBeGreaterThanOrEqual(number);
  });
  const socket = sockets()[number - 1];
  socket?.onopen?.();
  socket?.say('hello_ok', { heartbeat_interval_ms: 25_000, data_epoch: epoch });
  return socket;
}
async function textsOf({ store }: Engine, id: string) {
  const held = await store.sync_state.get(id);
  const rows = await store.messages
    .where('[conversation_id+seq]')
    .between([id, 0], [id, held?.last ?? 0], true, true)
    .toArray();
  return rows.map(({ content }) => (content as Schema<'TextBlock'>[])[0]?.text);
}
const texts = (id: string, from: number, to: number) =>
  Array.from({ length: to - from + 1 }, (_, index) => `${id} ${String(from + index)}`);
/** Online, with these conversations read once. */
async function online(server: Server, ids: string[]) {
  await signIn(server);
  const engine = openTab();
  await engine.connect();
  const socket = await welcome(1, server.epoch);
  await until(() => {
    expect(engine.isCurrent()).toBe(true);
  });
  for (const id of ids) {
    await engine.find(id); // As the address of a conversation below the list does it.
    await engine.readThread(id);
  }
  server.asked.length = 0;
  return { engine, socket };
}

beforeEach(() => {
  vi.stubGlobal('WebSocket', FakeSocket);
  FakeSocket.all = [];
  vi.spyOn(Math, 'random').mockReturnValue(0.01);
});
afterEach(async () => {
  for (const stop of stops.splice(0).reverse()) stop();
  vi.restoreAllMocks();
  await deleteStores();
});

describe('connecting again (§9)', () => {
  /** Ends the connection; how long it takes until the next attempt. */
  async function pauseAfter(code = 1006) {
    const before = sockets().length;
    sockets().at(-1)?.onclose?.({ code });
    for (let waited = 0; ; waited += 250) {
      if (sockets().length > before) return waited;
      await vi.advanceTimersByTimeAsync(250);
    }
  }

  test('waits a random time that doubles with every failure, up to 30 s', async () => {
    const server = createServer();
    await signIn(server);
    vi.mocked(Math.random).mockReturnValue(0.5);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    try {
      await openTab().connect();
      const pauses: number[] = [];
      for (let attempt = 1; attempt <= 8; attempt++) pauses.push(await pauseAfter());
      expect(pauses).toEqual([500, 1_000, 2_000, 4_000, 8_000, 15_000, 15_000, 15_000]);
    } finally {
      vi.useRealTimers();
    }
  });

  test('only a connection that lasts 60 s makes the pauses small again', async () => {
    const server = createServer();
    await signIn(server);
    vi.mocked(Math.random).mockReturnValue(1);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'] });
    try {
      await openTab().connect();
      const fail = async (lasting: number) => {
        const hello = { heartbeat_interval_ms: 3_600_000, data_epoch: 1 };
        sockets().at(-1)?.say('hello_ok', hello);
        await vi.advanceTimersByTimeAsync(lasting);
        return pauseAfter();
      };
      expect(await fail(1_000)).toBe(1_000);
      expect(await fail(59_000)).toBe(2_000);
      expect(await fail(60_000)).toBe(1_000);
    } finally {
      vi.useRealTimers();
    }
  });

  test('a ticket that is refused is replaced at once, but only once in a row (4001)', async () => {
    const server = createServer();
    await signIn(server);
    vi.mocked(Math.random).mockReturnValue(1);
    const engine = openTab();
    await engine.connect();
    sockets()[0]?.onclose?.({ code: 4001 });
    await vi.waitFor(() => {
      expect(sockets()).toHaveLength(2);
    });
    sockets()[1]?.onclose?.({ code: 4001 });
    await new Promise((resolve) => setTimeout(resolve, 300));
    expect(sockets()).toHaveLength(2);
  });

  test.each([4002, 4009])('after %s it does not come back', async (code) => {
    const { engine, socket } = await online(createServer(), []);
    socket?.onclose?.({ code });
    dispatchEvent(new Event('online'));
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(sockets()).toHaveLength(1);
    expect(engine.current().isOutdated).toBe(code === 4009);
    expect(engine.isCurrent()).toBe(false); // So it asks every 15 s.
  });

  test('a network that is back, or somebody who looks, does not wait for the pause', async () => {
    const { socket } = await online(createServer(), []);
    vi.mocked(Math.random).mockReturnValue(1);
    socket?.onclose?.({ code: 1006 });
    dispatchEvent(new Event('online'));
    await vi.waitFor(() => {
      expect(sockets()).toHaveLength(2);
    });
    sockets()[1]?.onclose?.({ code: 1006 });
    document.dispatchEvent(new Event('visibilitychange'));
    await vi.waitFor(() => {
      expect(sockets()).toHaveLength(3);
    });
  });

  test.each([
    ['after too many frames (4029)', 4029],
    ['after a ticket that was refused with 429', null],
  ])('nobody shortens the pause that the server asks for: %s', async (_, code) => {
    const server = createServer();
    await signIn(server);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    try {
      if (code === null) {
        let isFirst = true;
        const ticket = () => {
          if (!isFirst) return Response.json({ ticket: 't', url: 'ws://host/rt/v1' });
          isFirst = false;
          return problem(429, { code: 'rate_limited', retry_after_seconds: 30 });
        };
        serve({ 'POST /v1/auth/refresh': () => signedIn(), [TICKET]: ticket });
      }
      await openTab().connect();
      if (code !== null) sockets()[0]?.onclose?.({ code });
      const before = sockets().length;
      await vi.advanceTimersByTimeAsync(29_000);
      document.dispatchEvent(new Event('visibilitychange'));
      dispatchEvent(new Event('online'));
      await vi.advanceTimersByTimeAsync(500);
      expect(sockets()).toHaveLength(before);
      await vi.advanceTimersByTimeAsync(1_000);
      expect(sockets()).toHaveLength(before + 1);
    } finally {
      vi.useRealTimers();
    }
  });

  test('a handshake without an answer counts as a failure', async () => {
    const server = createServer();
    await signIn(server);
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    try {
      const engine = openTab();
      await engine.connect();
      await vi.advanceTimersByTimeAsync(12_500);
      expect(sockets()[0]?.isClosed).toBe(true);
      expect(sockets().length).toBeGreaterThan(1);
    } finally {
      vi.useRealTimers();
    }
  });

  test('nothing connects after leaving', async () => {
    const { socket } = await online(createServer(), []);
    socket?.onclose?.({ code: 1006 });
    for (const stop of stops.splice(0).reverse()) stop();
    dispatchEvent(new Event('online'));
    await new Promise((resolve) => setTimeout(resolve, 100));
    expect(sockets()).toHaveLength(1);
  });

  test('hello names the real version', async () => {
    const { socket } = await online(createServer(), []);
    expect(socket?.sent[0]).toMatchObject({ data: { client: { name: 'web', version } } });
    expect(version).not.toBe('0.0.0');
  });
});

describe('the full sync (ADR-0009)', () => {
  // A client that reads too slowly sees 4008 only when it reads again in time, otherwise 1006 (realtime-protocol §11).
  test.each([4008, 1006])(
    'a client that was too slow comes back and catches up (%i)',
    async (code) => {
      const server = createServer();
      server.add('a', 3);
      const { engine, socket } = await online(server, ['a']);
      server.add('a', 150); // More than one page.
      socket?.onclose?.({ code });
      await welcome(2);
      await until(async () => {
        expect(engine.isCurrent()).toBe(true);
        expect(await textsOf(engine, 'a')).toEqual(texts('a', 1, 153));
      });
    },
  );

  test('brings messages, edits and a removal from every conversation that is stored here', async () => {
    const server = createServer();
    for (const id of ['a', 'b', 'c', 'd']) server.add(id, 3);
    const { engine, socket } = await online(server, ['a', 'b', 'c']);
    engine.openThread('a');
    await until(() => {
      expect(engine.current().threads.get('a')?.openedAt).toBe(3);
    });
    server.asked.length = 0;

    server.now = HOUR;
    socket?.onclose?.({ code: 1006 });
    server.add('a', 2);
    server.add('b', 1);
    server.edit('b', 1, 'edited');
    server.add('c', 1);
    const removed = server.all.get('c');
    if (removed) removed.left = 4;
    server.add('c', 5); // Not for us.
    server.add('d', 1);
    await welcome(2);

    await until(async () => {
      expect(engine.isCurrent()).toBe(true);
      expect(await textsOf(engine, 'a')).toEqual(texts('a', 1, 5));
      expect(await textsOf(engine, 'b')).toEqual(['edited', 'b 2', 'b 3', 'b 4']);
      expect(await textsOf(engine, 'c')).toEqual(texts('c', 1, 4));
    });
    expect((await engine.store.conversations.get('c'))?.me.left_at_seq).toBe(4);
    expect((await engine.store.conversations.get('d'))?.head.last_seq).toBe(4);
    // Nobody has opened it here, so its messages wait until somebody does.
    expect(server.asked.filter((path) => path.includes('/d/'))).toEqual([]);
    // The open one first.
    const firstOf = (id: string) =>
      server.asked.findIndex((path) => path.includes(`/${id}/messages`));
    expect(firstOf('a')).toBeLessThan(firstOf('b'));
  });

  test('goes down the list only as far as something may have changed', async () => {
    const server = createServer();
    for (let number = 0; number < 300; number++) {
      server.now = number * 60_000;
      server.add(`c${String(number).padStart(3, '0')}`);
    }
    server.now = 300 * 60_000;
    const { engine, socket } = await online(server, ['c010']);

    // 120 conversations get a message, so what c010 has missed is on the third page. The
    // fourth one is the first without anything new; there are six.
    server.now += HOUR;
    socket?.onclose?.({ code: 1006 });
    server.add('c010');
    for (let number = 20; number < 140; number++) {
      server.now += 1_000;
      server.add(`c${String(number).padStart(3, '0')}`);
    }
    await welcome(2);
    await until(async () => {
      expect(await textsOf(engine, 'c010')).toEqual(texts('c010', 1, 2));
      expect(engine.isCurrent()).toBe(true);
    });
    expect(server.asked.filter((path) => path.startsWith('sync/inbox'))).toHaveLength(4);
    // They are known now, but not part of the list on screen.
    expect(engine.current().next).toBe('50');

    // An hour later nothing is within the margin of 5 minutes any more.
    server.now += HOUR;
    await engine.refresh();
    server.asked.length = 0;
    await engine.refresh();
    expect(server.asked).toEqual(['sync/inbox']);
  });

  test('finds a message whose transaction was still open during the last sync (ADR-0009 §1)', async () => {
    const MINUTE = 60_000;
    const server = createServer();
    server.add('late');
    // One full page of conversations, all active after the late message.
    for (let number = 0; number < 50; number++) {
      server.now = HOUR - 3 * MINUTE + number * 1_000;
      server.add(`c${String(number)}`);
    }
    server.now = HOUR;
    const { engine } = await online(server, ['late']);

    // Committed only now, but its time is from before the last sync, and nothing on the first page has changed.
    server.now = HOUR - 4 * MINUTE;
    server.add('late');
    server.now = HOUR + 1_000;
    await engine.refresh();
    await until(async () => {
      expect(await textsOf(engine, 'late')).toEqual(texts('late', 1, 2));
    });
  });

  test('of more than 1,000 missing messages only the newest are read, and older ones on demand', async () => {
    const server = createServer();
    server.add('a', 3);
    const { engine, socket } = await online(server, ['a']);
    socket?.onclose?.({ code: 1006 });
    server.now = HOUR;
    server.add('a', 1_001);
    await welcome(2);
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual(texts('a', 955, 1_004));
    });
    expect((await engine.store.sync_state.get('a'))?.hasOlder).toBe(true);
    await engine.loadOlder('a', 955);
    expect(await textsOf(engine, 'a')).toEqual(texts('a', 905, 1_004));
  });

  test('1,000 missing messages are all read', async () => {
    const server = createServer();
    server.add('a', 3);
    const { engine, socket } = await online(server, ['a']);
    socket?.onclose?.({ code: 1006 });
    server.now = HOUR;
    server.add('a', 1_000);
    await welcome(2);
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual(texts('a', 1, 1_003));
    });
  });

  test('an interruption in the middle goes on where it was, and events in between are not lost', async () => {
    const server = createServer();
    server.add('a', 3);
    server.add('b', 3);
    const { engine, socket } = await online(server, ['a', 'b']);
    socket?.onclose?.({ code: 1006 });
    server.now = HOUR;
    server.add('a', 250);
    server.add('b', 250);
    for (let seq = 1; seq <= 150; seq++) server.edit('b', seq, `edited ${String(seq)}`);

    // After every few questions the connection is gone again.
    const original = server.answer.bind(server);
    let left = 3;
    server.answer = (request) => {
      if (left-- <= 0) throw new TypeError('Failed to fetch');
      return original(request);
    };
    let number = 2;
    for (; number < 40; number++) {
      const again = await welcome(number);
      const news = server.add('a');
      again?.say('message.new', { message: news });
      await new Promise((resolve) => setTimeout(resolve, 30));
      if (engine.isCurrent()) break;
      left = 3;
      again?.onclose?.({ code: 1006 });
    }
    left = Infinity;
    await engine.refresh();
    await until(async () => {
      expect(await engine.store.behind()).toEqual([]);
    });
    const last = server.all.get('a')?.messages.length ?? 0;
    expect(last).toBeGreaterThan(253);
    expect(await textsOf(engine, 'a')).toEqual(texts('a', 1, last));
    const ofB = await textsOf(engine, 'b');
    expect(ofB).toHaveLength(253);
    expect(ofB.slice(0, 150)).toEqual(
      Array.from({ length: 150 }, (_, index) => `edited ${String(index + 1)}`),
    );
    expect((await engine.store.sync_state.get('b'))?.lastModSeq).toBe(150);
  });

  test('a change whose predecessor is missing is completed', async () => {
    const server = createServer();
    server.add('a', 3);
    const { engine, socket } = await online(server, ['a']);
    engine.openThread('a');
    server.edit('a', 1, 'one');
    const second = server.edit('a', 2, 'two');
    socket?.say('message.updated', { conversation_id: 'a', seq: 2, mod_seq: 2, message: second });
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual(['one', 'two', 'a 3']);
    });
    await new Promise((resolve) => setTimeout(resolve, 400));
    // The next one follows directly, so nobody has to ask.
    server.asked.length = 0;
    const third = server.edit('a', 3, 'three');
    socket?.say('message.updated', { conversation_id: 'a', seq: 3, mod_seq: 3, message: third });
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual(['one', 'two', 'three']);
    });
    await new Promise((resolve) => setTimeout(resolve, 400));
    expect(server.asked).toEqual([]);
  });

  test('two tabs catch up at the same time without a double or a missing message', async () => {
    const server = createServer();
    server.add('a', 3);
    const { engine } = await online(server, ['a']);
    const second = openTab();
    second.openThread('a');
    engine.openThread('a');
    server.now = HOUR;
    server.add('a', 240);
    server.edit('a', 2, 'edited');
    await Promise.all([engine.refresh(), second.refresh()]);
    await until(async () => {
      expect(await textsOf(engine, 'a')).toHaveLength(243);
    });
    const expected = texts('a', 1, 243).with(1, 'edited');
    expect(await textsOf(engine, 'a')).toEqual(expected);
    expect(await second.store.messages.count()).toBe(243);
  });

  test('an answer that arrives after signing out is not stored', async () => {
    const server = createServer();
    server.add('a', 3);
    const { engine, socket } = await online(server, ['a']);
    let release: () => void = () => undefined;
    const gate = new Promise<void>((resolve) => (release = resolve));
    server.now = HOUR;
    server.add('a', 5);
    serve({
      ...{ 'POST /v1/auth/logout': () => new Response(null, { status: 204 }) },
      [TICKET]: () => Response.json({ ticket: 't', url: 'ws://host/rt/v1' }, { status: 201 }),
      'GET /v1/sync/inbox': async (request) => {
        await gate;
        return server.answer(request);
      },
      'GET /v1/conversations/a/messages': async (request) => {
        await gate;
        return server.answer(request);
      },
    });
    engine.openThread('a');
    socket?.onclose?.({ code: 1006 });
    await welcome(2);
    await session.signOut();
    release();
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(await textsOf(engine, 'a')).toEqual(texts('a', 1, 3));
    expect(engine.isActive()).toBe(false);
  });
});

describe('a sync that does not go smoothly', () => {
  const quietly = () => new Promise((resolve) => setTimeout(resolve, 400));

  test('a change to a message that is not here yet fills the gap', async () => {
    const server = createServer();
    server.add('a', 4);
    const { engine, socket } = await online(server, ['a']);
    engine.openThread('a');
    await quietly();
    server.add('a', 2); // Their events are lost.
    const message = server.edit('a', 6, 'edited');
    socket?.say('message.updated', { conversation_id: 'a', seq: 6, mod_seq: 1, message });
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual([...texts('a', 1, 5), 'edited']);
    });
  });

  test('after a change that was skipped the client asks for the changes', async () => {
    const server = createServer();
    server.add('a', 4);
    const { engine, socket } = await online(server, ['a']);
    engine.openThread('a');
    await quietly();
    server.asked.length = 0;
    server.edit('a', 2, 'lost'); // Its event never arrives, and no message is missing.
    const message = server.edit('a', 3, 'edited');
    socket?.say('message.updated', { conversation_id: 'a', seq: 3, mod_seq: 2, message });
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual(['a 1', 'lost', 'edited', 'a 4']);
    });
    expect(server.asked.filter((path) => path.includes('/changes'))).toEqual([
      'conversations/a/changes?after_mod_seq=0&limit=100',
    ]);
  });

  test('a conversation that always fails does not hold up the others', async () => {
    const server = createServer();
    for (const id of ['a', 'b', 'c']) server.add(id, 2);
    const { engine, socket } = await online(server, ['a', 'b', 'c']);
    socket?.onclose?.({ code: 1006 });
    server.now = HOUR;
    for (const id of ['a', 'b', 'c']) server.add(id);
    const original = server.answer.bind(server);
    server.answer = (request) =>
      request.url.includes('/a/') ? problem(500, { code: 'internal_error' }) : original(request);
    await welcome(2);
    await until(async () => {
      expect(await textsOf(engine, 'b')).toEqual(texts('b', 1, 3));
      expect(await textsOf(engine, 'c')).toEqual(texts('c', 1, 3));
    });
    expect(engine.isCurrent()).toBe(false); // So it is asked for again.
  });

  test('somebody who comes back does not wait for the conversations in the background', async () => {
    const server = createServer();
    const ids = Array.from({ length: 10 }, (_, index) => `b${String(index)}`);
    for (const id of ['a', ...ids]) server.add(id, 2);
    const { engine } = await online(server, ['a', ...ids]);
    engine.openThread('a');
    await quietly();
    server.now = HOUR;
    for (const id of ids) server.add(id);
    // The first of them takes its time.
    let release: () => void = () => undefined;
    const gate = new Promise<void>((resolve) => (release = resolve));
    const routes = routesOf(server);
    serve(
      new Proxy(routes, {
        get: (all, route: string) =>
          /conversations\/b\d\/messages/.test(route)
            ? async (request: Request) => {
                await gate;
                return server.answer(request);
              }
            : all[route],
      }),
    );
    await engine.refresh(); // Does not wait for them.
    server.add('a');
    await engine.refresh();
    expect(await textsOf(engine, 'a')).toEqual(texts('a', 1, 3));
    expect(engine.isCurrent()).toBe(false);
    release();
    await until(async () => {
      for (const id of ids) expect(await textsOf(engine, id)).toEqual(texts(id, 1, 3));
      expect(engine.isCurrent()).toBe(true);
    });
  });

  test('when the newest page does not arrive, the old messages stay', async () => {
    const server = createServer();
    server.add('a', 3);
    const { engine } = await online(server, ['a']);
    server.now = HOUR;
    server.add('a', 1_500);
    const original = server.answer.bind(server);
    server.answer = (request) =>
      request.url.includes('before_seq') ? problem(503, { code: 'x' }) : original(request);
    await engine.refresh();
    await quietly();
    expect(await textsOf(engine, 'a')).toEqual(texts('a', 1, 3));
    server.answer = original;
    await engine.refresh();
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual(texts('a', 1_454, 1_503));
    });
  });

  test('the limit counts for somebody who was removed as well', async () => {
    const server = createServer();
    server.add('a', 3);
    const { engine } = await online(server, ['a']);
    server.now = HOUR;
    server.add('a', 1_500);
    const it = server.all.get('a');
    if (it) it.left = 1_503;
    // The api names no head to former members.
    const original = server.answer.bind(server);
    const answer = async (request: Request) => {
      const body = (await original(request).json()) as object;
      return Response.json({ ...body, head: undefined });
    };
    serve(
      new Proxy(routesOf(server), {
        get: (all, route: string) => (route.endsWith('/a/messages') ? answer : all[route]),
      }),
    );
    await engine.refresh();
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual(texts('a', 1_454, 1_503));
    });
  });

  test('what an earlier version has stored is caught up, wherever it is in the list', async () => {
    const server = createServer();
    server.add('old', 3);
    for (let number = 0; number < 120; number++) {
      server.now = (number + 1) * 60_000;
      server.add(`c${String(number)}`);
    }
    const { engine } = await online(server, ['old']);
    // It did not know when it has synced.
    await engine.store.inbox.update('inbox', { syncedAt: undefined });
    server.now = 60 * 60_000 + 1; // In the middle of the list.
    server.add('old', 2);
    server.now = 10 * HOUR;
    await engine.refresh();
    await until(async () => {
      expect(await textsOf(engine, 'old')).toEqual(texts('old', 1, 5));
    });
  });

  test('changes of the old data do not count for the restored ones', async () => {
    const server = createServer();
    server.add('a', 5);
    for (let change = 0; change < 50; change++) server.edit('a', 1, 'x');
    const { engine } = await online(server, ['a']);
    engine.openThread('a');
    await quietly();
    server.epoch = 2;
    const it = server.all.get('a');
    if (it) it.mods = 3;
    // Both questions are on their way at once, and the messages answer last.
    serve(
      new Proxy(routesOf(server), {
        get: (all, route: string) =>
          route.endsWith('/a/messages')
            ? async (request: Request) => {
                await new Promise((resolve) => setTimeout(resolve, 100));
                return server.answer(request);
              }
            : all[route],
      }),
    );
    await engine.refresh();
    await until(async () => {
      expect((await engine.store.sync_state.get('a'))?.lastModSeq).toBe(3);
    });
    await quietly();
    expect((await engine.store.sync_state.get('a'))?.lastModSeq).toBe(3);
  });
});

describe('several things at once', () => {
  const quietly = () => new Promise((resolve) => setTimeout(resolve, 400));
  /** The answers of these routes wait until release(). */
  function hold(server: Server, route: RegExp) {
    let release: () => void = () => undefined;
    const gate = new Promise<void>((resolve) => (release = resolve));
    serve(
      new Proxy<Routes>(routesOf(server), {
        get: (all, name: string) =>
          route.test(name)
            ? async (request: Request) => {
                const answer = server.answer(request); // As it was when the question came.
                await gate;
                return answer;
              }
            : all[name],
      }),
    );
    return () => {
      release();
    };
  }

  test('a recall while an older page is loading is not undone by that page', async () => {
    const server = createServer();
    server.add('a', 80);
    const { engine, socket } = await online(server, ['a']);
    engine.openThread('a');
    await quietly();
    const release = hold(server, /a\/messages$/);
    const older = engine.loadOlder('a', 31);
    await new Promise((resolve) => setTimeout(resolve, 20));
    const message = server.edit('a', 20, 'recalled');
    socket?.say('message.updated', { conversation_id: 'a', seq: 20, mod_seq: 1, message });
    await quietly();
    release();
    await older;
    await until(async () => {
      expect((await textsOf(engine, 'a'))[19]).toBe('recalled');
    });
    expect(engine.current().threads.get('a')?.older).toBe('idle');
  });

  test('both tabs show the restored messages, whichever has noticed the restore first', async () => {
    const server = createServer();
    server.add('a', 5);
    const { engine } = await online(server, ['a']);
    const second = openTab();
    await second.refresh();
    for (const tab of [engine, second]) tab.openThread('a');
    await quietly();
    server.epoch = 2;
    const it = server.all.get('a');
    if (it) it.messages.length = 3;
    await engine.store.adoptEpoch(2); // As the first tab does it, before it reads.
    // The messages answer before the list.
    const release = hold(server, /inbox$/);
    const refreshing = second.refresh();
    await quietly();
    release();
    await refreshing;
    await until(async () => {
      expect(await textsOf(second, 'a')).toEqual(texts('a', 1, 3));
    });
  });

  test('somebody who was removed learns of the last recalls before that', async () => {
    const server = createServer();
    server.add('a', 5);
    server.add('b', 1);
    const { engine, socket } = await online(server, ['a']);
    socket?.onclose?.({ code: 1006 });
    server.now = HOUR;
    server.edit('a', 2, 'recalled');
    server.add('a');
    const it = server.all.get('a');
    if (it) it.left = 6;
    await welcome(2);
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual(texts('a', 1, 6).with(1, 'recalled'));
      expect(engine.isCurrent()).toBe(true);
    });
    // Once is enough while nobody looks at it.
    server.asked.length = 0;
    await engine.refresh();
    await quietly();
    expect(server.asked.filter((path) => path.includes('changes'))).toEqual([]);
  });

  test('the connection comes back also while nobody looks at the tab that has it', async () => {
    const { engine, socket } = await online(createServer(), []);
    vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
    socket?.onclose?.({ code: 1001 });
    await welcome(2);
    await until(() => {
      expect(engine.isCurrent()).toBe(true);
    });
  });

  test('without Web Locks a tab that nobody looks at does not take the connection back', async () => {
    withoutTurns();
    const { socket } = await online(createServer(), []);
    const look = vi.spyOn(document, 'visibilityState', 'get').mockReturnValue('hidden');
    socket?.onclose?.({ code: 1006 });
    await quietly();
    expect(sockets()).toHaveLength(1);
    look.mockReturnValue('visible');
    document.dispatchEvent(new Event('visibilitychange'));
    await vi.waitFor(() => {
      expect(sockets()).toHaveLength(2);
    });
  });

  test('a changed message that is newer than what was read brings what is before it', async () => {
    const server = createServer();
    server.add('a', 3);
    const { engine } = await online(server, ['a']);
    server.edit('a', 1, 'edited');
    const release = hold(server, /a\/messages$/);
    const reading = engine.readThread('a');
    await new Promise((resolve) => setTimeout(resolve, 20));
    server.add('a', 2);
    server.edit('a', 5, 'new and edited');
    release();
    await reading;
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual(['edited', ...texts('a', 2, 4), 'new and edited']);
    });
    // The list was asked for again, because message 4 may have changed the members.
    expect(server.asked).toContain('sync/inbox');
  });

  test('a conversation far down the list that is gone is deleted, and nobody asks for ever', async () => {
    const server = createServer();
    server.add('gone', 3);
    for (let number = 0; number < 120; number++) {
      server.now = (number + 1) * 60_000;
      server.add(`c${String(number)}`);
    }
    const { engine } = await online(server, ['gone']);
    server.now = 10 * HOUR;
    // The list has said that there is more, but it was not read before everybody had left (BR-007).
    const known = await engine.store.conversations.get('gone');
    if (known) known.head.last_seq = 5;
    if (known) await engine.store.conversations.put(known);
    server.all.delete('gone');
    await engine.refresh();
    await until(async () => {
      expect(await engine.store.conversations.get('gone')).toBeUndefined();
      expect(
        await engine.store.messages
          .where('[conversation_id+seq]')
          .between(['gone', 0], ['gone', 99])
          .count(),
      ).toBe(0);
      expect(engine.isCurrent()).toBe(true);
    });
  });

  test('a conversation that never answers in time does not stop the others', async () => {
    const server = createServer();
    for (const id of ['a', 'b', 'c']) server.add(id, 2);
    const { engine } = await online(server, ['a', 'b', 'c']);
    server.now = HOUR;
    for (const id of ['a', 'b', 'c']) server.add(id);
    const original = server.answer.bind(server);
    server.answer = (request) => {
      if (request.url.includes('/a/')) throw new DOMException('Too late', 'TimeoutError');
      return original(request);
    };
    await engine.refresh();
    await until(async () => {
      expect(await textsOf(engine, 'b')).toEqual(texts('b', 1, 3));
      expect(await textsOf(engine, 'c')).toEqual(texts('c', 1, 3));
    });
  });
});

describe('a server that was restored from a backup (data_epoch, RB-07)', () => {
  async function restored() {
    const server = createServer();
    server.add('a', 5);
    server.add('b', 5);
    const { engine, socket } = await online(server, ['a', 'b']);
    engine.openThread('a');
    // What waits for the network stays.
    await engine.store.pending_messages.add({
      client_msg_id: 'k1',
      conversation_id: 'a',
      text: 'Mine',
      written_at: when(0),
      attempts: 0,
      problem: null,
      mayBeStored: false,
      isRefused: true,
    });
    // The last two messages of each are gone, and another one has their place.
    server.epoch = 2;
    for (const it of server.all.values()) it.messages.length = 3;
    server.add('a').content = [{ type: 'text', text: 'after the backup' }];
    return { server, engine, socket };
  }
  const check = async (engine: Engine) => {
    await until(async () => {
      expect(await textsOf(engine, 'a')).toEqual([...texts('a', 1, 3), 'after the backup']);
    });
    expect((await engine.store.conversations.get('b'))?.head.last_seq).toBe(3);
    expect(await engine.store.sync_state.get('b')).toBeUndefined();
    expect(await engine.store.messages.count()).toBe(4);
    expect(await engine.store.pending_messages.count()).toBe(1);
  };

  test('is noticed when the connection is back', async () => {
    const { engine, socket } = await restored();
    socket?.onclose?.({ code: 1012 });
    await welcome(2, 2);
    await check(engine);
  });

  test('is noticed without a WebSocket as well', async () => {
    const { engine } = await restored();
    await engine.refresh();
    await check(engine);
    // Another tab has nothing left to delete.
    const second = openTab();
    await second.refresh();
    await check(second);
  });
});
