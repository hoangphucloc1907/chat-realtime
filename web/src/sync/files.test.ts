import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import type { Schema } from '../api/generated/contract';
import { session } from '../api/session';
import { ME, problem, serve, signedIn } from '../test/server';
import { blob, FakeUpload, startStorage } from '../test/storage';
import { createEngine, type Draft } from './engine';
import { deleteStores, LocalStore } from './store';

// Files in the queue (STORY-0704): each is sent once and in its turn, or the user learns that it was not.

type Message = Schema<'Message'>;
type Routes = Parameters<typeof serve>[0];
const CREATE = 'POST /v1/attachments';
const SEND = 'POST /v1/conversations/c1/messages';
const REFRESH = 'POST /v1/auth/refresh';

const pdf = (name = 'plan.pdf'): Draft => ({
  name,
  mime: 'application/pdf',
  size: 5,
  content: blob(name),
});
const photo = (): Draft => ({
  name: 'lake.jpg',
  mime: 'image/jpeg',
  size: 5,
  width: 600,
  height: 400,
  content: blob('lake'),
});

/** The server with one conversation. `files` are the IDs it has given, `stored` the messages. */
function createServer() {
  const stored: Message[] = [];
  const files: { id: string; name: string; isComplete: boolean }[] = [];
  const complete = (id: string) => `POST /v1/attachments/${id}/complete`;
  const routes: Routes = {
    'GET /v1/sync/inbox': () =>
      Response.json({
        items: [
          {
            id: 'c1',
            kind: 'group',
            title: 'Group',
            status: 'active',
            head: { last_seq: stored.length, last_mod_seq: 0, membership_version: 1 },
            last_activity_at: '2027-01-01T00:00:00Z',
            member_count: 2,
            last_message: stored.at(-1) ?? null,
            me: {
              role: 'member',
              member_type: 'user',
              joined_at_seq: 0,
              left_at_seq: null,
              last_read_seq: 0,
              last_delivered_seq: 0,
              unread_count: 0,
              request_state: 'none',
            },
          },
        ],
      }),
    'GET /v1/conversations/c1/messages': () =>
      Response.json({ items: stored, has_more_before: false, has_more_after: false }),
    [CREATE]: (_, body) => {
      const { name } = body as { name: string };
      const id = `f${String(files.length + 1)}`;
      files.push({ id, name, isComplete: false });
      return Response.json(
        {
          attachment: { id, status: 'pending' },
          upload: { url: 'http://files/uploads', fields: { key: id }, expires_at: '' },
        },
        { status: 201 },
      );
    },
    [SEND]: (_, body) => {
      const { client_msg_id: key, type, content } = body as Schema<'MessageDraft'>;
      const known = stored.find(({ client_msg_id: other }) => other === key);
      if (known !== undefined) return Response.json(known);
      const message: Message = {
        id: `m${String(stored.length + 1)}`,
        conversation_id: 'c1',
        seq: stored.length + 1,
        mod_seq: 0,
        sender_id: ME,
        client_msg_id: key,
        type,
        status: 'completed',
        content,
        fallback: null,
        created_at: '2027-01-01T00:00:00Z',
      };
      stored.push(message);
      return Response.json(message, { status: 201 });
    },
  };
  for (const number of [1, 2, 3, 4, 5]) {
    const id = `f${String(number)}`;
    routes[complete(id)] = () => {
      const file = files.find((each) => each.id === id);
      if (file === undefined) return problem(404, { code: 'not_found' });
      file.isComplete = true;
      return Response.json({ id, status: 'uploaded', name: file.name });
    };
  }
  /** What has arrived, in the order of the server. */
  const contents = () =>
    stored.map(({ content }) =>
      (content as { text?: string; attachment_id?: string }[]).map(
        ({ text, attachment_id: id }) =>
          text ?? files.find((file) => file.id === id && file.isComplete)?.name,
      ),
    );
  return { stored, files, routes, complete, contents };
}

const stops: (() => void)[] = [];
function openTab() {
  const engine = createEngine(ME);
  const close = engine.start();
  stops.push(close);
  return { engine, close };
}
async function signIn(routes: Routes) {
  serve({ [REFRESH]: () => signedIn() });
  stops.push(session.start());
  await session.refresh();
  return serve({ [REFRESH]: () => signedIn(), ...routes });
}
const until = (check: () => Promise<void> | void) => vi.waitFor(check, { timeout: 3_000 });
/** Nothing waits any more, neither messages nor files. */
const isEmpty = async (store = new LocalStore(ME)) =>
  (await store.pending_messages.count()) === 0 && (await store.pending_files.count()) === 0;
const untilEmpty = () =>
  until(async () => {
    expect(await isEmpty()).toBe(true);
  });
const countOf = (sent: { route: string }[], route: string) =>
  sent.filter((each) => each.route === route).length;

beforeEach(() => {
  vi.spyOn(Math, 'random').mockReturnValue(0);
  startStorage();
});
afterEach(async () => {
  for (const stop of stops.splice(0)) stop();
  await deleteStores();
  vi.restoreAllMocks();
});

describe('files in the queue (FR-050, FR-044)', () => {
  test('a picture goes to the storage without a token, then its message with the caption', async () => {
    const server = createServer();
    const sent = await signIn(server.routes);
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', 'This morning', [photo()]);
    await untilEmpty();
    expect(sent.find(({ route }) => route === CREATE)?.body).toEqual({
      name: 'lake.jpg',
      mime: 'image/jpeg',
      size_bytes: 5,
      purpose: 'message',
    });
    expect(FakeUpload.last.url).toBe('http://files/uploads');
    // The storage reads only what comes before the file.
    expect([...(FakeUpload.last.form?.keys() ?? [])]).toEqual(['key', 'file']);
    expect(sent.find(({ route }) => route === SEND)?.body).toMatchObject({
      type: 'media',
      content: [
        { type: 'attachment', attachment_id: 'f1' },
        { type: 'text', text: 'This morning' },
      ],
    });
  });

  test('several files become a message each, and the text comes after them', async () => {
    const server = createServer();
    await signIn(server.routes);
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', 'Before');
    await engine.send('c1', 'Look at page 2', [pdf('a.pdf'), photo(), pdf('b.pdf')]);
    await engine.send('c1', 'After');
    await untilEmpty();
    expect(server.contents()).toEqual([
      ['Before'],
      ['a.pdf'],
      ['lake.jpg'],
      ['b.pdf'],
      ['Look at page 2'],
      ['After'],
    ]);
    expect(server.stored.map(({ type }) => type)).toEqual([
      'text',
      'file',
      'media',
      'file',
      'text',
      'text',
    ]);
  });

  test('closing the page in the middle of an upload: the next visit sends the file, once', async () => {
    const server = createServer();
    await signIn(server.routes);
    FakeUpload.answer = null;
    const first = openTab();
    await first.engine.loadInbox();
    await first.engine.send('c1', 'Plan', [pdf()]);
    await until(() => {
      expect(FakeUpload.all).toHaveLength(1);
    });
    FakeUpload.last.reach(0.5);
    first.close();
    expect(FakeUpload.last.isAborted).toBe(true);
    expect(server.stored).toHaveLength(0);

    FakeUpload.answer = 204;
    const second = openTab();
    await second.engine.loadInbox();
    await untilEmpty();
    expect(server.contents()).toEqual([['plan.pdf', 'Plan']]);
  });

  test('of two tabs one uploads, both know how far it is, and it is there once', async () => {
    const server = createServer();
    await signIn(server.routes);
    FakeUpload.answer = null;
    const tabs = [openTab(), openTab()];
    for (const { engine } of tabs) await engine.loadInbox();
    const keys = await tabs[1]?.engine.send('c1', '', [pdf()]);
    await until(() => {
      expect(FakeUpload.all).toHaveLength(1);
    });
    FakeUpload.last.reach(0.5);
    for (const { engine } of tabs)
      await until(() => {
        expect(engine.current().uploads.get(keys?.[0] ?? '')).toBe(0.5);
      });
    FakeUpload.last.end(204);
    await untilEmpty();
    expect(server.contents()).toEqual([['plan.pdf']]);
    for (const { engine } of tabs)
      await until(() => {
        expect(engine.current().uploads.size).toBe(0);
      });
    expect(FakeUpload.all).toHaveLength(1);
  });

  test('a lost answer to the report is asked for again, without another upload', async () => {
    const server = createServer();
    let losses = 2;
    const route = server.complete('f1');
    const sent = await signIn({
      ...server.routes,
      [route]: async (request, body) => {
        const answer = await server.routes[route]?.(request, body);
        if (losses-- > 0 || answer === undefined) throw new TypeError('Failed to fetch');
        return answer;
      },
    });
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [pdf()]);
    await untilEmpty();
    expect(countOf(sent, route)).toBe(3);
    expect(FakeUpload.all).toHaveLength(1);
    expect(server.contents()).toEqual([['plan.pdf']]);
  });

  test('a lost answer to the message: the same message with the same file again', async () => {
    const server = createServer();
    let losses = 1;
    const sent = await signIn({
      ...server.routes,
      [SEND]: async (request, body) => {
        const answer = await server.routes[SEND]?.(request, body);
        if (losses-- > 0 || answer === undefined) throw new TypeError('Failed to fetch');
        return answer;
      },
    });
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [pdf()]);
    await untilEmpty();
    const bodies = sent.filter(({ route }) => route === SEND).map(({ body }) => body);
    expect(bodies).toHaveLength(2);
    expect(bodies[1]).toEqual(bodies[0]);
    expect(FakeUpload.all).toHaveLength(1);
    expect(server.stored).toHaveLength(1);
  });

  test('without a network it waits, and nothing of it is lost', async () => {
    const server = createServer();
    await signIn(server.routes);
    FakeUpload.answer = 'lost';
    vi.mocked(Math.random).mockReturnValue(1);
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [pdf()]);
    await until(async () => {
      const [waiting] = await engine.store.pending_messages.toArray();
      expect(waiting).toMatchObject({ problem: { code: 'network' }, mayBeStored: false });
    });
    FakeUpload.answer = 204;
    dispatchEvent(new Event('online'));
    await untilEmpty();
    expect(server.contents()).toEqual([['plan.pdf']]);
  });

  test('a form that has expired: another one. After three times the user decides', async () => {
    const server = createServer();
    await signIn(server.routes);
    FakeUpload.answer = 403;
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [pdf()]);
    await until(async () => {
      const [waiting] = await engine.store.pending_messages.toArray();
      expect(waiting).toMatchObject({ isRefused: true, problem: { code: 'upload.refused' } });
    });
    expect(server.files).toHaveLength(3);

    FakeUpload.answer = 204;
    const [waiting] = await engine.store.pending_messages.toArray();
    await engine.retry(waiting?.client_msg_id ?? '');
    await untilEmpty();
    expect(server.contents()).toEqual([['plan.pdf']]);
  });

  test('a file that the server refuses holds nobody up, and can be deleted', async () => {
    const server = createServer();
    await signIn({
      ...server.routes,
      [server.complete('f1')]: () => problem(415, { code: 'attachment.type_mismatch' }),
    });
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [pdf()]);
    await engine.send('c1', 'Next');
    await until(() => {
      expect(server.contents()).toEqual([['Next']]);
    });
    const [refused] = await engine.store.pending_messages.toArray();
    expect(refused).toMatchObject({
      isRefused: true,
      problem: { code: 'attachment.type_mismatch' },
    });
    await engine.discard(refused?.client_msg_id ?? '');
    expect(await isEmpty(engine.store)).toBe(true);
  });

  test('a picture that the processing has refused before it was sent says so', async () => {
    const server = createServer();
    await signIn({
      ...server.routes,
      [server.complete('f1')]: () => Response.json({ id: 'f1', status: 'rejected' }),
    });
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [photo()]);
    await until(async () => {
      const [refused] = await engine.store.pending_messages.toArray();
      expect(refused).toMatchObject({ isRefused: true, problem: { code: 'attachment.rejected' } });
    });
  });

  test('cancelled in another tab: the upload ends, nothing is sent, and the next one goes on', async () => {
    const server = createServer();
    await signIn(server.routes);
    FakeUpload.answer = null;
    const [uploading, other] = [openTab(), openTab()];
    await uploading.engine.loadInbox();
    const [key = ''] = await uploading.engine.send('c1', '', [pdf()]);
    await until(() => {
      expect(FakeUpload.all).toHaveLength(1);
    });
    await uploading.engine.send('c1', 'Next');
    await other.engine.discard(key);
    await until(() => {
      expect(FakeUpload.last.isAborted).toBe(true);
    });
    await untilEmpty();
    expect(server.contents()).toEqual([['Next']]);
  });

  test('cancelled while the file is being looked at: its message is not sent', async () => {
    const server = createServer();
    let answer: () => void = () => undefined;
    const sent = await signIn({
      ...server.routes,
      [server.complete('f1')]: () =>
        new Promise((resolve) => {
          answer = () => {
            resolve(Response.json({ id: 'f1', status: 'uploaded' }));
          };
        }),
    });
    const { engine } = openTab();
    await engine.loadInbox();
    const [key = ''] = await engine.send('c1', '', [pdf()]);
    await until(() => {
      expect(countOf(sent, server.complete('f1'))).toBe(1);
    });
    await engine.discard(key);
    answer();
    await engine.send('c1', 'Next');
    await untilEmpty();
    expect(server.contents()).toEqual([['Next']]);
  });

  test('cancelled in the moment before its message is sent: it is not sent', async () => {
    const server = createServer();
    const sent = await signIn(server.routes);
    const { engine } = openTab();
    await engine.loadInbox();
    const { store } = engine;
    const change = store.changePending.bind(store);
    vi.spyOn(store, 'changePending').mockImplementation(async (order, next) => {
      const [waiting] = await store.pending_messages.toArray();
      if (waiting?.file?.id !== undefined) await engine.discard(waiting.client_msg_id);
      return change(order, next);
    });
    await engine.send('c1', '', [pdf()]);
    await untilEmpty();
    expect(countOf(sent, server.complete('f1'))).toBe(1);
    expect(countOf(sent, SEND)).toBe(0);
  });

  test('a file that waited so long that the server has deleted it is uploaded again', async () => {
    const server = createServer();
    const sent = await signIn({
      ...server.routes,
      [SEND]: (request, body) =>
        JSON.stringify(body).includes('"f1"')
          ? problem(400, {
              code: 'validation_error',
              errors: [{ pointer: '/content/0/attachment_id', code: 'not_found', detail: '' }],
            })
          : (server.routes[SEND]?.(request, body) ?? Response.error()),
    });
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [pdf()]);
    await untilEmpty();
    expect(countOf(sent, SEND)).toBe(2);
    expect(server.stored[0]?.content).toEqual([{ type: 'attachment', attachment_id: 'f2' }]);
  });

  const refusing =
    (
      server: ReturnType<typeof createServer>,
      isRefused: (body: string) => boolean,
    ): Routes[string] =>
    (request, body) =>
      isRefused(JSON.stringify(body))
        ? problem(400, {
            code: 'validation_error',
            errors: [{ pointer: '/content/0/attachment_id', code: 'not_found', detail: '' }],
          })
        : (server.routes[SEND]?.(request, body) ?? Response.error());

  test('a server that never finds the file gets it three times, and then the user decides', async () => {
    const server = createServer();
    await signIn({
      ...server.routes,
      [SEND]: refusing(server, (body) => body.includes('attachment')),
    });
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [pdf()]);
    await engine.send('c1', 'Next');
    await until(() => {
      expect(server.contents()).toEqual([['Next']]);
    });
    expect(server.files).toHaveLength(3);
    const [refused] = await engine.store.pending_messages.toArray();
    expect(refused).toMatchObject({ isRefused: true, problem: { code: 'upload.refused' } });
  });

  test('cancelled during the second upload: the file is not sent', async () => {
    const server = createServer();
    await signIn({ ...server.routes, [SEND]: refusing(server, (body) => body.includes('"f1"')) });
    const { engine } = openTab();
    await engine.loadInbox();
    FakeUpload.answer = null;
    const [key = ''] = await engine.send('c1', '', [pdf()]);
    await until(() => {
      expect(FakeUpload.all).toHaveLength(1);
    });
    FakeUpload.last.end(204);
    await until(() => {
      expect(FakeUpload.all).toHaveLength(2);
    });
    await engine.discard(key);
    await untilEmpty();
    expect(FakeUpload.last.isAborted).toBe(true);
    expect(server.stored).toHaveLength(0);
  });

  test('a lost network before does not count when the storage refuses a form once', async () => {
    const server = createServer();
    await signIn(server.routes);
    FakeUpload.answer = null;
    const { engine } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [pdf()]);
    for (const [index, answer] of (['lost', 'lost', 'lost', 403, 204] as const).entries()) {
      await until(() => {
        expect(FakeUpload.all).toHaveLength(index + 1);
      });
      FakeUpload.last.end(answer);
    }
    await untilEmpty();
    expect(server.contents()).toEqual([['plan.pdf']]);
  });

  test('what is found out about a picture later does not bring back an earlier state', async () => {
    const server = createServer();
    await signIn(server.routes);
    FakeUpload.answer = null;
    const { engine } = openTab();
    await engine.loadInbox();
    const unknown = { ...pdf('lake.jpg'), mime: 'image/jpeg' };
    const [key = ''] = await engine.send('c1', '', [unknown]);
    await until(() => {
      expect(FakeUpload.all).toHaveLength(1);
    });
    await engine.addPreview(key, { width: 600, height: 400, image: blob('small') });
    const [waiting] = await engine.store.pending_messages.toArray();
    expect(waiting?.file).toMatchObject({ width: 600, height: 400 });
    FakeUpload.last.end(204);
    await untilEmpty();
    await engine.addPreview(key, { width: 600, height: 400, image: blob('small') });
    expect(await isEmpty(engine.store)).toBe(true);
  });

  test('all of it is stored or nothing, also when the disk is full', async () => {
    const server = createServer();
    await signIn(server.routes);
    const { engine } = openTab();
    vi.spyOn(engine.store.pending_messages, 'bulkAdd').mockRejectedValueOnce(
      new DOMException('Full', 'QuotaExceededError'),
    );
    await expect(engine.send('c1', 'Text', [pdf(), pdf()])).rejects.toThrow();
    expect(await isEmpty(engine.store)).toBe(true);
  });

  test('nothing of a file stays after signing out, or when nobody has access any more', async () => {
    const server = createServer();
    await signIn(server.routes);
    FakeUpload.answer = null;
    const { engine, close } = openTab();
    await engine.loadInbox();
    await engine.send('c1', '', [pdf()]);
    await until(() => {
      expect(FakeUpload.all).toHaveLength(1);
    });
    expect(await engine.store.pending_files.count()).toBe(1);
    await engine.store.forget('c1');
    expect(await isEmpty(engine.store)).toBe(true);

    await engine.send('c1', '', [pdf()]);
    close();
    await deleteStores();
    expect(await isEmpty()).toBe(true);
  });
});
