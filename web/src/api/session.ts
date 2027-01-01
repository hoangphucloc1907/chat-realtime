import { api } from './client';
import { deviceName, rememberDevice, rememberedDevice } from './device';
import type { Schema } from './generated/contract';
import { problemIn, settle, type Problem } from './problem';
import { openChannel, withLock } from '../shared/tabs';

export type SessionState =
  /** The page has just been opened, and the server has not said yet whether there is a session. */
  | { status: 'restoring' }
  /** The same, but the server cannot be reached. Tries again by itself. */
  | { status: 'unreachable' }
  /** `ended`: the server ended the session that this tab had, so the user is told why they see the sign-in page. */
  | { status: 'signedOut'; ended: boolean }
  | { status: 'signedIn'; user: Schema<'Me'> };

/** One name for all tabs: of the lock and of the channel. */
const NAME = 'chat-core.session';
type News = 'signed-in' | 'signed-out' | 'changed';

/**
 * ASSUMPTION. A refresh token that was replaced is accepted for 10 s more (ADR-0030). If the answer with the new one is
 * lost, the next attempt must arrive before that: at most 6 s of waiting and 1 s of pause.
 */
const REFRESH_TIMEOUT = 6_000;
const FIRST_RETRY = 1_000;
const LONGEST_RETRY = 60_000;
/** Longer than the server lets a sign-in wait for its turn (2 s, F01). */
const TIMEOUT = 20_000;
/** The access token is replaced this long before it expires. */
const MARGIN = 30_000;

/**
 * The session of this browser, shared by all its tabs through one cookie that scripts cannot read (ADR-0013). The access
 * token is only in this closure: never in storage, in the address, in a message to another tab or in a log.
 *
 * Every request that changes the cookie holds one lock across all tabs until its answer is here. So no second refresh
 * starts while an answer is pending (ADR-0030), and a late cookie of a refresh cannot replace the one of a new sign-in.
 * Each request has a time limit, so the lock is always given back; it is never stolen.
 */
export function createSession() {
  let state: SessionState = { status: 'restoring' };
  let accessToken: string | null = null;
  let failures = 0;
  let due = Infinity;
  let timer: ReturnType<typeof setTimeout> | undefined;
  let refreshing: Promise<void> | null = null;
  let tabs: BroadcastChannel | null = null;
  const listeners = new Set<() => void>();

  function change(next: SessionState) {
    state = next;
    for (const listener of listeners) listener();
  }

  function refreshIn(milliseconds: number) {
    clearTimeout(timer);
    due = Date.now() + milliseconds;
    timer = setTimeout(() => {
      due = 0; // The clock may say that it is a moment too early.
      refreshIfDue();
    }, milliseconds);
  }

  function refreshIfDue() {
    // A tab in the background waits until somebody looks at it, except after a failure: a lost answer has to be asked
    // for again within seconds.
    if (Date.now() >= due && (failures > 0 || document.visibilityState === 'visible')) {
      void refresh();
    }
  }

  function refreshIfFailed() {
    if (failures > 0) void refresh();
  }

  function enter(token: Schema<'TokenResponse'>) {
    accessToken = token.access_token;
    failures = 0;
    refreshIn(Math.max(token.expires_in * 1000 - MARGIN, FIRST_RETRY));
    change({ status: 'signedIn', user: token.user });
  }

  function leave(ended: boolean) {
    accessToken = null;
    failures = 0;
    due = Infinity;
    clearTimeout(timer);
    change({ status: 'signedOut', ended });
  }

  function refresh(): Promise<void> {
    refreshing ??= withLock(NAME, async () => {
      const answer = await settle(
        api.POST('/v1/auth/refresh', { signal: AbortSignal.timeout(REFRESH_TIMEOUT) }),
      );
      if (hasToken(answer?.data)) {
        enter(answer.data);
      } else if (answer?.response.status === 401) {
        // Another tab may have signed out in the meantime; then nothing ended unexpectedly.
        if (state.status !== 'signedOut') leave(state.status === 'signedIn');
      } else {
        // No network, or the server has a problem: neither says anything about the session.
        failures++;
        const pause = Math.min(FIRST_RETRY * 2 ** (failures - 1), LONGEST_RETRY);
        refreshIn(pause * (0.5 + Math.random() / 2));
        if (state.status === 'restoring') change({ status: 'unreachable' });
      }
    }).finally(() => {
      refreshing = null;
    });
    return refreshing;
  }

  const signIn = (credentials: { email: string; password: string }): Promise<Problem | null> =>
    withLock(NAME, async () => {
      if (state.status !== 'signedOut') {
        // The new cookie replaces the old one, and then nobody could end the old session from here.
        const problem = await endSession();
        if (problem !== null) return problem;
      }
      const id = rememberedDevice();
      const device = { name: deviceName(), ...(id !== undefined && { id }) };
      const answer = await settle(
        api.POST('/v1/auth/login', {
          body: { ...credentials, device },
          signal: AbortSignal.timeout(TIMEOUT),
        }),
      );
      if (!hasToken(answer?.data)) {
        // 404: the flag is off. The general text for it is the one of the registration.
        if (answer?.response.status === 404) return { code: 'sign_in.closed' };
        return problemIn(answer) ?? { code: 'unknown' };
      }
      if (answer.data.device_id !== undefined) rememberDevice(answer.data.device_id);
      enter(answer.data);
      tell('signed-in');
      return null;
    });

  /** The user stays signed in when this fails: only the server can delete the cookie. */
  const signOut = (): Promise<Problem | null> => withLock(NAME, endSession);

  /** Only with the lock. */
  async function endSession(): Promise<Problem | null> {
    const headers = accessToken === null ? {} : { Authorization: `Bearer ${accessToken}` };
    const problem = problemIn(
      await settle(api.POST('/v1/auth/logout', { headers, signal: AbortSignal.timeout(TIMEOUT) })),
    );
    if (problem === null) {
      leave(false);
      tell('signed-out');
    }
    return problem;
  }

  /**
   * Sends a request with the access token. The token may have expired although the timer above replaces it in time, for
   * example while the computer was asleep. Then one refresh serves all requests that are waiting, and each is sent once
   * more. That is safe for every request: the server has refused the first one before doing anything.
   */
  async function send(request: Request): Promise<Response> {
    const token = accessToken;
    const user = userId();
    if (token === null) throw new Error('Nobody is signed in');
    const again = request.clone();
    const answer = await fetch(withToken(request, token));
    if (!(await isUnauthorized(answer))) return answer;

    if (accessToken === token) await refresh();
    const newToken = currentToken();
    // No session, no answer, or by now the session of somebody else, who did not ask for this.
    if (newToken === null || newToken === token || userId() !== user) return answer;
    return fetch(withToken(again, newToken));
  }

  /** What the server has stored about the user. The other tabs ask for it. */
  function update(user: Schema<'Me'>) {
    if (userId() !== user.id) return;
    change({ status: 'signedIn', user });
    tell('changed');
  }

  const currentToken = () => accessToken;
  const userId = () => (state.status === 'signedIn' ? state.user.id : null);

  function tell(news: News) {
    tabs?.postMessage(news);
  }

  /** Asks the server for the session and keeps it alive. Returns how to stop. */
  function start() {
    tabs = openChannel(NAME);
    tabs?.addEventListener('message', ({ data }: MessageEvent<News>) => {
      if (data === 'signed-out') leave(false);
      // It may be another account, and the cookie is the one of that account now.
      else void refresh();
    });
    document.addEventListener('visibilitychange', refreshIfDue);
    addEventListener('online', refreshIfFailed);
    void refresh();

    return () => {
      tabs?.close();
      tabs = null;
      document.removeEventListener('visibilitychange', refreshIfDue);
      removeEventListener('online', refreshIfFailed);
      leave(false);
      change({ status: 'restoring' });
    };
  }

  return {
    start,
    refresh,
    signIn,
    signOut,
    send,
    update,
    current: () => state,
    subscribe: (listener: () => void) => {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
  };
}

function withToken(request: Request, token: string) {
  request.headers.set('Authorization', `Bearer ${token}`);
  return request;
}

/** Only this code speaks about the token. `auth.invalid_credentials` is a wrong password in a request that has one. */
async function isUnauthorized(answer: Response) {
  if (answer.status !== 401) return false;
  const body = (await answer
    .clone()
    .json()
    .catch(() => null)) as Partial<Schema<'Problem'>> | null;
  return body?.code === 'unauthorized';
}

/** Something in between may answer 200 with a page of its own. */
function hasToken(body: unknown): body is Schema<'TokenResponse'> {
  const data = body as Partial<Schema<'TokenResponse'>> | null | undefined;
  return typeof data?.access_token === 'string' && typeof data.user === 'object';
}

export const session = createSession();
