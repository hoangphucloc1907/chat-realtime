import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import type { Schema } from '../api/generated/contract';
import { session } from '../api/session';
import { ME, noContent, problem, serve, signedIn, TICKET } from '../test/server';
import { FakeSocket } from '../test/tabs';
import { createEngine, type Engine } from './engine';
import { deleteStores } from './store';

// STORY-0502: what this user and the others have received and read (FR-060, FR-071, realtime-protocol §5, §7).

type Message = Schema<'Message'>;
type Conversation = Schema<'ConversationSummary'>;
type Routes = Parameters<typeof serve>[0];

const RECEIPTS = 'receipts.v1';
const NOBODY: Schema<'ConversationReceipts'> = { items: [] };

/** Conversations as the server keeps them. Pointers move only when a test says so, or with a report over REST. */
function createServer(ids = ['c1']) {
  const all = new Map(
    ids.map((id) => [
      id,
      {
        last: 0,
        read: 0,
        delivered: 0,
        version: 1,
        members: 3,
        receipts: NOBODY,
      },
    ]),
  );
  const of = (id: string) => {
    const it = all.get(id);
    if (it === undefined) throw new Error(`No conversation ${id}`);
    return it;
  };
  const message = (id: string, seq: number, sender = 'anh'): Message => ({
    id: `${id}-${String(seq)}`,
    conversation_id: id,
    seq,
    mod_seq: 0,
    sender_id: sender,
    client_msg_id: null,
    type: 'text',
    status: 'completed',
    content: [{ type: 'text', text: String(seq) }],
    fallback: null,
    created_at: '2026-12-29T00:00:00Z',
  });
  const head = (id: string) => ({
    last_seq: of(id).last,
    last_mod_seq: 0,
    membership_version: of(id).version,
  });
  const state = { epoch: 1 };
  const summary = (id: string): Conversation => {
    const { last, read, delivered, members } = of(id);
    return {
      id,
      kind: 'group',
      title: id,
      status: 'active',
      head: head(id),
      last_activity_at: '2026-12-29T00:00:00Z',
      member_count: members,
      last_message: last === 0 ? null : message(id, last),
      me: {
        role: 'member',
        member_type: 'user',
        joined_at_seq: 0,
        last_read_seq: read,
        last_delivered_seq: delivered,
        unread_count: last - read,
        request_state: 'none',
      },
    };
  };
  const routes: Routes = {
    'POST /v1/auth/refresh': () => signedIn(),
    [TICKET]: () => Response.json({ ticket: 't', url: 'ws://host/rt/v1' }, { status: 201 }),
    'GET /v1/sync/inbox': () => Response.json({ items: ids.map(summary), data_epoch: state.epoch }),
  };
  for (const id of ids) {
    const path = `/v1/conversations/${id}`;
    routes[`GET ${path}/messages`] = ({ url }) => {
      const after = Number(new URL(url).searchParams.get('after_seq') ?? 0);
      const items = Array.from({ length: of(id).last - after }, (_, index) =>
        message(id, after + index + 1),
      );
      return Response.json({
        items,
        has_more_before: false,
        has_more_after: false,
        head: head(id),
      });
    };
    routes[`GET ${path}/receipts`] = () => Response.json(of(id).receipts);
    routes[`POST ${path}/read`] = (_, body) => {
      const { delivered_seq: delivered = 0, read_seq: read = 0 } = body as {
        delivered_seq?: number;
        read_seq?: number;
      };
      const it = of(id);
      it.read = Math.max(it.read, read);
      it.delivered = Math.max(it.delivered, delivered);
      return new Response(null, { status: 202 });
    };
  }
  return { of, routes, message, state };
}

const stops: (() => void)[] = [];
beforeEach(() => {
  vi.stubGlobal('WebSocket', FakeSocket);
  FakeSocket.all = [];
});
afterEach(async () => {
  for (const stop of stops.splice(0)) stop();
  vi.useRealTimers();
  vi.restoreAllMocks();
  await deleteStores();
});

const until = (check: () => Promise<void> | void) => vi.waitFor(check, { timeout: 3_000 });
/** Longer than the pause between two reports. */
const later = (milliseconds = 1_100) => new Promise((resolve) => setTimeout(resolve, milliseconds));

async function signIn(routes: Routes) {
  serve(routes);
  stops.push(session.start());
  await session.refresh();
  return serve(routes);
}
async function openTab(threads = ['c1']) {
  const engine = createEngine(ME);
  const close = engine.start();
  stops.push(close);
  await engine.loadInbox();
  for (const id of threads) {
    engine.openThread(id);
    await engine.readThread(id);
  }
  return { engine, close };
}
async function connect(engine: Engine, capabilities: string[] = [RECEIPTS]) {
  await engine.connect();
  const socket = FakeSocket.all.at(-1);
  if (socket === undefined) throw new Error('No WebSocket was opened');
  socket.say('hello_ok', { capabilities });
  await until(() => {
    expect(engine.isCurrent()).toBe(true);
  });
  return socket;
}
/** The reports in the order in which they were sent, such as "read c1 5". */
const reportsOf = (socket: FakeSocket) =>
  (socket.sent as { type: string; data: Record<string, unknown> }[]).flatMap(({ type, data }) => {
    if (type === 'mark_read') return [`read ${String(data.conversation_id)} ${String(data.seq)}`];
    if (type !== 'ack_delivered') return [];
    const items = data.items as { conversation_id: string; seq: number }[];
    return [
      `arrived ${items.map(({ conversation_id: id, seq }) => `${id} ${String(seq)}`).join()}`,
    ];
  });
const meOf = async ({ store }: Engine, id = 'c1') => (await store.conversations.get(id))?.me;
const receiptsOf = async ({ store }: Engine, id = 'c1') =>
  (await store.sync_state.get(id))?.receipts;
const state = (id: string, delivered: number, read: number) => ({
  user_id: id,
  last_delivered_seq: delivered,
  last_read_seq: read,
});
function look(visibility: 'visible' | 'hidden') {
  vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(visibility);
  document.dispatchEvent(new Event('visibilitychange'));
}

describe('reporting (ADR-0010)', () => {
  test('at once, then at most once per second, and always the last one', async () => {
    const server = createServer();
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    for (let seq = 1; seq <= 5; seq++) {
      socket.say('message.new', { message: server.message('c1', seq) });
      await until(async () => {
        expect((await engine.store.conversations.get('c1'))?.head.last_seq).toBe(seq);
      });
      await engine.markRead('c1', seq);
    }
    const first = reportsOf(socket);
    expect(first).toHaveLength(1);
    await later();
    expect(reportsOf(socket)).toEqual([...first, 'read c1 5']);
    await later();
    expect(reportsOf(socket)).toHaveLength(2);
  });

  test('a message counts as read only while its conversation is open and the page visible', async () => {
    const server = createServer(['c1', 'c2']);
    server.of('c1').last = 3;
    server.of('c2').last = 3;
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    look('hidden');
    await engine.markRead('c1', 3);
    look('visible');
    await engine.refresh();
    await engine.markRead('c2', 3);
    expect(await meOf(engine)).toMatchObject({ last_read_seq: 0, unread_count: 3 });
    expect(await meOf(engine, 'c2')).toMatchObject({ last_read_seq: 0 });
    // Both have arrived on this device all the same; the first was reported before there was a WebSocket.
    await later();
    expect(server.of('c1')).toMatchObject({ delivered: 3, read: 0 });
    expect(reportsOf(socket).join(' ')).toMatch(/c2 3/);
    expect(reportsOf(socket).join(' ')).not.toContain('read');

    await engine.markRead('c1', 2);
    expect(await meOf(engine)).toMatchObject({ last_read_seq: 2, unread_count: 1 });
    await later();
    expect(reportsOf(socket).at(-1)).toBe('read c1 2');
  });

  test('without a WebSocket over REST', async () => {
    const server = createServer();
    server.of('c1').last = 4;
    const sent = await signIn(server.routes);
    const { engine } = await openTab();
    await engine.markRead('c1', 4);
    await until(() => {
      expect(server.of('c1')).toMatchObject({ read: 4, delivered: 4 });
    });
    await later();
    const count = sent.filter(({ route }) => route.endsWith('/read')).length;
    await engine.refresh();
    await later();
    expect(sent.filter(({ route }) => route.endsWith('/read'))).toHaveLength(count);
  });

  test('a request that is refused is not repeated for ever; one that failed comes with the next sync', async () => {
    const server = createServer();
    server.of('c1').last = 4;
    let answer = problem(503, { code: 'receipts.unavailable' });
    const sent = await signIn({
      ...server.routes,
      'POST /v1/conversations/c1/read': () => answer.clone(),
    });
    const { engine } = await openTab();
    const reports = () => sent.filter(({ route }) => route.endsWith('/read')).length;
    await later();
    const failed = reports();
    expect(failed).toBeGreaterThan(0);
    await later(); // Not by itself.
    expect(reports()).toBe(failed);
    answer = problem(404, { code: 'not_found' });
    await engine.refresh();
    await until(() => {
      expect(reports()).toBe(failed + 1);
    });
    await later();
    await engine.refresh();
    await later();
    expect(reports()).toBe(failed + 1);
  });

  test('a report that was lost is sent again after a reconnection', async () => {
    const server = createServer();
    server.of('c1').last = 2;
    server.of('c1').delivered = 2;
    await signIn(server.routes);
    const { engine } = await openTab();
    const first = await connect(engine);
    await engine.markRead('c1', 2);
    expect(reportsOf(first)).toEqual(['read c1 2']);
    first.onclose?.({ code: 1006 });
    // The server still says 0, and what was read here stays read.
    const second = await connect(engine);
    await until(() => {
      expect(reportsOf(second)).toEqual(['read c1 2']);
    });
    expect(await meOf(engine)).toMatchObject({ last_read_seq: 2, unread_count: 0 });
    server.of('c1').read = 2;
    second.onclose?.({ code: 1006 });
    const third = await connect(engine);
    await later();
    expect(reportsOf(third)).toEqual([]);
  });

  test('what was read right before a reload is reported after it', async () => {
    const server = createServer();
    server.of('c1').last = 2;
    const routes = { ...server.routes, 'POST /v1/conversations/c1/read': () => problem(503, {}) };
    await signIn(routes);
    const before = await openTab();
    await before.engine.markRead('c1', 2);
    before.close();
    serve(server.routes);
    const { engine } = await openTab([]);
    await until(() => {
      expect(server.of('c1').read).toBe(2);
    });
    expect((await meOf(engine))?.unread_count).toBe(0);
  });

  test('the last report does not wait when the page is closed', async () => {
    const server = createServer();
    server.of('c1').last = 2;
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    await engine.markRead('c1', 1);
    await engine.markRead('c1', 2);
    dispatchEvent(new Event('pagehide'));
    expect(reportsOf(socket).at(-1)).toBe('read c1 2');
  });

  test('many conversations share a frame, at most 50 in one, and none is left out', async () => {
    const ids = Array.from({ length: 120 }, (_, index) => `c${String(index + 1)}`);
    const server = createServer(ids);
    for (const id of ids) server.of(id).last = 1;
    await signIn({ ...server.routes, 'POST /v1/conversations/c1/read': () => problem(503, {}) });
    const { engine } = await openTab([]);
    const socket = await connect(engine);
    await vi.waitFor(
      () => {
        const items = (socket.sent as { type: string; data: { items?: object[] } }[])
          .filter(({ type }) => type === 'ack_delivered')
          .map(({ data }) => data.items ?? []);
        expect(Math.max(...items.map(({ length }) => length))).toBeLessThanOrEqual(50);
        expect(items.flat().length).toBeGreaterThanOrEqual(118);
      },
      { timeout: 5_000 },
    );
  });

  test('while the server does not offer it, nothing is sent and reading still works here', async () => {
    const server = createServer();
    server.of('c1').last = 2;
    const sent = await signIn({
      ...server.routes,
      'POST /v1/conversations/c1/read': () => problem(404, { code: 'not_found' }),
      'GET /v1/conversations/c1/receipts': () => problem(404, { code: 'not_found' }),
    });
    const { engine } = await openTab();
    const socket = await connect(engine, []);
    const before = sent.filter(({ route }) => route.endsWith('/read')).length;
    await engine.markRead('c1', 2);
    await later();
    expect(reportsOf(socket)).toEqual([]);
    expect(sent.filter(({ route }) => route.endsWith('/read'))).toHaveLength(before);
    expect((await meOf(engine))?.unread_count).toBe(0);
  });
});

test('after the server was restored the same numbers are reported again (RB-07)', async () => {
  const server = createServer();
  server.of('c1').last = 10;
  await signIn(server.routes);
  const { engine } = await openTab();
  const first = await connect(engine);
  await engine.markRead('c1', 10);
  await until(() => {
    expect(reportsOf(first)).toContain('read c1 10');
  });
  first.onclose?.({ code: 1006 });
  server.state.epoch = 2;
  Object.assign(server.of('c1'), { last: 5, read: 5, delivered: 5 });
  const second = await connect(engine);
  await until(async () => {
    expect((await engine.store.sync_state.get('c1'))?.last).toBe(5);
  });
  second.say('message.new', { message: server.message('c1', 6) });
  await until(async () => {
    expect((await engine.store.sync_state.get('c1'))?.last).toBe(6);
  });
  await engine.markRead('c1', 6);
  await later();
  expect(reportsOf(second).at(-1)).toBe('read c1 6');
});

test('away and back while the list is being loaded: what is on screen counts as read', async () => {
  const server = createServer();
  server.of('c1').last = 1;
  const readInbox = server.routes['GET /v1/sync/inbox'];
  if (readInbox === undefined) throw new Error('No route');
  let running: Promise<void> | undefined;
  server.routes['GET /v1/sync/inbox'] = async (...request) => {
    await running;
    return readInbox(...request);
  };
  await signIn(server.routes);
  const { engine } = await openTab();
  await connect(engine);
  let finish: () => void = () => undefined;
  running = new Promise((resolve) => {
    finish = resolve;
  });
  const load = engine.loadInbox();
  await later(50); // It has begun.
  look('hidden');
  look('visible');
  running = undefined;
  finish();
  await load;
  await engine.markRead('c1', 1);
  await until(async () => {
    expect((await meOf(engine))?.last_read_seq).toBe(1);
  });
});

test('without a WebSocket nothing waits either when the page is closed', async () => {
  const server = createServer(['c1', 'c2']);
  server.of('c1').last = 2;
  server.of('c2').last = 2;
  const bodies: string[] = [];
  let isKept = true;
  const never = (id: string) => (request: Request, body: unknown) => {
    bodies.push(`${id} ${JSON.stringify(body)}`);
    isKept &&= request.keepalive;
    return new Promise<Response>(() => undefined);
  };
  await signIn({
    ...server.routes,
    'POST /v1/conversations/c1/read': never('c1'),
    'POST /v1/conversations/c2/read': never('c2'),
  });
  const { engine } = await openTab(['c1', 'c2']);
  await engine.markRead('c1', 2);
  await engine.markRead('c2', 2);
  dispatchEvent(new Event('pagehide'));
  await until(() => {
    expect(bodies).toContain('c1 {"delivered_seq":2,"read_seq":2}');
    expect(bodies).toContain('c2 {"delivered_seq":2,"read_seq":2}');
  });
  expect(isKept).toBe(true);
});

describe('what was new when the user came back (design.md §3)', () => {
  const lineOf = (engine: Engine) => engine.current().threads.get('c1')?.unread ?? null;

  test('is still known when the first sync fails', async () => {
    const server = createServer();
    Object.assign(server.of('c1'), { last: 2, read: 2, delivered: 2 });
    await signIn(server.routes);
    const { engine } = await openTab();
    await engine.markRead('c1', 2);
    await engine.refresh();
    look('hidden');
    look('visible');
    const down = () => problem(503, { code: 'unavailable' });
    serve({ 'GET /v1/sync/inbox': down, 'GET /v1/conversations/c1/messages': down });
    await engine.refresh();
    await engine.markRead('c1', 2);
    server.of('c1').last = 5;
    serve(server.routes);
    await engine.refresh();
    await engine.markRead('c1', 5);
    expect(lineOf(engine)).toEqual({ after: 2, until: 5 });
  });

  test('is not what another device has read meanwhile', async () => {
    const server = createServer();
    Object.assign(server.of('c1'), { last: 2, read: 2, delivered: 2 });
    await signIn(server.routes);
    const { engine } = await openTab();
    await engine.markRead('c1', 2);
    await engine.refresh();
    look('hidden');
    look('visible');
    Object.assign(server.of('c1'), { last: 5, read: 5, delivered: 5 });
    let answer: () => void = () => undefined;
    const inbox = server.routes['GET /v1/sync/inbox'];
    serve({
      ...server.routes,
      'GET /v1/sync/inbox': async (request, body) => {
        await new Promise<void>((resolve) => (answer = resolve));
        return inbox?.(request, body) ?? problem(503, {});
      },
    });
    const synced = engine.refresh();
    await until(async () => {
      expect((await engine.store.sync_state.get('c1'))?.last).toBe(5);
    });
    await engine.markRead('c1', 5); // The messages are on screen before the list has answered.
    answer();
    await synced;
    await later(100);
    expect(lineOf(engine)).toBeNull();
    expect((await meOf(engine))?.unread_count).toBe(0);
  });
});

describe('where somebody begins (STORY-0507)', () => {
  const threadOf = (engine: Engine) => engine.current().threads.get('c1');
  const placeOf = (engine: Engine) => {
    const { start, isSettled } = threadOf(engine)?.visit ?? {};
    return { start, isSettled };
  };
  const settled = (engine: Engine, start: number | null) =>
    until(() => {
      expect(placeOf(engine)).toEqual({ start, isSettled: true });
    });
  /** Somebody has read two messages, closed the page, and more have come. */
  async function comeAgain(more: { last: number; read?: number }, routes: Routes = {}) {
    const server = createServer();
    Object.assign(server.of('c1'), { last: 2, read: 2, delivered: 2 });
    await signIn(server.routes);
    const before = await openTab();
    await until(() => {
      expect(placeOf(before.engine).isSettled).toBe(true);
    });
    before.close();
    Object.assign(server.of('c1'), more);
    serve({ ...server.routes, ...routes });
    return server;
  }

  test('after what they had read, when the messages there are stored', async () => {
    await comeAgain({ last: 9 });
    const { engine } = await openTab();
    await settled(engine, 2);
    expect(threadOf(engine)?.unread).toEqual({ after: 2, until: 9 });
  });

  test('at the end when nothing is new, or when it was read on another device', async () => {
    await comeAgain({ last: 9, read: 9 });
    const { engine } = await openTab();
    await settled(engine, null);
    expect(threadOf(engine)?.unread).toBeNull();
  });

  test('another device has read what this one still takes for new', async () => {
    const server = await comeAgain({ last: 9 });
    const first = await openTab();
    await settled(first.engine, 2);
    first.close();
    server.of('c1').read = 9;
    const engine = createEngine(ME);
    stops.push(engine.start());
    engine.openThread('c1');
    await until(() => {
      expect(placeOf(engine)).toEqual({ start: 2, isSettled: false });
    });
    // On screen until the list has answered.
    await engine.markRead('c1', 5);
    await settled(engine, null);
    expect(threadOf(engine)?.unread).toBeNull();
  });

  test('after what another device has read, also when more was on screen before that was known', async () => {
    const server = await comeAgain({ last: 9 });
    const first = await openTab();
    await settled(first.engine, 2);
    first.close();
    server.of('c1').read = 4;
    const engine = createEngine(ME);
    stops.push(engine.start());
    engine.openThread('c1');
    await until(() => {
      expect(placeOf(engine).start).toBe(2);
    });
    await engine.markRead('c1', 6);
    await settled(engine, 4);
    expect(threadOf(engine)?.unread).toEqual({ after: 4, until: 9 });
  });

  test('in a tab that was opened in the background, once somebody looks at it', async () => {
    await comeAgain({ last: 9 });
    look('hidden');
    const { engine } = await openTab();
    look('visible');
    expect(threadOf(engine)?.visit).toBeNull();
    await settled(engine, 2);
  });

  test('for good, also when they come back while an earlier sync is still running', async () => {
    const server = await comeAgain({ last: 2 });
    const { engine } = await openTab();
    await settled(engine, null);
    let answer: () => void = () => undefined;
    const path = 'GET /v1/conversations/c1/messages';
    serve({
      ...server.routes,
      [path]: async (request, body) => {
        await new Promise<void>((resolve) => (answer = resolve));
        return server.routes[path]?.(request, body) ?? problem(503, {});
      },
    });
    const running = engine.readThread('c1');
    await later(50);
    look('hidden');
    look('visible');
    serve(server.routes);
    answer();
    await running;
    await engine.markRead('c1', 2); // Asks for the list, as the screen does.
    await settled(engine, null);
  });

  test('is forgotten when the conversation is closed', async () => {
    await comeAgain({ last: 9 });
    const engine = createEngine(ME);
    stops.push(engine.start());
    await engine.loadInbox();
    const close = engine.openThread('c1');
    await settled(engine, 2);
    close();
    expect(threadOf(engine)?.visit).toBeNull();
  });

  test('not for good before the first sync has succeeded; then the line is above all that was new', async () => {
    const down = () => problem(503, { code: 'unavailable' });
    const server = await comeAgain(
      { last: 9 },
      { 'GET /v1/sync/inbox': down, 'GET /v1/conversations/c1/messages': down },
    );
    const { engine } = await openTab();
    expect(placeOf(engine)).toEqual({ start: null, isSettled: false });
    serve(server.routes);
    await engine.refresh();
    await settled(engine, 2);
  });

  test('is decided once: reading on and new messages do not change it', async () => {
    const server = await comeAgain({ last: 9 });
    const { engine } = await openTab();
    await settled(engine, 2);
    const { visit } = threadOf(engine) ?? {};
    await engine.markRead('c1', 5);
    server.of('c1').last = 12;
    await engine.refresh();
    await engine.markRead('c1', 6);
    expect(threadOf(engine)?.visit).toBe(visit);
    expect(threadOf(engine)?.unread).toEqual({ after: 2, until: 9 });
    expect((await meOf(engine))?.unread_count).toBe(6);
  });
});

describe('several devices and tabs (FR-071)', () => {
  test('reading elsewhere clears the count; an older frame after a newer one changes nothing', async () => {
    const server = createServer();
    server.of('c1').last = 5;
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    const marker = (seq: number) => ({
      conversation_id: 'c1',
      last_read_seq: seq,
      last_delivered_seq: 5,
    });
    socket.say('read_marker', marker(4));
    socket.say('read_marker', marker(2));
    await until(async () => {
      expect(await meOf(engine)).toMatchObject({ last_read_seq: 4, unread_count: 1 });
    });
    await later(50);
    expect(await meOf(engine)).toMatchObject({ last_read_seq: 4, unread_count: 1 });
  });

  test('two tabs: what is read in one is read in the other', async () => {
    const server = createServer();
    server.of('c1').last = 2;
    await signIn(server.routes);
    const [one, two] = [await openTab(), await openTab()];
    await two.engine.markRead('c1', 2);
    expect((await meOf(one.engine))?.unread_count).toBe(0);
  });

  test('sending moves the own pointer without a report', async () => {
    const server = createServer();
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    socket.say('message.new', { message: server.message('c1', 1, ME) });
    await until(async () => {
      expect(await meOf(engine)).toMatchObject({ last_read_seq: 1, unread_count: 0 });
    });
    await later(50);
    expect(reportsOf(socket)).toEqual([]);
  });
});

describe('what the others have received and read (FR-060)', () => {
  test('is loaded with the conversation and follows the frames, also in the wrong order', async () => {
    const server = createServer();
    server.of('c1').last = 5;
    server.of('c1').receipts = { items: [state('anh', 3, 1), state('thu', 0, 0)] };
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    await until(async () => {
      expect((await receiptsOf(engine))?.people).toEqual({
        anh: { delivered: 3, read: 1 },
        thu: { delivered: 0, read: 0 },
      });
    });
    socket.say('receipt', { conversation_id: 'c1', receipt: state('anh', 5, 5) });
    socket.say('receipt', { conversation_id: 'c1', receipt: state('anh', 5, 2) });
    socket.say('receipt', { conversation_id: 'c1', receipt: state('thu', 4, 0) });
    await until(async () => {
      expect((await receiptsOf(engine))?.people).toEqual({
        anh: { delivered: 5, read: 5 },
        thu: { delivered: 4, read: 0 },
      });
    });
  });

  test('somebody who writes while the first answer is on its way has read what came before', async () => {
    const server = createServer();
    server.of('c1').last = 5;
    await signIn(server.routes);
    let answer: (response: Response) => void = () => undefined;
    let isAsked = false;
    serve({
      ...server.routes,
      'GET /v1/conversations/c1/receipts': () => {
        isAsked = true;
        return new Promise((resolve) => (answer = resolve));
      },
    });
    const { engine } = await openTab();
    await until(() => {
      expect(isAsked).toBe(true);
    });
    await engine.connect();
    const socket = FakeSocket.all.at(-1);
    socket?.say('hello_ok', { capabilities: [RECEIPTS] });
    socket?.say('message.new', { message: server.message('c1', 6) });
    await until(async () => {
      expect((await engine.store.sync_state.get('c1'))?.last).toBe(6);
    });
    answer(Response.json({ items: [state('anh', 4, 4)] }));
    await until(async () => {
      expect((await receiptsOf(engine))?.people).toEqual({ anh: { delivered: 6, read: 6 } });
    });
  });

  test('is loaded again after an interruption', async () => {
    const server = createServer();
    server.of('c1').last = 5;
    server.of('c1').receipts = { items: [state('anh', 3, 1)] };
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    socket.onclose?.({ code: 1006 });
    server.of('c1').receipts = { items: [state('anh', 5, 5)] };
    await connect(engine);
    await until(async () => {
      expect((await receiptsOf(engine))?.people).toEqual({ anh: { delivered: 5, read: 5 } });
    });
  });

  test('numbers of a large group: the larger one stays, a frame during the question is not lost', async () => {
    const server = createServer();
    server.of('c1').last = 5;
    server.of('c1').members = 60;
    let answer: (response: Response) => void = () => undefined;
    const summary = (delivered: number, read: number) => ({
      conversation_id: 'c1',
      items: [{ seq: 5, delivered_count: delivered, read_count: read }],
    });
    server.of('c1').receipts = { counts: [{ seq: 5, delivered_count: 1, read_count: 0 }] };
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    await until(async () => {
      expect((await receiptsOf(engine))?.counts).toEqual({ 5: { delivered: 1, read: 0 } });
    });
    let isAsked = false;
    serve({
      ...server.routes,
      'GET /v1/conversations/c1/receipts': () => {
        isAsked = true;
        return new Promise((resolve) => (answer = resolve));
      },
    });
    void engine.refresh();
    await until(() => {
      expect(isAsked).toBe(true);
    });
    socket.say('receipt.summary', summary(30, 20));
    socket.say('receipt.summary', summary(29, 21));
    await until(async () => {
      expect((await receiptsOf(engine))?.counts).toEqual({ 5: { delivered: 30, read: 21 } });
    });
    answer(Response.json({ counts: [{ seq: 5, delivered_count: 28, read_count: 19 }] }));
    await later(100);
    expect((await receiptsOf(engine))?.counts).toEqual({ 5: { delivered: 30, read: 21 } });
  });

  test('a receipt of somebody unknown asks the server who is there', async () => {
    const server = createServer();
    server.of('c1').receipts = { items: [state('anh', 0, 0)] };
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    await until(async () => {
      expect(await receiptsOf(engine)).toBeDefined();
    });
    server.of('c1').receipts = { items: [state('anh', 0, 0), state('dave', 2, 2)] };
    socket.say('receipt', { conversation_id: 'c1', receipt: state('dave', 1, 1) });
    await until(async () => {
      expect((await receiptsOf(engine))?.people).toHaveProperty('dave', { delivered: 2, read: 2 });
    });
  });

  test('are read again when a group grows from 50 to 51 people, which have numbers instead', async () => {
    const server = createServer();
    const group = server.of('c1');
    group.last = 5;
    group.members = 50;
    group.receipts = { items: [state('anh', 5, 5)] };
    await signIn(server.routes);
    const { engine } = await openTab();
    const socket = await connect(engine);
    await until(async () => {
      expect((await receiptsOf(engine))?.people).toEqual({ anh: { delivered: 5, read: 5 } });
    });

    Object.assign(group, { last: 6, members: 51, version: 2 });
    group.receipts = { counts: [{ seq: 5, delivered_count: 49, read_count: 48 }] };
    const content = [{ type: 'system', event: 'member_added', target_ids: ['dave'] }] as never;
    socket.say('message.new', {
      message: { ...server.message('c1', 6), type: 'system.member_added', content },
    });
    await until(async () => {
      const receipts = await receiptsOf(engine);
      expect(receipts?.counts).toEqual({ 5: { delivered: 49, read: 48 } });
      expect(receipts?.people ?? {}).toEqual({});
    });
    expect((await engine.store.conversations.get('c1'))?.member_count).toBe(51);
  });

  test('receipts that could not be read are asked for again', async () => {
    const server = createServer();
    server.of('c1').receipts = { items: [state('anh', 1, 1)] };
    await signIn({
      ...server.routes,
      'GET /v1/conversations/c1/receipts': () => problem(503, { code: 'unavailable' }),
    });
    const { engine } = await openTab();
    await engine.connect();
    FakeSocket.all.at(-1)?.say('hello_ok', { capabilities: [RECEIPTS] });
    await later(100);
    expect(engine.isCurrent()).toBe(false); // So the page asks every 15 s.
    serve(server.routes);
    await engine.refresh();
    await until(async () => {
      expect((await receiptsOf(engine))?.people).toEqual({ anh: { delivered: 1, read: 1 } });
      expect(engine.isCurrent()).toBe(true);
    });
  });
});

test('after signing out nothing is reported and nothing is left (FR-004)', async () => {
  const server = createServer();
  server.of('c1').last = 2;
  const sent = await signIn({ ...server.routes, 'POST /v1/auth/logout': () => noContent() });
  const { engine } = await openTab();
  const socket = await connect(engine);
  await engine.markRead('c1', 1);
  await engine.markRead('c1', 2); // Waits for its turn.
  const [reported, asked] = [reportsOf(socket).length, sent.length];
  await session.signOut();
  await deleteStores();
  await later();
  expect(reportsOf(socket)).toHaveLength(reported);
  expect(sent.slice(asked).map(({ route }) => route)).toEqual(['POST /v1/auth/logout']);
  expect((await indexedDB.databases()).map(({ name }) => name)).toEqual([]);
});
