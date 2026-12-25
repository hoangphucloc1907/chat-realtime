import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import { problem, serve, sessionEnded, signedIn, unauthorized } from '../test/server';
import { createSession } from './session';

const REFRESH = 'POST /v1/auth/refresh';
const READ = 'GET /v1/things';
const WRITE = 'POST /v1/things';
const read = () => new Request('http://localhost/v1/things');
const write = () =>
  new Request('http://localhost/v1/things', { method: 'POST', body: '{"text":"Chào"}' });

/** A session whose tokens are "first", "second" and so on. The server accepts only the newest one. */
async function open(options: { user?: string; refresh?: () => Response } = {}) {
  let issued = 0;
  const names = ['first', 'second', 'third'];
  const refresh = async () => {
    issued++;
    const token = (await signedIn('Ánh').json()) as { user: object };
    return Response.json({
      ...token,
      access_token: names[issued - 1],
      user: { ...token.user, ...(issued > 1 && options.user && { id: options.user }) },
    });
  };
  const accepts = (request: Request) =>
    request.headers.get('Authorization') === `Bearer ${names[issued - 1] ?? ''}`
      ? Response.json({ ok: true })
      : unauthorized();
  const session = createSession();
  serve({ [REFRESH]: refresh });
  stops.push(session.start());
  await session.refresh();
  const sent = serve({ [REFRESH]: options.refresh ?? refresh, [READ]: accepts, [WRITE]: accepts });
  /** The time in which the token was good is over. */
  const expire = () => {
    names[0] = 'expired';
  };
  return { session, sent, expire };
}

const stops: (() => void)[] = [];
const routes = (sent: { route: string }[]) => sent.map(({ route }) => route);

beforeEach(() => {
  vi.spyOn(Math, 'random').mockReturnValue(1);
});
afterEach(() => {
  for (const stop of stops.splice(0)) stop();
  vi.restoreAllMocks();
});

test('every request carries the access token', async () => {
  const { session, sent } = await open();
  expect((await session.send(read())).status).toBe(200);
  expect(sent).toMatchObject([{ route: READ, token: 'Bearer first' }]);
});

describe('a 401 because the token has expired', () => {
  test('leads to one refresh for all requests and one repetition of each, with its body', async () => {
    const { session, sent, expire } = await open();
    expire();

    const answers = await Promise.all([
      session.send(write()),
      session.send(read()),
      session.send(read()),
    ]);

    expect(answers.map(({ status }) => status)).toEqual([200, 200, 200]);
    expect(routes(sent).filter((route) => route === REFRESH)).toHaveLength(1);
    expect(sent).toHaveLength(7);
    expect(sent.filter(({ route }) => route === WRITE)).toMatchObject([
      { token: 'Bearer first', body: { text: 'Chào' } },
      { token: 'Bearer second', body: { text: 'Chào' } },
    ]);
  });

  test('that arrives after somebody else has refreshed is repeated without another refresh', async () => {
    const { session } = await open();
    let answer: (response: Response) => void = () => undefined;
    const sent = serve({
      [REFRESH]: () =>
        signedIn()
          .json()
          .then((token: object) => Response.json({ ...token, access_token: 'second' })),
      [READ]: ({ headers }) =>
        headers.get('Authorization') === 'Bearer second'
          ? Response.json({})
          : new Promise((resolve) => {
              answer = resolve;
            }),
    });
    const request = session.send(read());
    await vi.waitFor(() => {
      expect(sent).toHaveLength(1);
    });
    await session.refresh();
    answer(unauthorized());

    expect((await request).status).toBe(200);
    expect(routes(sent)).toEqual([READ, REFRESH, READ]);
  });

  test('is repeated only once', async () => {
    const { session } = await open();
    const sent = serve({
      [REFRESH]: () =>
        signedIn()
          .json()
          .then((token: object) => Response.json({ ...token, access_token: 'second' })),
      [READ]: unauthorized,
    });
    expect((await session.send(read())).status).toBe(401);
    expect(routes(sent)).toEqual([READ, REFRESH, READ]);
  });

  test('signs out when the session has ended, and is not repeated', async () => {
    const { session, sent, expire } = await open({ refresh: sessionEnded });
    expire();
    expect((await session.send(read())).status).toBe(401);
    expect(routes(sent)).toEqual([READ, REFRESH]);
    expect(session.current()).toEqual({ status: 'signedOut', ended: true });
  });

  test('is no sign-out when the refresh gets no answer', async () => {
    const { session, sent, expire } = await open({
      refresh: () => problem(503, { code: 'unavailable' }),
    });
    expire();
    expect((await session.send(read())).status).toBe(401);
    expect(routes(sent)).toEqual([READ, REFRESH]);
    expect(session.current().status).toBe('signedIn');
  });

  test('is not repeated for somebody else who has signed in meanwhile', async () => {
    const { session, sent, expire } = await open({ user: 'somebody-else' });
    expire();
    expect((await session.send(write())).status).toBe(401);
    expect(routes(sent)).toEqual([WRITE, REFRESH]);
  });
});

test('a wrong password is no expired token: no refresh, no repetition', async () => {
  const { session } = await open();
  const sent = serve({ [WRITE]: () => problem(401, { code: 'auth.invalid_credentials' }) });
  const answer = await session.send(write());
  expect(await answer.json()).toMatchObject({ code: 'auth.invalid_credentials' });
  expect(routes(sent)).toEqual([WRITE]);
});

test('nothing is sent while nobody is signed in', async () => {
  const session = createSession();
  const sent = serve({});
  await expect(session.send(read())).rejects.toThrow();
  expect(sent).toEqual([]);
});
