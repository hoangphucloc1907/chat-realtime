import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { session } from '../api/session';
import { createHistory, type History } from '../test/history';
import { ME, serve } from '../test/server';
import { FakeSocket } from '../test/tabs';
import { createEngine, type Engine } from './engine';
import { deleteStores } from './store';

// STORY-0508: a conversation opens at the line of new messages when they are not stored yet (FR-071, FR-072).

const stops: (() => void)[] = [];
beforeEach(() => {
  vi.stubGlobal('WebSocket', FakeSocket);
  FakeSocket.all = [];
});
afterEach(async () => {
  for (const stop of stops.splice(0).reverse()) stop();
  vi.restoreAllMocks();
  await deleteStores();
});
const until = (check: () => Promise<void> | void) => vi.waitFor(check, { timeout: 4_000 });
const later = (milliseconds: number) => new Promise((resolve) => setTimeout(resolve, milliseconds));

async function signIn(history: History) {
  serve(history.routes);
  stops.push(session.start());
  await session.refresh();
}
function openTab() {
  const engine = createEngine(ME);
  const stop = engine.start();
  stops.push(stop);
  return { engine, stop };
}
const threadOf = (engine: Engine) => engine.current().threads.get('c1');
const heldOf = async ({ store }: Engine) => {
  const held = await store.sync_state.get('c1');
  return held && { first: held.first, last: held.last, apart: held.apart };
};
const seqsOf = async ({ store }: Engine) => (await store.messages.toArray()).map(({ seq }) => seq);
const meOf = async ({ store }: Engine) => (await store.conversations.get('c1'))?.me;
const settled = (engine: Engine, start: number | null) =>
  until(() => {
    const { visit } = threadOf(engine) ?? {};
    expect(visit).toMatchObject({ start, isSettled: true });
  });
const span = (first: number, last: number) =>
  Array.from({ length: last - first + 1 }, (_, index) => first + index);
function look(visibility: 'visible' | 'hidden') {
  vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(visibility);
  document.dispatchEvent(new Event('visibilitychange'));
}
/** Opened for the first time on this device. */
async function openFirst(history: History) {
  await signIn(history);
  const { engine, stop } = openTab();
  await engine.loadInbox();
  const close = engine.openThread('c1');
  return { engine, stop, close };
}
/** Read up to `stored`, then the connection was away while more came. */
async function missing(stored: number, more: number) {
  const history = createHistory(stored, stored);
  const opened = await openFirst(history);
  await settled(opened.engine, null);
  await opened.engine.connect();
  FakeSocket.all.at(-1)?.say('hello_ok', { data_epoch: 1 });
  await until(() => {
    expect(opened.engine.isCurrent()).toBe(true);
  });
  FakeSocket.all.at(-1)?.onclose?.({ code: 1006 });
  history.add(more);
  history.asked.length = 0;
  return { history, ...opened };
}

describe('the first opening on a device', () => {
  test('is at the line, with the messages around it and the newest ones, in two requests', async () => {
    const history = createHistory(400, 100);
    const { engine } = await openFirst(history);
    await settled(engine, 100);
    expect(threadOf(engine)).toMatchObject({
      visit: { isApart: true, isTaken: false },
      unread: { after: 100, until: 400 },
      line: 'idle',
    });
    expect(await heldOf(engine)).toEqual({
      first: 351,
      last: 400,
      apart: { first: 51, last: 150, hasOlder: true },
    });
    expect(await seqsOf(engine)).toEqual([...span(51, 150), ...span(351, 400)]);
    expect(history.asked).toHaveLength(2);
    expect((await meOf(engine))?.unread_count).toBe(300);
    // What has arrived is reported as before: up to the newest one.
    expect((await engine.store.arrived(['c1'])).get('c1')?.arrived).toBe(400);
  });

  test('has one part only when the line is so near that both touch', async () => {
    const { engine } = await openFirst(createHistory(120, 40));
    await settled(engine, 40);
    expect(threadOf(engine)?.visit?.isApart).toBe(false);
    expect(await heldOf(engine)).toEqual({ first: 1, last: 120, apart: undefined });
  });

  test('begins with the first message for somebody who has just joined', async () => {
    const history = createHistory(400, 0);
    history.joinedAt = 200;
    const { engine } = await openFirst(history);
    await settled(engine, 200);
    expect((await heldOf(engine))?.apart).toEqual({ first: 201, last: 300, hasOlder: false });
  });

  test('says so when the messages there cannot be loaded, reads nothing, and tries again', async () => {
    const history = createHistory(400, 100);
    history.failing = 'around_seq';
    const { engine } = await openFirst(history);
    await until(() => {
      expect(threadOf(engine)?.line).toBe('failed');
    });
    expect(threadOf(engine)?.visit).toBeNull();
    expect(engine.isCurrent()).toBe(false);
    await engine.refresh();
    await later(50);
    expect(threadOf(engine)).toMatchObject({ visit: null, line: 'failed' });
    expect((await meOf(engine))?.unread_count).toBe(300);
    history.failing = null;
    await engine.loadLine('c1');
    await settled(engine, 100);
    expect(threadOf(engine)?.line).toBe('idle');
  });

  test('while they cannot be loaded, the page asks again by itself, also with a WebSocket', async () => {
    const history = createHistory(400, 100);
    history.failing = 'around_seq';
    await signIn(history);
    const { engine } = openTab();
    await engine.connect();
    FakeSocket.all.at(-1)?.say('hello_ok', { data_epoch: 1 });
    await until(() => {
      expect(engine.isCurrent()).toBe(true);
    });
    engine.openThread('c1');
    await until(() => {
      expect(threadOf(engine)).toMatchObject({ line: 'failed', problem: null });
    });
    expect(engine.isCurrent()).toBe(false); // So it asks every 15 s.
    history.failing = null;
    await engine.refresh();
    await settled(engine, 100);
    await until(() => {
      expect(engine.isCurrent()).toBe(true);
    });
  });

  test('an answer counts that comes after the first word of the server about its epoch', async () => {
    const history = createHistory(400, 100);
    const { engine, stop } = await openFirst(history);
    await settled(engine, 100);
    // Only the newest messages are stored, as after a long absence, and no epoch as in a new store.
    const held = await engine.store.sync_state.get('c1');
    if (held !== undefined) await engine.store.sync_state.put({ ...held, apart: undefined });
    await engine.store.inbox.clear();
    stop();
    const path = 'GET /v1/conversations/c1/messages';
    let answer: () => void = () => undefined;
    const waiting = new Promise<void>((resolve) => (answer = resolve));
    serve({
      ...history.routes,
      [path]: async (request, body) => {
        if (request.url.includes('around_seq')) await waiting;
        return history.routes[path]?.(request, body) ?? new Response();
      },
    });
    const again = openTab().engine;
    const failures: string[] = [];
    again.subscribe(() => {
      if (threadOf(again)?.line === 'failed') failures.push('failed');
    });
    again.openThread('c1');
    await again.loadInbox();
    answer();
    await settled(again, 100);
    expect(failures).toEqual([]);
  });

  test('is for good also when only the second attempt succeeds', async () => {
    const history = createHistory(400, 100);
    const path = 'GET /v1/conversations/c1/messages';
    let isFirst = true;
    history.routes = {
      ...history.routes,
      [path]: ((route) => (request, body) => {
        if (!request.url.includes('around_seq') || !isFirst)
          return route?.(request, body) ?? new Response();
        isFirst = false;
        return new Response(null, { status: 503 });
      })(history.routes[path]),
    };
    const { engine } = await openFirst(history);
    await settled(engine, 100);
  });

  test('also at the line in a tab that was opened in the background', async () => {
    look('hidden');
    const { engine } = await openFirst(createHistory(400, 100));
    await until(async () => {
      expect((await heldOf(engine))?.apart?.first).toBe(51);
    });
    look('visible');
    await settled(engine, 100);
    expect((await meOf(engine))?.unread_count).toBe(300);
  });
});

describe('reading on from the line', () => {
  test('loads the next messages until both parts are one; the pointer of the sync never moves back', async () => {
    const { engine } = await openFirst(createHistory(400, 100));
    await settled(engine, 100);
    await Promise.all([engine.loadNewer('c1', 150), engine.loadNewer('c1', 150)]);
    expect(await heldOf(engine)).toMatchObject({ first: 351, last: 400, apart: { last: 250 } });
    await engine.loadNewer('c1', 250);
    expect(await heldOf(engine)).toEqual({ first: 51, last: 400, apart: undefined });
    expect(await seqsOf(engine)).toEqual(span(51, 400));
    await engine.loadOlder('c1', 51);
    expect(await heldOf(engine)).toEqual({ first: 1, last: 400, apart: undefined });
  });

  test('from the end upwards both parts join as well', async () => {
    const { engine } = await openFirst(createHistory(260, 100));
    await settled(engine, 100);
    for (const first of [211, 161]) await engine.loadOlder('c1', first);
    expect(await heldOf(engine)).toEqual({ first: 51, last: 260, apart: undefined });
  });

  test('a page that fails can be asked for again', async () => {
    const history = createHistory(400, 100);
    const { engine } = await openFirst(history);
    await settled(engine, 100);
    history.failing = 'after_seq=150';
    await engine.loadNewer('c1', 150);
    expect(threadOf(engine)?.newer).toBe('failed');
    history.failing = null;
    await engine.loadNewer('c1', 150);
    expect(threadOf(engine)?.newer).toBe('idle');
    expect((await heldOf(engine))?.apart?.last).toBe(250);
  });

  test('the next opening goes on there, without asking for those messages again', async () => {
    const history = createHistory(400, 100);
    const { engine, stop } = await openFirst(history);
    await settled(engine, 100);
    await engine.markRead('c1', 120);
    stop();
    history.read = 120;
    history.asked.length = 0;
    const again = openTab().engine;
    again.openThread('c1');
    await until(() => {
      expect(threadOf(again)?.visit).toMatchObject({ start: 120, isApart: true });
    });
    await again.loadInbox();
    await settled(again, 120);
    expect(history.asked.filter((query) => query.includes('around_seq'))).toEqual([]);
  });

  test('at the end of that part the next opening makes it longer', async () => {
    const history = createHistory(400, 100);
    const { engine, stop } = await openFirst(history);
    await settled(engine, 100);
    await engine.markRead('c1', 150);
    stop();
    history.read = 150;
    const again = openTab().engine;
    await again.loadInbox();
    again.openThread('c1');
    await settled(again, 150);
    expect((await heldOf(again))?.apart).toEqual({ first: 51, last: 200, hasOlder: true });
  });
});

describe('more than 1,000 missed messages', () => {
  test('the newest and those at the line are loaded, not the ones in between', async () => {
    const { history, engine } = await missing(30, 1_500);
    await engine.refresh();
    await settled(engine, 30);
    expect(await heldOf(engine)).toEqual({
      first: 1_481,
      last: 1_530,
      apart: { first: 1, last: 100, hasOlder: false },
    });
    expect(history.asked).toHaveLength(4);
    expect(threadOf(engine)?.unread).toEqual({ after: 30, until: 1_530 });
    expect((await meOf(engine))?.unread_count).toBe(1_500);
  });

  test('nothing is taken away while the messages at the line cannot be loaded', async () => {
    const { history, engine } = await missing(30, 1_500);
    history.failing = 'around_seq';
    await engine.refresh();
    expect(await heldOf(engine)).toEqual({ first: 1, last: 30, apart: undefined });
    expect(threadOf(engine)?.problem).not.toBeNull();
    history.failing = null;
    await engine.refresh();
    await settled(engine, 30);
  });

  test('somebody who writes meanwhile stays at the end', async () => {
    const { stop, history } = await missing(30, 1_500);
    stop();
    const again = openTab().engine;
    await again.loadInbox();
    again.openThread('c1');
    again.stay('c1', true);
    await until(() => {
      expect(threadOf(again)?.visit).toMatchObject({ isTaken: true, isSettled: true });
    });
    expect((await heldOf(again))?.last).toBe(history.messages.length);
  });

  test('of a conversation that is not open the messages at the line come when it is opened', async () => {
    const { history, engine, close } = await missing(30, 1_500);
    close();
    await engine.refresh();
    await until(async () => {
      expect(await heldOf(engine)).toEqual({ first: 1_481, last: 1_530, apart: undefined });
    });
    expect(history.asked.some((query) => query.includes('around_seq'))).toBe(false);
    engine.openThread('c1');
    await settled(engine, 30);
    expect((await heldOf(engine))?.apart).toMatchObject({ first: 1, last: 100 });
  });

  test('again after the part that was apart: only the new line and the newest ones are left', async () => {
    const history = createHistory(400, 100);
    const { engine } = await openFirst(history);
    await settled(engine, 100);
    await engine.markRead('c1', 140);
    history.read = 140;
    history.add(1_200);
    await engine.refresh();
    await settled(engine, 140);
    expect(await heldOf(engine)).toMatchObject({ first: 1_551, apart: { first: 91, last: 190 } });
    expect(await seqsOf(engine)).toEqual([...span(91, 190), ...span(1_551, 1_600)]);
  });
});

describe('another device has read on', () => {
  test('before the first sync is over: the line is there, and the messages come with it', async () => {
    const history = createHistory(600, 100);
    const { engine, stop } = await openFirst(history);
    await settled(engine, 100);
    stop();
    history.read = 400;
    const again = openTab().engine;
    again.openThread('c1');
    await until(() => {
      expect(threadOf(again)?.visit).toMatchObject({ start: 100, isSettled: false });
    });
    await again.loadInbox();
    await settled(again, 400);
    expect(await heldOf(again)).toMatchObject({ first: 551, apart: { first: 351, last: 450 } });
    expect(await seqsOf(again)).toEqual([...span(351, 450), ...span(551, 600)]);
  });

  test('it is not taken from somebody who has scrolled already', async () => {
    const history = createHistory(600, 100);
    const { engine, stop } = await openFirst(history);
    await settled(engine, 100);
    stop();
    history.read = 400;
    const again = openTab().engine;
    again.openThread('c1');
    await until(() => {
      expect(threadOf(again)?.visit?.start).toBe(100);
    });
    again.stay('c1');
    await again.loadInbox();
    await until(() => {
      expect(threadOf(again)?.visit).toMatchObject({ isSettled: true, isTaken: true });
    });
    expect((await heldOf(again))?.apart).toMatchObject({ first: 51, last: 150 });
  });
});

describe('the part that is apart is treated like the rest of the store', () => {
  test('a new membership deletes it (BR-008), and so does another data_epoch (RB-07)', async () => {
    const history = createHistory(400, 100);
    const { engine } = await openFirst(history);
    await settled(engine, 100);
    history.joinedAt = 405;
    history.add(20);
    await engine.loadInbox();
    await until(async () => {
      expect(await heldOf(engine)).toEqual({ first: 406, last: 420, apart: undefined });
    });
    expect(await seqsOf(engine)).toEqual(span(406, 420));

    history.joinedAt = 0;
    history.epoch = 2;
    history.messages.splice(300);
    await engine.loadInbox();
    await settled(engine, 100);
    expect(await seqsOf(engine)).toEqual([...span(51, 150), ...span(251, 300)]);
  });

  test('an answer from before a new membership is not stored', async () => {
    const history = createHistory(400, 100);
    const { engine } = await openFirst(history);
    await settled(engine, 100);
    const path = 'GET /v1/conversations/c1/messages';
    let answer: () => void = () => undefined;
    serve({
      ...history.routes,
      [path]: async (request, body) => {
        const now = await history.routes[path]?.(request, body);
        if (request.url.includes('after_seq=150'))
          await new Promise<void>((resolve) => (answer = resolve));
        return now ?? new Response();
      },
    });
    const loading = engine.loadNewer('c1', 150);
    await later(20);
    history.joinedAt = 405;
    history.add(20);
    await engine.loadInbox();
    await until(async () => {
      expect((await heldOf(engine))?.first).toBe(406);
    });
    answer();
    await loading;
    expect(await seqsOf(engine)).toEqual(span(406, 420));
  });

  test('an answer from before another data_epoch is not stored (RB-07)', async () => {
    const history = createHistory(400, 100);
    const path = 'GET /v1/conversations/c1/messages';
    let answer: (() => void) | null = null;
    const routes = {
      ...history.routes,
      [path]: async (request: Request, body: unknown) => {
        const now = await history.routes[path]?.(request, body);
        if (request.url.includes('after_seq=150') && answer === null)
          await new Promise<void>((resolve) => (answer = resolve));
        return now ?? new Response();
      },
    };
    const { engine } = await openFirst({ ...history, routes });
    await settled(engine, 100);
    const loading = engine.loadNewer('c1', 150);
    await until(() => {
      expect(answer).not.toBeNull();
    });
    // The same numbers belong to other messages now, and both parts begin and end where they did before.
    history.epoch = 2;
    for (const [index, message] of history.messages.entries())
      history.messages[index] = { ...message, id: `restored ${message.id}` };
    await engine.loadInbox();
    await settled(engine, 100);
    (answer as (() => void) | null)?.();
    await loading;
    const stored = await engine.store.messages.toArray();
    expect(stored.filter(({ id }) => !id.startsWith('restored'))).toEqual([]);
  });

  test('what an earlier version has stored opens at the line as well', async () => {
    const history = createHistory(400, 400);
    const { engine, stop } = await openFirst(history);
    await settled(engine, null);
    const held = await engine.store.sync_state.get('c1');
    if (held === undefined) throw new Error('Nothing is stored');
    expect('apart' in held).toBe(false);
    await engine.store.conversations.update('c1', { 'me.last_read_seq': 100 });
    stop();
    history.read = 100;
    const again = openTab().engine;
    await again.loadInbox();
    again.openThread('c1');
    await settled(again, 100);
    expect((await heldOf(again))?.apart).toMatchObject({ first: 51, last: 150 });
  });

  test('two tabs share it, and nothing is there twice', async () => {
    const history = createHistory(400, 100);
    const { engine } = await openFirst(history);
    await settled(engine, 100);
    const other = openTab().engine;
    await other.loadInbox();
    other.openThread('c1');
    await settled(other, 100);
    await Promise.all([engine.loadNewer('c1', 150), other.loadNewer('c1', 150)]);
    await Promise.all([engine.loadNewer('c1', 250), other.loadOlder('c1', 351)]);
    expect(await heldOf(engine)).toEqual({ first: 51, last: 400, apart: undefined });
    expect(await seqsOf(other)).toEqual(span(51, 400));
  });
});
