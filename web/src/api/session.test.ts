import { afterEach, beforeEach, expect, test, vi } from 'vitest';
import {
  answerWith,
  DEVICE,
  noContent,
  problem,
  sessionEnded,
  signedIn,
  type SentRequest,
} from '../test/server';
import { withoutTurns } from '../test/tabs';
import { deviceName } from './device';
import { createSession } from './session';

const realTimeout = setTimeout; // Kept before the tests replace it.
const moment = () => new Promise((resolve) => realTimeout(resolve, 5));
const offline = () => new TypeError('Failed to fetch');
const credentials = { email: 'anh@example.com', password: 'a long sentence 1' };
const paths = (sent: SentRequest[]) => sent.map(({ path }) => path.replace('/v1/auth/', ''));

/** Two instances share lock, channel and storage, as two tabs do. */
const stops: (() => void)[] = [];
function openTab() {
  const tab = createSession();
  const stop = tab.start();
  stops.push(stop);
  return { ...tab, close: stop };
}

/** Lets everything happen that is due within the time, also messages between tabs, which use real timers. */
async function pass(milliseconds = 0) {
  await vi.advanceTimersByTimeAsync(milliseconds);
  await moment();
  await vi.advanceTimersByTimeAsync(0);
}

function look(visibility: 'visible' | 'hidden') {
  vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(visibility);
  document.dispatchEvent(new Event('visibilitychange'));
}

beforeEach(() => {
  vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
  vi.spyOn(Math, 'random').mockReturnValue(1);
});
afterEach(() => {
  for (const stop of stops.splice(0)) stop();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

test('restores the session after a reload', async () => {
  const sent = answerWith(signedIn());
  const tab = openTab();
  expect(tab.current()).toEqual({ status: 'restoring' });
  await pass();
  expect(tab.current()).toMatchObject({ status: 'signedIn', user: { display_name: 'Ngọc Ánh' } });
  expect(paths(sent)).toEqual(['refresh']);
});

test('without a session it is signed out, and nothing has ended', async () => {
  answerWith(sessionEnded());
  const tab = openTab();
  await pass();
  expect(tab.current()).toEqual({ status: 'signedOut', ended: false });
});

test.each([
  ['Web Locks', withoutTurns],
  ['BroadcastChannel', () => vi.stubGlobal('BroadcastChannel', undefined)],
])('without %s somebody can sign in, stay and sign out', async (_, take) => {
  take();
  const sent = answerWith(sessionEnded(), signedIn(), signedIn(), noContent());
  const tab = openTab();
  await pass();
  expect(await tab.signIn(credentials)).toBeNull();
  // One after the other also here.
  await Promise.all([tab.refresh(), tab.refresh()]);
  expect(await tab.signOut()).toBeNull();
  expect(tab.current()).toEqual({ status: 'signedOut', ended: false });
  expect(paths(sent)).toEqual(['refresh', 'login', 'refresh', 'logout']);
});

test('replaces the access token before it expires', async () => {
  const sent = answerWith(signedIn());
  openTab();
  await pass();
  await pass(269_000);
  expect(sent).toHaveLength(1);
  await pass(1_000);
  expect(sent).toHaveLength(2);
});

test('a tab in the background refreshes when somebody looks at it again', async () => {
  const sent = answerWith(signedIn());
  openTab();
  await pass();
  look('hidden');
  await pass(600_000);
  expect(sent).toHaveLength(1);
  look('visible');
  await pass();
  expect(sent).toHaveLength(2);
});

test('a lost answer is asked for again within the grace of the server, also in the background', async () => {
  const sent = answerWith(signedIn(), offline(), signedIn('Later'));
  const tab = openTab();
  await pass();
  await pass(270_000);
  look('hidden');
  expect(sent).toHaveLength(2);
  expect(tab.current().status).toBe('signedIn');
  await pass(1_000);
  expect(tab.current()).toMatchObject({ status: 'signedIn', user: { display_name: 'Later' } });
});

test.each([
  ['no network', offline],
  ['an error of the server', () => problem(503, { code: 'unavailable' })],
  ['a refused origin', () => problem(403, { code: 'origin_not_allowed' })],
  ['a page of something in between', () => new Response('<h1>Welcome to this hotel</h1>')],
])('%s is not a sign-out, and the pauses grow', async (_, answer) => {
  const sent = answerWith(signedIn(), answer());
  const tab = openTab();
  await pass();
  await pass(270_000);
  await pass(1_000);
  await pass(2_000);
  await pass(4_000);
  expect(sent).toHaveLength(5);
  await pass(7_000);
  expect(sent).toHaveLength(5);
  expect(tab.current().status).toBe('signedIn');
});

test('tries again at once when the network is back', async () => {
  const sent = answerWith(offline(), offline(), offline(), offline(), signedIn());
  const tab = openTab();
  await pass();
  expect(tab.current().status).toBe('unreachable');
  await pass(1_000);
  await pass(2_000);
  await pass(4_000);
  dispatchEvent(new Event('online'));
  await pass();
  expect(sent).toHaveLength(5);
  expect(tab.current().status).toBe('signedIn');
});

test('a session that ended elsewhere is noticed at the next refresh', async () => {
  answerWith(signedIn(), sessionEnded());
  const tab = openTab();
  await pass();
  await pass(270_000);
  expect(tab.current()).toEqual({ status: 'signedOut', ended: true });
});

test('never two requests at once in three tabs', async () => {
  let running = 0;
  let most = 0;
  let count = 0;
  vi.stubGlobal('fetch', async () => {
    count++;
    most = Math.max(most, ++running);
    await moment();
    running--;
    return signedIn();
  });
  const tabs = [openTab(), openTab(), openTab()];
  while (tabs.some((tab) => tab.current().status !== 'signedIn')) await pass();
  expect([count, most]).toEqual([3, 1]);
});

test('signing out in one tab signs the others out, without a request of theirs', async () => {
  const sent = answerWith(signedIn(), signedIn(), noContent());
  const [first, second] = [openTab(), openTab()];
  await pass();
  expect(await first.signOut()).toBeNull();
  await pass();
  for (const tab of [first, second]) {
    expect(tab.current()).toEqual({ status: 'signedOut', ended: false });
  }
  await pass(600_000);
  expect(paths(sent)).toEqual(['refresh', 'refresh', 'logout']);
});

test('signing in with another account in one tab changes the others', async () => {
  const sent = answerWith(signedIn('First'), signedIn('First'), noContent(), signedIn('Second'));
  const [first, second] = [openTab(), openTab()];
  await pass();
  await first.signIn(credentials);
  await pass();
  // The first account must not stay signed in on the server, where nobody could end it from here.
  expect(paths(sent)).toEqual(['refresh', 'refresh', 'logout', 'login', 'refresh']);
  expect(second.current()).toMatchObject({ status: 'signedIn', user: { display_name: 'Second' } });
});

test('another account does not replace a session that could not be ended', async () => {
  const sent = answerWith(signedIn('First'), offline());
  const tab = openTab();
  await pass();
  expect(await tab.signIn(credentials)).toEqual({ code: 'network' });
  expect(paths(sent)).toEqual(['refresh', 'logout']);
  expect(tab.current()).toMatchObject({ status: 'signedIn', user: { display_name: 'First' } });
});

test('a sign-out without an answer keeps the session', async () => {
  answerWith(signedIn(), offline());
  const tab = openTab();
  await pass();
  expect(await tab.signOut()).toEqual({ code: 'network' });
  expect(tab.current().status).toBe('signedIn');
});

test('sends the device of the last sign-in, also after signing out', async () => {
  const sent = answerWith(sessionEnded(), signedIn(), noContent(), signedIn());
  const tab = openTab();
  await pass();
  await tab.signIn(credentials);
  await tab.signOut();
  await tab.signIn(credentials);
  const devices = sent.flatMap(
    ({ body }) => (body as { device: { id?: string } } | undefined)?.device ?? [],
  );
  expect(devices.map(({ id }) => id)).toEqual([undefined, DEVICE]);
});

test('a stored device that is not an ID is not sent', async () => {
  localStorage.setItem('chat-core.device', 'x');
  const sent = answerWith(signedIn());
  await openTab().signIn(credentials);
  expect(sent.at(-1)?.body).toEqual({ ...credentials, device: { name: deviceName() } });
});

test('the access token is stored nowhere and not told to other tabs', async () => {
  const messages: unknown[] = [];
  const channel = new BroadcastChannel('chat-core.session');
  channel.onmessage = ({ data }) => messages.push(data);
  answerWith(sessionEnded(), signedIn());
  const tab = openTab();
  await tab.signIn(credentials);
  await pass();
  channel.close();

  const kept = [
    Object.entries(localStorage),
    Object.entries(sessionStorage),
    location.href,
    history.state,
    messages,
  ];
  expect(JSON.stringify([kept, tab.current()])).not.toContain('access-token');
  expect(messages).toEqual(['signed-in']);
});

test.each([
  ['Windows NT 10.0; Win64; x64) Chrome/143.0 Safari/537.36 Edg/143.0', 'Edge on Windows'],
  ['X11; Linux x86_64; rv:146.0) Gecko/20100101 Firefox/146.0', 'Firefox on Linux'],
  ['Linux; Android 16; K) Chrome/143.0 Mobile Safari/537.36', 'Chrome on Android'],
  ['iPhone; CPU iPhone OS 26_1 like Mac OS X) Version/26.1 Safari/604.1', 'Safari on iOS'],
  ['curl/8', 'Browser'],
])('%s is called %s', (userAgent, name) => {
  expect(deviceName(userAgent)).toBe(name);
});
