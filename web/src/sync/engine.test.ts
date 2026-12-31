import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { Dexie } from 'dexie';
import type { Schema } from '../api/generated/contract';
import { session } from '../api/session';
import { FakeSocket } from '../test/tabs';
import { ME, problem, serve, signedIn, TICKET } from '../test/server';
import { createEngine, type Engine } from './engine';
import { deleteStores, LocalStore } from './store';

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;
type Routes = Parameters<typeof serve>[0];

const FRIEND = 'friend';
const OTHER = '0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e99';
const at = (seq: number) => `2026-12-26T00:00:00.${String(seq).padStart(6, '0')}Z`;

/** One conversation as the server keeps it, with what the api says about it. */
function createServer(id = 'c1') {
  const stored: Message[] = [];
  const mine = { joined_at_seq: 0, left_at_seq: null as number | null };
  const server = {
    id,
    stored,
    mine,
    isGone: false,
    isListed: true,
    add(text: string, sender = FRIEND, key: string | null = null): Message {
      const seq = (stored.at(-1)?.seq ?? mine.joined_at_seq) + 1;
      const message = {
        id: `${id}-${String(seq)}`,
        conversation_id: id,
        seq,
        mod_seq: 0,
        sender_id: sender,
        client_msg_id: key,
        type: 'text',
        status: 'completed',
        content: [{ type: 'text', text }],
        fallback: null,
        created_at: at(seq),
      } satisfies Message;
      stored.push(message);
      return message;
    },
    summary(): Conversation {
      const last = stored.at(-1) ?? null;
      const read = stored.findLast(({ sender_id: sender }) => sender === ME)?.seq ?? 0;
      const seq = last?.seq ?? mine.joined_at_seq;
      return {
        id,
        kind: 'group',
        title: 'Group',
        status: 'active',
        head: { last_seq: seq, last_mod_seq: 0, membership_version: 1 },
        last_activity_at: at(seq),
        member_count: 2,
        last_message: last,
        me: {
          role: 'member',
          member_type: 'user',
          ...mine,
          last_read_seq: read,
          last_delivered_seq: read,
          unread_count: seq - Math.max(read, mine.joined_at_seq),
          request_state: 'none',
        },
      };
    },
    routes: {} as Routes,
    SEND: `POST /v1/conversations/${id}/messages`,
    READ: `GET /v1/conversations/${id}/messages`,
  };
  server.routes = {
    'GET /v1/sync/inbox': () =>
      Response.json({ items: server.isGone || !server.isListed ? [] : [server.summary()] }),
    [server.READ]: ({ url }) => {
      if (server.isGone) return problem(404, { code: 'not_found' });
      const query = new URL(url).searchParams;
      const after = query.get('after_seq');
      const items =
        after === null
          ? stored.filter(({ seq }) => seq < Number(query.get('before_seq'))).slice(-50)
          : stored.filter(({ seq }) => seq > Number(after)).slice(0, 100);
      return Response.json({
        items,
        has_more_before: items.length > 0 && items[0] !== stored[0],
        has_more_after: items.length > 0 && items.at(-1) !== stored.at(-1),
        head: server.summary().head,
      });
    },
    [server.SEND]: (_, body) => {
      const { client_msg_id: key, content } = body as Schema<'MessageDraft'>;
      const known = stored.find(({ client_msg_id: other }) => other === key);
      const [block] = content as Schema<'TextBlock'>[];
      return Response.json(known ?? server.add(block?.text ?? '', ME, key), { status: 201 });
    },
  };
  return server;
}

const stops: (() => void)[] = [];
/** A tab of the browser: all of them share the local store and the locks. */
function openTab() {
  const engine = createEngine(ME);
  const stop = engine.start();
  stops.push(stop);
  return { engine, close: stop };
}

const REFRESH = 'POST /v1/auth/refresh';
async function signIn(routes: Routes) {
  serve({ [REFRESH]: () => signedIn() });
  stops.push(session.start());
  await session.refresh();
  return serve({ [REFRESH]: () => signedIn(), ...routes });
}

const textsOf = async ({ store }: Engine, id = 'c1') => {
  const last = (await store.sync_state.get(id))?.last ?? 0;
  const rows = await store.messages
    .where('[conversation_id+seq]')
    .between([id, 0], [id, last], true, true)
    .toArray();
  return rows.map(({ content }) => (content as Schema<'TextBlock'>[])[0]?.text);
};
const until = (check: () => Promise<void> | void) => vi.waitFor(check, { timeout: 3_000 });
const waitForTexts = (engine: Engine, texts: string[]) =>
  until(async () => {
    expect(await textsOf(engine)).toEqual(texts);
  });
const quietly = () => new Promise((resolve) => setTimeout(resolve, 60));

beforeEach(() => {
  vi.stubGlobal('WebSocket', FakeSocket);
  FakeSocket.all = [];
  vi.spyOn(Math, 'random').mockReturnValue(0.01); // Short pauses between attempts.
});
afterEach(async () => {
  for (const stop of stops.splice(0)) stop();
  vi.restoreAllMocks();
  await deleteStores();
});

describe('the send queue (FR-050)', () => {
  test('what is written before a reload is sent after it, once and in its order', async () => {
    const server = createServer();
    let isOffline = true;
    const sent = await signIn({
      ...server.routes,
      [server.SEND]: async (request, body) => {
        const answer = await server.routes[server.SEND]?.(request, body);
        // The first message is stored although its answer is lost.
        if (isOffline || answer === undefined) throw new TypeError('Failed to fetch');
        return answer;
      },
    });
    const first = openTab();
    await first.engine.loadInbox();
    await first.engine.send('c1', 'One');
    await first.engine.send('c1', 'Two');
    await until(() => {
      expect(server.stored).toHaveLength(1);
    });
    first.close();
    expect(await new LocalStore(ME).pending_messages.count()).toBe(2);

    isOffline = false;
    const second = openTab();
    second.engine.openThread('c1');
    await waitForTexts(second.engine, ['One', 'Two']);
    expect(server.stored).toHaveLength(2);
    expect(await second.engine.store.pending_messages.count()).toBe(0);
    const keys = sent
      .filter(({ route }) => route === server.SEND)
      .map(({ body }) => (body as Schema<'MessageDraft'>).client_msg_id);
    expect(new Set(keys).size).toBe(2);
  });

  test('two tabs send each message once, and both have all of them', async () => {
    const server = createServer();
    const sent = await signIn(server.routes);
    const tabs = [openTab(), openTab()];
    for (const { engine } of tabs) {
      await engine.loadInbox();
      engine.openThread('c1');
    }
    const texts = Array.from({ length: 10 }, (_, index) => `Number ${String(index)}`);
    await Promise.all(
      texts.map((text, index) => (tabs[index % 2] ?? openTab()).engine.send('c1', text)),
    );
    for (const { engine } of tabs) {
      await until(async () => {
        expect((await textsOf(engine)).sort()).toEqual(texts);
      });
    }
    expect(sent.filter(({ route }) => route === server.SEND)).toHaveLength(10);
  });

  test('a message that was refused does not hold up the next one, and waits for the user', async () => {
    const server = createServer();
    await signIn({
      ...server.routes,
      [server.SEND]: (request, body) =>
        JSON.stringify(body).includes('Bad')
          ? problem(400, { code: 'content.invalid' })
          : (server.routes[server.SEND]?.(request, body) ?? Response.error()),
    });
    const { engine } = openTab();
    await engine.loadInbox();
    engine.openThread('c1');
    await engine.send('c1', 'Bad');
    await engine.send('c1', 'Good');
    await waitForTexts(engine, ['Good']);
    const [refused] = await engine.store.pending_messages.toArray();
    expect(refused).toMatchObject({ text: 'Bad', isRefused: true });
    await engine.discard(refused?.client_msg_id ?? '');
    expect(await engine.store.pending_messages.count()).toBe(0);
  });

  test('while no api runs the proxy answers 404: the message is sent when there is one again', async () => {
    const server = createServer();
    let isRunning = false;
    const sent = await signIn({
      ...server.routes,
      [server.SEND]: (request, body) =>
        isRunning
          ? (server.routes[server.SEND]?.(request, body) ?? Response.error())
          : new Response('404 page not found\n', {
              status: 404,
              headers: { 'Content-Type': 'text/plain; charset=utf-8' },
            }),
    });
    const { engine } = openTab();
    await engine.loadInbox();
    engine.openThread('c1');
    await engine.send('c1', 'Hi');
    await until(() => {
      expect(sent.filter(({ route }) => route === server.SEND).length).toBeGreaterThan(1);
    });
    isRunning = true;
    await waitForTexts(engine, ['Hi']);
    expect(await engine.store.pending_messages.count()).toBe(0);
  });

  test('one that may be stored already cannot be deleted', async () => {
    const server = createServer();
    vi.mocked(Math.random).mockReturnValue(1);
    await signIn({ ...server.routes, [server.SEND]: () => problem(503, { code: 'unavailable' }) });
    const { engine } = openTab();
    await engine.send('c1', 'Maybe');
    await until(async () => {
      const [pending] = await engine.store.pending_messages.toArray();
      expect(pending?.problem?.code).toBe('unavailable');
      await engine.discard(pending?.client_msg_id ?? '');
    });
    expect(await engine.store.pending_messages.count()).toBe(1);
  });

  test('one that may be stored cannot be deleted after a later answer either', async () => {
    const server = createServer();
    let answer = (): Response => {
      throw new TypeError('Failed to fetch');
    };
    await signIn({ ...server.routes, [server.SEND]: () => answer() });
    const { engine } = openTab();
    await engine.send('c1', 'Maybe');
    const pendingOf = async () => (await engine.store.pending_messages.toArray())[0];
    await until(async () => {
      expect((await pendingOf())?.mayBeStored).toBe(true);
    });
    answer = () => problem(429, { code: 'rate_limited', retry_after_seconds: 60 });
    await until(async () => {
      expect((await pendingOf())?.problem?.code).toBe('rate_limited');
    });
    await engine.discard((await pendingOf())?.client_msg_id ?? '');
    expect(await engine.store.pending_messages.count()).toBe(1);
  });

  test('a message is never there twice when the first page brings it before its answer', async () => {
    const server = createServer();
    vi.mocked(Math.random).mockReturnValue(1);
    await signIn({
      ...server.routes,
      [server.SEND]: async (request, body) => {
        await server.routes[server.SEND]?.(request, body);
        throw new TypeError('Failed to fetch');
      },
    });
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', 'Once');
    await until(() => {
      expect(server.stored).toHaveLength(1);
    });
    engine.openThread('c1');
    await waitForTexts(engine, ['Once']);
    expect(await engine.store.pending_messages.count()).toBe(0);
  });

  test('when the browser cannot store the answer, the message is sent again and not lost', async () => {
    const server = createServer();
    vi.mocked(Math.random).mockReturnValue(0.01);
    await signIn(server.routes);
    const { engine } = openTab();
    await engine.loadInbox();
    engine.openThread('c1');
    await engine.readThread('c1');
    const full = vi
      .spyOn(engine.store, 'putMessages')
      .mockRejectedValueOnce(new DOMException('Full', 'QuotaExceededError'));
    await engine.send('c1', 'Once');
    await waitForTexts(engine, ['Once']);
    expect(full.mock.calls.length).toBeGreaterThanOrEqual(2);
    expect(server.stored).toHaveLength(1);
  });

  test('"Try again" also ends the pause of another tab that is sending', async () => {
    const server = createServer();
    let isBusy = true;
    await signIn({
      ...server.routes,
      [server.SEND]: (request, body) =>
        isBusy
          ? problem(429, { code: 'rate_limited', retry_after_seconds: 60 })
          : (server.routes[server.SEND]?.(request, body) ?? Response.error()),
    });
    const [sending, other] = [openTab(), openTab()];
    await sending.engine.loadInbox();
    await sending.engine.send('c1', 'Now');
    await until(async () => {
      const [pending] = await other.engine.store.pending_messages.toArray();
      expect(pending?.problem?.code).toBe('rate_limited');
    });
    isBusy = false;
    const [pending] = await other.engine.store.pending_messages.toArray();
    await other.engine.retry(pending?.client_msg_id ?? '');
    await until(() => {
      expect(server.stored).toHaveLength(1);
    });
  });

  test('nothing is sent earlier than the server allows, except when the user asks', async () => {
    const server = createServer();
    const sent = await signIn({
      ...server.routes,
      [server.SEND]: () => problem(429, { code: 'rate_limited', retry_after_seconds: 60 }),
    });
    const attempts = () => sent.filter(({ route }) => route === server.SEND).length;
    const { engine } = openTab();
    await engine.send('c1', 'Slowly');
    await until(() => {
      expect(attempts()).toBe(1);
    });
    await quietly();
    dispatchEvent(new Event('online'));
    await quietly();
    expect(attempts()).toBe(1);
    const [pending] = await engine.store.pending_messages.toArray();
    await engine.retry(pending?.client_msg_id ?? '');
    await until(() => {
      expect(attempts()).toBe(2);
    });
  });
});

describe('events (realtime-protocol §7)', () => {
  const TICKETS: Routes = {
    [TICKET]: () =>
      Response.json({ ticket: 't/1', url: 'ws://host/rt/v1', expires_at: at(0) }, { status: 201 }),
  };
  async function connected(server: ReturnType<typeof createServer>, routes: Routes = {}) {
    const sent = await signIn({ ...server.routes, ...TICKETS, ...routes });
    const { engine } = openTab();
    await engine.loadInbox();
    engine.openThread('c1');
    await engine.connect();
    const [socket] = FakeSocket.all;
    if (socket === undefined) throw new Error('No WebSocket was opened');
    socket.onopen?.();
    socket.say('hello_ok', { heartbeat_interval_ms: 25_000 });
    await until(async () => {
      expect(await engine.store.sync_state.get('c1')).toBeDefined();
    });
    await engine.refresh();
    return { engine, socket, sent };
  }

  test('the connection begins with the ticket, the protocol and hello', async () => {
    const { engine, socket } = await connected(createServer());
    expect(socket.url).toBe('ws://host/rt/v1?ticket=t%2F1');
    expect(socket.protocol).toBe('chatcore.v1');
    expect(socket.sent).toMatchObject([
      {
        v: 1,
        type: 'hello',
        data: { client: { name: 'web' }, capabilities: ['receipts.v1', 'presence.v1'] },
      },
      { v: 1, type: 'activity', data: { state: 'visible' } },
    ]);
    expect(engine.isLive()).toBe(true);
  });

  test('twice and in the wrong order: every message is there once, in the order of seq', async () => {
    const server = createServer();
    server.add('1');
    const { engine, socket } = await connected(server);
    const [two, three, four] = [server.add('2'), server.add('3'), server.add('4')];
    for (const message of [four, two, two, three, four]) socket.say('message.new', { message });
    await waitForTexts(engine, ['1', '2', '3', '4']);
    expect(await engine.store.conversations.get('c1')).toEqual(server.summary());
  });

  test('a lost event leaves a gap, which is read after a moment', async () => {
    const server = createServer();
    server.add('1');
    const { engine, socket, sent } = await connected(server);
    server.add('Lost');
    const before = sent.length;
    socket.say('message.new', { message: server.add('3') });
    await until(async () => {
      expect(await engine.store.messages.get(['c1', 3])).toBeDefined();
    });
    expect(await textsOf(engine)).toEqual(['1']);
    await waitForTexts(engine, ['1', 'Lost', '3']);
    // The list as well: the lost message may have changed the members.
    expect(
      sent
        .slice(before)
        .map(({ query }) => query)
        .sort(),
    ).toEqual(['', '?after_seq=1&limit=100']);
  });

  test('a message that overtakes a change of the members does not hide it', async () => {
    const server = createServer();
    server.add('1');
    const { engine, socket } = await connected(server);
    const { created_at: when } = server.add('Dave comes');
    const added = server.stored.at(-1);
    if (added === undefined) throw new Error('No message');
    added.type = 'system.member_added';
    added.content = [{ type: 'system', event: 'member_added', target_ids: ['dave'] }] as never;
    const after = { ...server.add('3'), created_at: when };
    const summary = server.summary();
    server.summary = () => ({
      ...summary,
      member_count: 3,
      head: { ...summary.head, membership_version: 2 },
    });
    socket.say('message.new', { message: after });
    await until(async () => {
      expect((await engine.store.conversations.get('c1'))?.head.last_seq).toBe(3);
    });
    socket.say('message.new', { message: added });
    await until(async () => {
      expect((await engine.store.conversations.get('c1'))?.member_count).toBe(3);
    });
  });

  test('a load that fails is asked for again, although the connection is there', async () => {
    const server = createServer();
    let works = true;
    const { engine } = await connected(server, {
      'GET /v1/sync/inbox': (request) =>
        works
          ? (server.routes['GET /v1/sync/inbox']?.(request, undefined) ?? Response.error())
          : problem(503, { code: 'unavailable' }),
    });
    await until(() => {
      expect(engine.isCurrent()).toBe(true);
    });
    works = false;
    await engine.loadInbox();
    expect(engine.isLive()).toBe(true);
    expect(engine.isCurrent()).toBe(false);
  });

  test('an answer from before the end of the access does not bring the conversation back (BR-007)', async () => {
    const server = createServer();
    server.add('Secret');
    let slow: Promise<void> | null = null;
    const { engine, socket } = await connected(server, {
      'GET /v1/sync/inbox': async () => {
        const answer = Response.json({ items: [server.summary()] });
        await slow;
        return answer;
      },
    });
    let release: () => void = () => undefined;
    slow = new Promise((resolve) => (release = resolve));
    const load = engine.loadInbox();
    await quietly();
    socket.say('membership.changed', { conversation_id: 'c1', change: 'removed' });
    await until(async () => {
      expect(await engine.store.conversations.count()).toBe(0);
    });
    release();
    await load;
    await quietly();
    expect(await engine.store.conversations.count()).toBe(0);
    expect(await engine.store.messages.count()).toBe(0);
  });

  test('a message of an unknown conversation brings the conversation', async () => {
    const server = createServer();
    server.isListed = false;
    await signIn({ ...server.routes, ...TICKETS });
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.connect();
    server.isListed = true;
    FakeSocket.all[0]?.say('message.new', { message: server.add('Hi') });
    await until(async () => {
      expect(await engine.store.conversations.get('c1')).toEqual(server.summary());
    });
  });

  test('a new membership: the messages of the old one are gone, the new ones are read (BR-008)', async () => {
    const server = createServer();
    server.add('Before');
    const { engine, socket } = await connected(server);
    await waitForTexts(engine, ['Before']);
    server.stored.length = 0;
    server.mine.joined_at_seq = 7;
    server.add('After');
    socket.say('membership.changed', {
      conversation_id: 'c1',
      change: 'added',
      conversation: server.summary(),
    });
    await waitForTexts(engine, ['After']);
    expect(await engine.store.messages.count()).toBe(1);
  });

  test('without a conversation in it: nobody has access any more, nothing stays (BR-007)', async () => {
    const server = createServer();
    server.add('Secret');
    const { engine, socket } = await connected(server);
    await engine.store.pending_messages.add({
      client_msg_id: 'refused',
      conversation_id: 'c1',
      text: 'Not sent',
      written_at: at(1),
      attempts: 1,
      problem: { code: 'content.invalid' },
      mayBeStored: false,
      isRefused: true,
    });
    server.isGone = true;
    socket.say('membership.changed', { conversation_id: 'c1', change: 'removed' });
    await until(async () => {
      expect(await engine.store.conversations.count()).toBe(0);
    });
    expect(await engine.store.messages.count()).toBe(0);
    expect(await engine.store.sync_state.count()).toBe(0);
    expect(await engine.store.pending_messages.count()).toBe(0);
  });

  test('frames that are unknown or broken are ignored', async () => {
    const server = createServer();
    const { engine, socket } = await connected(server);
    socket.onmessage?.({ data: 'no json' });
    socket.say('something.new', { message: 1 });
    socket.say('message.new', {});
    socket.say('message.new', { message: server.add('Still works') });
    await waitForTexts(engine, ['Still works']);
  });

  test('resync_required reads everything again', async () => {
    const server = createServer();
    const { engine, socket } = await connected(server);
    server.add('Missed');
    socket.say('resync_required', { scope: 'all', reason: 'x' });
    await waitForTexts(engine, ['Missed']);
  });

  test('replaced by another tab: this one does not connect again (4002)', async () => {
    const { engine, socket } = await connected(createServer());
    socket.onclose?.({ code: 4002 });
    expect(engine.isLive()).toBe(false);
    await engine.connect();
    expect(FakeSocket.all).toHaveLength(1);
  });

  test('after any other end the next attempt gets a new ticket', async () => {
    const { engine, socket } = await connected(createServer());
    socket.onclose?.({ code: 1006 });
    await engine.connect();
    expect(FakeSocket.all).toHaveLength(2);
  });

  test('a session that has ended is asked for at the server (4003)', async () => {
    const { socket } = await connected(createServer());
    serve({ [REFRESH]: () => problem(401, { code: 'auth.session_ended' }) });
    socket.onclose?.({ code: 4003 });
    await until(() => {
      expect(session.current().status).toBe('signedOut');
    });
  });

  test.each([undefined, 'often', 0, -1, 1, 1e12])(
    'a heartbeat of %s ms is not used, but the usual one',
    async (interval) => {
      await signIn({ ...createServer().routes, ...TICKETS });
      const { engine } = openTab();
      await engine.connect();
      const [socket] = FakeSocket.all;
      const pings = () => socket?.sent.filter(({ type }) => type === 'ping').length;
      vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
      try {
        socket?.say('hello_ok', { heartbeat_interval_ms: interval });
        vi.advanceTimersByTime(24_999);
        expect(pings()).toBe(0);
        vi.advanceTimersByTime(1);
        expect(pings()).toBe(1);
      } finally {
        vi.useRealTimers();
      }
    },
  );

  test('the next ping is one interval after the answer, or a tab in the background would be too slow', async () => {
    await signIn({ ...createServer().routes, ...TICKETS });
    const { engine } = openTab();
    await engine.connect();
    const [socket] = FakeSocket.all;
    const pings = () => socket?.sent.filter(({ type }) => type === 'ping').length;
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    try {
      socket?.say('hello_ok', { heartbeat_interval_ms: 25_000 });
      vi.advanceTimersByTime(35_000);
      expect(pings()).toBe(1);
      socket?.say('pong'); // The browser starts no chain of timers from here (STORY-0405).
      vi.advanceTimersByTime(24_999);
      expect(pings()).toBe(1);
      vi.advanceTimersByTime(1);
      expect(pings()).toBe(2);
    } finally {
      vi.useRealTimers();
    }
  });

  test('a connection without answers to two pings is dead', async () => {
    const server = createServer();
    await signIn({ ...server.routes, ...TICKETS });
    const { engine } = openTab();
    await engine.connect();
    const [socket] = FakeSocket.all;
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    try {
      socket?.say('hello_ok', { heartbeat_interval_ms: 25_000 });
      vi.advanceTimersByTime(25_000);
      socket?.say('pong');
      vi.advanceTimersByTime(50_000);
      expect(engine.isLive()).toBe(true);
      vi.advanceTimersByTime(25_000);
      expect(engine.isLive()).toBe(false);
      expect(socket?.isClosed).toBe(true);
    } finally {
      vi.useRealTimers();
    }
  });
});

describe('the list of conversations', () => {
  test('one that nobody can read any more is deleted, one that is only not listed stays', async () => {
    const [gone, hidden] = [createServer('c1'), createServer('c2')];
    gone.add('Secret');
    hidden.add('Archived');
    const listed = [gone, hidden];
    const sent = await signIn({
      ...gone.routes,
      ...hidden.routes,
      'GET /v1/sync/inbox': () => Response.json({ items: listed.map((each) => each.summary()) }),
    });
    const { engine } = openTab();
    await engine.loadInbox();
    listed.length = 0;
    gone.isGone = true;
    await engine.loadInbox();
    expect((await engine.store.conversations.toArray()).map(({ id }) => id)).toEqual(['c2']);
    expect(engine.current().unlisted).toEqual(new Map([['c2', 1]]));

    // Known by now, so nobody asks again.
    const before = sent.length;
    await engine.loadInbox();
    expect(sent).toHaveLength(before + 1);
  });

  test('a 404 for the messages alone deletes nothing: a feature may be off', async () => {
    const server = createServer();
    server.add('Hi');
    let isOff = false;
    await signIn({
      ...server.routes,
      [server.READ]: (request) =>
        isOff
          ? problem(404, { code: 'not_found' })
          : (server.routes[server.READ]?.(request, undefined) ?? Response.error()),
    });
    const { engine } = openTab();
    await engine.loadInbox();
    engine.openThread('c1');
    await waitForTexts(engine, ['Hi']);
    isOff = true;
    await engine.readThread('c1');
    await engine.loadInbox();
    expect(engine.current().threads.get('c1')?.problem?.code).toBe('not_found');
    expect(await textsOf(engine)).toEqual(['Hi']);
  });
});

describe('what stays in this browser (FR-004)', () => {
  test('nothing starts after leaving, not even what was just read from the store', async () => {
    const server = createServer();
    server.add('Hi');
    const sent = await signIn(server.routes);
    const { engine, close } = openTab();
    await engine.loadInbox();
    engine.openThread('c1');
    await waitForTexts(engine, ['Hi']);
    await quietly();
    const before = sent.length;
    const writing = engine.send('c1', 'Too late');
    const work = [writing, engine.loadInbox(), engine.readThread('c1'), engine.loadOlder('c1', 1)];
    close();
    await Promise.allSettled(work);
    await quietly();
    expect(sent).toHaveLength(before);
  });

  const names = async () =>
    (await Dexie.getDatabaseNames()).filter((name) => name.startsWith('chat-core.data.'));

  test('deleting the data closes the store of every tab, and none of them writes it again', async () => {
    const server = createServer();
    server.add('Secret');
    await signIn(server.routes);
    const tabs = [openTab(), openTab()];
    for (const { engine } of tabs) await engine.loadInbox();
    expect(await names()).toEqual([`chat-core.data.${ME}`]);

    await deleteStores();
    for (const { engine } of tabs) {
      await engine.loadInbox();
      await expect(engine.send('c1', 'Late')).rejects.toThrow();
    }
    expect(await names()).toEqual([]);
  });

  test('another account starts without the data of the first one', async () => {
    const left = new LocalStore(OTHER);
    await left.putConversations([createServer().summary()]);
    left.close();
    await signIn(createServer().routes);
    const { engine } = openTab();
    await engine.loadInbox();
    await until(async () => {
      expect(await names()).toEqual([`chat-core.data.${ME}`]);
    });
  });
});
