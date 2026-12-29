import { vi } from 'vitest';

export interface SentRequest {
  path: string;
  body?: unknown;
}

/** Replaces the network. Every request takes the next answer; the last one repeats. An Error means no connection.
 * The conversation list, which opens after signing in, is empty and does not count. */
export function answerWith(...answers: (Response | Error)[]) {
  const sent: SentRequest[] = [];
  vi.stubGlobal('fetch', async (request: Request) => {
    if (request.url.includes('/v1/sync/inbox')) return Response.json({ items: [] });
    if (request.url.includes('/v1/realtime/tickets')) {
      return problem(503, { code: 'realtime.unavailable' });
    }
    const text = await request.text();
    sent.push({
      path: new URL(request.url).pathname,
      ...(text !== '' && { body: JSON.parse(text) as unknown }),
    });
    const answer = answers.length > 1 ? answers.shift() : answers[0];
    if (answer === undefined || answer instanceof Error) {
      throw answer ?? new Error('No answer prepared');
    }
    return answer.clone();
  });
  return sent;
}

export const accepted = () => new Response(null, { status: 202 });
export const noContent = () => new Response(null, { status: 204 });

export const problem = (status: number, body: object) =>
  new Response(JSON.stringify({ type: '/problems/x', title: 'Raw title', status, ...body }), {
    status,
    headers: { 'Content-Type': 'application/problem+json' },
  });

export const fieldProblem = (pointer: string, code: string) =>
  problem(400, { code: 'validation_error', errors: [{ pointer, code, detail: 'Raw detail' }] });

export const linkWorks = () => Response.json({ email: 'anh@example.com' });

/** A session of the server, as after signing in or refreshing. */
export const signedIn = (name = 'Ngọc Ánh', expiresIn = 300) =>
  Response.json({
    access_token: 'access-token',
    token_type: 'Bearer',
    expires_in: expiresIn,
    session_id: '0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e5f',
    device_id: DEVICE,
    user: { id: ME, status: 'active', display_name: name, username: 'ngocanh' },
  });
export const ME = '0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e60';
export const DEVICE = '0193b0e4-7c1a-7d32-9f0e-2a5b1c3d4e61';
export const sessionEnded = () => problem(401, { code: 'auth.session_ended' });

type Route = (request: Request, body: unknown) => Response | Promise<Response>;

export const TICKET = 'POST /v1/realtime/tickets';
const MESSAGES = /^GET \/v1\/conversations\/[^/]+\/messages$/;
const RECEIPTS = /^GET \/v1\/conversations\/[^/]+\/receipts$/;
const REPORT = /^POST \/v1\/conversations\/[^/]+\/read$/;

/**
 * Replaces the network with one function per route, such as `GET /v1/sync/inbox`. The last one given counts. Messages
 * that a test does not prepare are an empty page, nobody has received or read anything, and there is no WebSocket; none of
 * these counts.
 */
export function serve(routes: Record<string, Route>) {
  const sent: { route: string; token: string | null; query: string; body: unknown }[] = [];
  vi.stubGlobal('fetch', async (request: Request) => {
    request.signal.throwIfAborted();
    const { pathname, search } = new URL(request.url);
    const route = `${request.method} ${pathname}`;
    if (routes[route] === undefined && MESSAGES.test(route)) {
      return Response.json({ items: [], has_more_before: false, has_more_after: false });
    }
    if (routes[route] === undefined && RECEIPTS.test(route)) return Response.json({ items: [] });
    if (routes[route] === undefined && REPORT.test(route)) return accepted();
    if (routes[route] === undefined && route === TICKET) {
      return problem(503, { code: 'realtime.unavailable' });
    }
    const text = await request.text();
    const body: unknown = text === '' ? undefined : JSON.parse(text);
    const token = request.headers.get('Authorization');
    sent.push({ route, token, query: search, body });
    const answer = routes[route];
    if (answer === undefined) throw new Error(`No answer prepared for ${route}`);
    return answer(request, body);
  });
  return sent;
}

/** The access token is missing, has expired or belongs to a session that has ended: the server does not say which. */
export const unauthorized = () => problem(401, { code: 'unauthorized' });
