import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import type { Schema } from '../api/generated/contract';
import { session } from '../api/session';
import { ME, noContent, problem, serve, sessionEnded, signedIn } from '../test/server';
import { forgetOpenedOnSignOut } from '../data/openedConversations';
import { App } from './App';

type Conversation = Schema<'ConversationSummary'>;
type Message = Schema<'Message'>;

const INBOX = 'GET /v1/sync/inbox';
const LOOKUP = 'GET /v1/users/lookup';
const DIRECT = 'POST /v1/conversations/direct';
const REFRESH = 'POST /v1/auth/refresh';
const id = (number: number) => `0193b0e4-7c1a-7d32-9f0e-${String(number).padStart(12, '0')}`;
const NOW = new Date('2026-12-23T10:30:00'); // A Wednesday, in the time zone of the browser.

const message = (text: string, more: Partial<Message> = {}): Message => ({
  id: id(900),
  conversation_id: id(1),
  seq: 1,
  mod_seq: 0,
  sender_id: id(501),
  type: 'text',
  status: 'completed',
  content: [{ type: 'text', text }],
  fallback: text,
  created_at: NOW.toISOString(),
  ...more,
});

function direct(number: number, name: string, last?: Message, at = NOW): Conversation {
  return {
    id: id(number),
    kind: 'direct',
    title: null,
    peer: {
      id: id(500 + number),
      kind: 'user',
      username: `user${String(number)}`,
      display_name: name,
    },
    status: 'active',
    head: { last_seq: last?.seq ?? 0, last_mod_seq: 0, membership_version: 1 },
    last_activity_at: at.toISOString(),
    member_count: 2,
    last_message: last ?? null,
    me: {
      role: 'member',
      member_type: 'user',
      joined_at_seq: 0,
      last_read_seq: 0,
      last_delivered_seq: 0,
      unread_count: 7,
      request_state: 'none',
    },
  };
}
const group = (number: number, title: string, last: Message): Conversation => ({
  ...direct(number, '', last),
  kind: 'group',
  title,
  peer: null,
  member_count: 5,
});
const page = (items: Conversation[], next: string | null = null) =>
  Response.json({ items, next_cursor: next });

const stops: (() => void)[] = [];
async function open(address: string, routes: Parameters<typeof serve>[0]) {
  serve({ [REFRESH]: () => signedIn() });
  stops.push(session.start(), forgetOpenedOnSignOut());
  await session.refresh();
  const sent = serve({ [REFRESH]: () => signedIn(), ...routes });
  history.replaceState(null, '', address);
  const view = render(<App />);
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime.bind(vi) });
  return { sent, user, view };
}

const list = () => screen.getByRole('navigation', { name: 'Conversations' });
const rows = () =>
  within(list())
    .queryAllByRole('link')
    .filter((link) => link.getAttribute('href')?.startsWith('/c/'));
const rowTexts = () => rows().map((row) => row.textContent);
const waitForRows = (count: number) =>
  waitFor(() => {
    expect(rows()).toHaveLength(count);
  });
const button = (name: string | RegExp) => screen.getByRole('button', { name });
const heading = (name: string) => screen.findByRole('heading', { level: 1, name });

function look(visibility: 'visible' | 'hidden') {
  vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(visibility);
  document.dispatchEvent(new Event('visibilitychange'));
}
const pass = (milliseconds: number) => act(() => vi.advanceTimersByTimeAsync(milliseconds));

beforeEach(() => {
  vi.useFakeTimers({
    toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'],
    shouldAdvanceTime: true,
  });
  vi.setSystemTime(NOW);
  localStorage.setItem('chat-core.locale', 'en');
});
afterEach(() => {
  for (const stop of stops.splice(0)) stop();
  vi.useRealTimers();
  vi.restoreAllMocks();
});

describe('the conversation list (FR-027)', () => {
  test('shows name, last message and time in the order of the server, without unread counts', async () => {
    await open('/', {
      [INBOX]: () =>
        page([
          direct(1, 'Quốc Huy', message('Ok để mình xem lại', { sender_id: ME })),
          direct(2, 'Mẹ', message('Cuối tuần con có về không?'), new Date('2026-12-22T23:59:00')),
          group(3, 'Đà Lạt', message('Mình hỏi thuê xe rồi')),
          direct(4, 'Khoa', message('Cảm ơn'), new Date('2026-12-21T08:00:00')),
          direct(5, 'Phương', message('Chào'), new Date('2025-02-03T08:00:00')),
        ]),
    });
    await waitForRows(5);

    expect(rowTexts()).toEqual([
      expect.stringMatching(/Quốc Huy.*10:30.*You: Ok để mình xem lại/),
      expect.stringMatching(/Mẹ.*Yesterday.*Cuối tuần con có về không\?/),
      // The names of the members of a group come with STORY-0204.
      expect.stringMatching(/Đà Lạt.*10:30.*A member: Mình hỏi thuê xe rồi/),
      expect.stringMatching(/Khoa.*Monday.*Cảm ơn/),
      expect.stringMatching(/Phương.*2025.*Chào/),
    ]);
    expect(list().textContent).not.toContain('7');
  });

  test.each([
    ['group_created', { actor_id: ME }, 'You created the group'],
    ['member_added', { actor_id: id(9), target_ids: [ME] }, 'A member added you to the group'],
    ['member_added', { actor_id: ME, target_ids: [id(9)] }, 'You added somebody to the group'],
    [
      'member_removed',
      { actor_id: id(9), target_ids: [ME] },
      'A member removed you from the group',
    ],
    ['member_left', { actor_id: id(9) }, 'A member left the group'],
    ['something_new', {}, 'Text of the server'],
  ])('writes the system message %s %j in the own language', async (event, block, text) => {
    const last = message('', {
      type: `system.${event}`,
      content: [{ type: 'system', event, ...block }],
      fallback: 'Text of the server',
    });
    await open('/', { [INBOX]: () => page([group(1, 'Đà Lạt', last)]) });
    await waitForRows(1);
    expect(rows()[0]?.textContent).toContain(text);
  });

  test('shows the fallback of an unknown type, and HTML as it was written', async () => {
    await open('/', {
      [INBOX]: () =>
        page([
          direct(
            1,
            'A',
            message('', { type: 'poll', content: [{ type: 'poll' }], fallback: 'Lunch?' }),
          ),
          direct(2, 'B', message('<script>alert(1)</script>')),
          direct(
            3,
            'C',
            message('', { content: null, fallback: null, deleted_at: NOW.toISOString() }),
          ),
        ]),
    });
    await waitForRows(3);
    expect(rowTexts()).toEqual([
      expect.stringContaining('Lunch?'),
      expect.stringContaining('<script>alert(1)</script>'),
      expect.stringContaining('This message was recalled'),
    ]);
  });

  test('a new 1-1 without messages is hidden, unless this user opened it in this browser', async () => {
    const pages = () => page([direct(1, 'Stranger'), direct(2, 'Friend')]);
    const { view } = await open('/', {
      [INBOX]: pages,
      [DIRECT]: () => Response.json(direct(2, 'Friend')),
    });
    await heading('Write to somebody first');
    expect(rows()).toHaveLength(0);

    view.unmount();
    for (const stop of stops.splice(0)) stop();
    localStorage.setItem(`chat-core.opened.${ME}`, JSON.stringify([id(2)]));
    localStorage.setItem('chat-core.opened.somebody-else', JSON.stringify([id(1)]));
    await open('/', { [INBOX]: pages });
    await waitForRows(1);
    expect(rows()[0]?.textContent).toContain('Friend');
  });

  test('more than one page is loaded on request, and stays loaded', async () => {
    const first = page([direct(1, 'One', message('1'))], 'cursor-2');
    const second = page([direct(1, 'One', message('1')), direct(2, 'Two', message('2'))]);
    const { sent, user } = await open('/', {
      [INBOX]: ({ url }) => (url.includes('cursor-2') ? second : first).clone(),
    });
    await waitForRows(1);
    await user.click(button('Show more'));
    await waitForRows(2);
    expect(screen.queryByRole('button', { name: 'Show more' })).toBeNull();

    await pass(15_000);
    expect(sent.map(({ query }) => query.includes('cursor'))).toEqual([false, true, false, true]);
    expect(rows()).toHaveLength(2);
  });
});

describe('the list stays current without a WebSocket', () => {
  test('it loads every 15 s and on focus, but not while nobody looks at the page', async () => {
    let name = 'Before';
    const { sent } = await open('/', { [INBOX]: () => page([direct(1, name, message('Hi'))]) });
    await waitForRows(1);
    expect(sent).toHaveLength(1);

    name = 'After';
    await pass(15_000);
    expect(sent).toHaveLength(2);
    expect(rows()[0]?.textContent).toContain('After');

    act(() => {
      look('hidden');
    });
    await pass(60_000);
    expect(sent).toHaveLength(2);

    act(() => {
      look('visible');
      window.dispatchEvent(new Event('focus'));
    });
    await pass(100);
    expect(sent).toHaveLength(3);
    await pass(15_000);
    expect(sent).toHaveLength(4);
  });

  test('a failed load keeps the list and says so, until the next one works', async () => {
    let works = true;
    await open('/', {
      [INBOX]: () => {
        if (!works) throw new TypeError('Failed to fetch');
        return page([direct(1, 'Mẹ', message('Hi'))]);
      },
    });
    await waitForRows(1);
    works = false;
    await pass(15_000);
    screen.getByText(/could not be updated/);
    expect(rows()).toHaveLength(1);
    works = true;
    await pass(15_000);
    expect(screen.queryByText(/could not be updated/)).toBeNull();
  });

  test('when the first load fails, the user can try again', async () => {
    let works = false;
    const { user } = await open('/', {
      [INBOX]: () => (works ? page([direct(1, 'Mẹ', message('Hi'))]) : problem(500, { code: 'x' })),
    });
    await screen.findByText(/could not be loaded/);
    works = true;
    await user.click(button('Try again'));
    await waitForRows(1);
  });

  test('nothing is loaded after signing out, and the opened conversations are forgotten', async () => {
    localStorage.setItem(`chat-core.opened.${ME}`, JSON.stringify([id(1)]));
    const { sent, user } = await open('/', {
      [INBOX]: () => page([direct(1, 'Mẹ')]),
      'POST /v1/auth/logout': noContent,
    });
    await waitForRows(1);
    await user.click(button('Sign out'));
    await heading('Sign in');
    const before = sent.length;
    await pass(60_000);
    expect(sent).toHaveLength(before);
    expect(localStorage.getItem(`chat-core.opened.${ME}`)).toBeNull();
  });
});

describe('first use: find somebody and open the 1-1 (FR-020, FR-021)', () => {
  const friend = direct(2, 'Minh Thư');

  test('finds the person, opens the conversation and keeps it in the list', async () => {
    let isOpen = false;
    const { sent, user } = await open('/', {
      [INBOX]: () => page(isOpen ? [friend] : []),
      [LOOKUP]: () => Response.json(friend.peer),
      [DIRECT]: () => {
        isOpen = true;
        return Response.json(friend, { status: 201 });
      },
    });
    await heading('Write to somebody first');
    screen.getByText('ngocanh');
    await user.type(screen.getByLabelText('Username'), ' @MinhThu ');
    await user.click(button('Find'));
    await screen.findByText('Minh Thư');
    expect(sent.at(-1)).toMatchObject({ route: LOOKUP, query: '?username=MinhThu' });

    await user.dblClick(button('Send a message'));
    await heading('Minh Thư');
    expect(location.pathname).toBe(`/c/${friend.id}`);
    expect(sent.filter(({ route }) => route === DIRECT)).toMatchObject([
      { token: 'Bearer access-token', body: { user_id: friend.peer?.id } },
    ]);
    await waitForRows(1);
    expect(rows()[0]?.getAttribute('aria-current')).toBe('page');
    expect(JSON.parse(localStorage.getItem(`chat-core.opened.${ME}`) ?? '')).toEqual([friend.id]);
  });

  test.each([
    ['nobody', problem(404, { code: 'not_found' }), 'Nobody has this username'],
    [
      'a name that is too long',
      problem(400, {
        code: 'validation_error',
        errors: [{ pointer: '/username', code: 'too_long' }],
      }),
      'Nobody has this username',
    ],
    [
      'oneself',
      Response.json({ id: ME, kind: 'user', display_name: 'Ngọc Ánh' }),
      'This is your own username',
    ],
    [
      'too many',
      problem(429, { code: 'rate_limited', retry_after_seconds: 20 }),
      'Wait 20 seconds',
    ],
  ])('says so when the answer is %s', async (_, answer, text) => {
    const { user } = await open('/new', { [INBOX]: () => page([]), [LOOKUP]: () => answer });
    await user.type(await screen.findByLabelText('Username'), 'minhthu');
    await user.click(button('Find'));
    await screen.findByText(new RegExp(text));
    expect(screen.queryByRole('button', { name: 'Send a message' })).toBeNull();
    const input = screen.getByLabelText<HTMLInputElement>('Username');
    expect(input.value).toBe('minhthu');
    // A screen reader reads the error with the input.
    expect(document.activeElement).toBe(input);
  });

  test('an empty name is not sent', async () => {
    const { sent, user } = await open('/new', { [INBOX]: () => page([]) });
    await user.type(await screen.findByLabelText('Username'), ' @ ');
    await user.click(button('Find'));
    screen.getByText('Enter a username.');
    expect(sent.map(({ route }) => route)).not.toContain(LOOKUP);
  });

  test('an old 1-1 further down stays open when the list loads again', async () => {
    const { user } = await open('/new', {
      [INBOX]: () => page([direct(1, 'One', message('1'))], 'cursor-2'),
      [LOOKUP]: () => Response.json(friend.peer),
      [DIRECT]: () => Response.json(friend),
    });
    await user.type(await screen.findByLabelText('Username'), 'minhthu');
    await user.click(button('Find'));
    await user.click(await screen.findByRole('button', { name: 'Send a message' }));
    const title = await heading('Minh Thư');
    await pass(31_000);
    expect(title.isConnected).toBe(true);
    expect(rowTexts()).toEqual([expect.stringContaining('One')]);
  });

  test('opening one after the first load has failed loads the whole list', async () => {
    let works = false;
    const { user } = await open('/new', {
      [INBOX]: () => {
        if (!works) throw new TypeError('Failed to fetch');
        return page([friend, direct(1, 'One', message('1'))]);
      },
      [LOOKUP]: () => Response.json(friend.peer),
      [DIRECT]: () => Response.json(friend),
    });
    await screen.findByText(/could not be loaded/);
    works = true;
    await user.type(screen.getByLabelText('Username'), 'minhthu');
    await user.click(button('Find'));
    await user.click(await screen.findByRole('button', { name: 'Send a message' }));
    await waitForRows(2);
  });
});

describe('on a phone, where the list and the conversation are not side by side', () => {
  test('the list has the heading, the title of the tab and the focus', async () => {
    const matchMedia = window.matchMedia.bind(window);
    vi.spyOn(window, 'matchMedia').mockImplementation((query) =>
      query.includes('width') ? matchMedia('not all') : matchMedia(query),
    );
    const { user } = await open(`/c/${id(1)}`, {
      [INBOX]: () => page([direct(1, 'One', message('1'))]),
    });
    await heading('One');
    await user.click(screen.getByRole('link', { name: 'Back to the list' }));
    expect(document.activeElement).toBe(await heading('Conversations'));
    expect(document.title).toBe('Conversations · chat-core');
    expect(screen.getAllByRole('heading')).toHaveLength(1);
  });
});

describe('the address of a conversation', () => {
  test('says when it could not be loaded, and can be tried again', async () => {
    let works = false;
    const { user } = await open(`/c/${id(1)}`, {
      [INBOX]: () => (works ? page([direct(1, 'One', message('1'))]) : problem(500, { code: 'x' })),
    });
    const pane = within(await screen.findByRole('main'));
    await pane.findByText(/could not be loaded/);
    works = true;
    await user.click(pane.getByRole('button', { name: 'Try again' }));
    await heading('One');
  });

  test('one that is further down is looked for on the next pages', async () => {
    await open(`/c/${id(2)}`, {
      [INBOX]: ({ url }) =>
        url.includes('cursor-2')
          ? page([direct(2, 'Two', message('2'))])
          : page([direct(1, 'One', message('1'))], 'cursor-2'),
    });
    await heading('Two');
  });

  test('one that this user does not have says so', async () => {
    await open(`/c/${id(3)}`, { [INBOX]: () => page([direct(1, 'One', message('1'))]) });
    await heading('This conversation is not here');
  });
});

/** An answer that arrives when the test says so. */
function pending() {
  let answer: (response: Response) => void = () => undefined;
  const response = new Promise<Response>((resolve) => {
    answer = resolve;
  });
  return {
    response,
    answer: (value: Response) =>
      act(async () => {
        answer(value);
        await response;
      }),
  };
}
const OPENED = `chat-core.opened.${ME}`;
const LOGOUT = 'POST /v1/auth/logout';

describe('when something unexpected happens', () => {
  const broken = () => page([{ ...direct(1, 'Broken'), head: null } as unknown as Conversation]);

  test('an answer that cannot be read is a normal problem: the next poll works', async () => {
    let answer = () => page([direct(1, 'One', message('1'))]);
    await open('/', { [INBOX]: () => answer() });
    await waitForRows(1);
    answer = broken;
    await pass(15_000);
    screen.getByText(/could not be updated/);
    expect(rowTexts()).toEqual([expect.stringContaining('One')]);

    answer = () => page([direct(2, 'Two', message('2'))]);
    await pass(15_000);
    expect(screen.queryByText(/could not be updated/)).toBeNull();
    expect(rowTexts()).toEqual([expect.stringContaining('Two')]);
  });

  test('the same in the first load: "Try again" works', async () => {
    let answer = broken;
    const { user } = await open('/', { [INBOX]: () => answer() });
    await screen.findByText(/could not be loaded/);
    answer = () => page([direct(2, 'Two', message('2'))]);
    await user.click(button('Try again'));
    await waitForRows(1);
  });

  test('an older answer does not replace a newer one', async () => {
    const friend = direct(2, 'Minh Thư');
    const slow = pending();
    let inbox: () => Response | Promise<Response> = () => page([]);
    const { user } = await open('/new', {
      [INBOX]: () => inbox(),
      [LOOKUP]: () => Response.json(friend.peer),
      [DIRECT]: () => Response.json(friend, { status: 201 }),
    });
    await user.type(await screen.findByLabelText('Username'), 'minhthu');
    await user.click(button('Find'));
    await screen.findByText('Minh Thư');
    inbox = () => slow.response;
    await pass(15_000);
    inbox = () => page([friend]);
    await user.click(button('Send a message'));
    await heading('Minh Thư');
    await slow.answer(page([]));
    await pass(100);
    expect(rows()).toHaveLength(1);
  });
});

describe('what stays in the browser after signing out (FR-004)', () => {
  test('nothing of a 1-1 whose answer arrives later', async () => {
    const friend = direct(2, 'Minh Thư');
    const slow = pending();
    const { user } = await open('/new', {
      [INBOX]: () => page([]),
      [LOOKUP]: () => Response.json(friend.peer),
      [DIRECT]: () => slow.response,
      [LOGOUT]: noContent,
    });
    await user.type(await screen.findByLabelText('Username'), 'minhthu');
    await user.click(button('Find'));
    await user.click(await screen.findByRole('button', { name: 'Send a message' }));
    await user.click(button('Sign out'));
    await heading('Sign in');
    await slow.answer(Response.json(friend, { status: 201 }));
    await pass(100);
    expect(localStorage.getItem(OPENED)).toBeNull();
  });

  test('everything, when the sign-out failed or the session ended by itself', async () => {
    localStorage.setItem(OPENED, JSON.stringify([id(1)]));
    const { user } = await open('/', {
      [INBOX]: () => page([direct(1, 'Mẹ')]),
      [LOGOUT]: () => problem(503, { code: 'unavailable' }),
    });
    await waitForRows(1);
    await user.click(button('Sign out'));
    await screen.findByText(/You are still signed in/);
    expect(localStorage.getItem(OPENED)).not.toBeNull();

    serve({ [REFRESH]: sessionEnded });
    await act(() => session.refresh());
    await heading('Sign in');
    expect(localStorage.getItem(OPENED)).not.toBeNull();
  });

  test('nothing, also when another tab signed out', async () => {
    localStorage.setItem(OPENED, JSON.stringify([id(1)]));
    await open('/', { [INBOX]: () => page([direct(1, 'Mẹ')]) });
    await waitForRows(1);
    const otherTab = new BroadcastChannel('chat-core.session');
    otherTab.postMessage('signed-out');
    await heading('Sign in');
    otherTab.close();
    expect(localStorage.getItem(OPENED)).toBeNull();
  });
});

test('signing in as somebody else on the sign-in page also forgets what the first one opened', async () => {
  localStorage.setItem(OPENED, JSON.stringify([id(1)]));
  const other = (await signedIn('Somebody else').json()) as { user: object };
  const { user } = await open('/', {
    [INBOX]: () => page([]),
    [LOGOUT]: noContent,
    'POST /v1/auth/login': () => Response.json({ ...other, user: { ...other.user, id: id(77) } }),
  });
  await screen.findByRole('button', { name: 'Sign out' });
  // As after completing the registration of another account.
  act(() => {
    history.pushState({ usr: { accountReady: true }, key: 'x' }, '', '/sign-in');
    dispatchEvent(new PopStateEvent('popstate', { state: history.state as unknown }));
  });
  await user.type(await screen.findByLabelText('Email'), 'b@example.com');
  await user.type(screen.getByLabelText('Password'), 'a long sentence 1');
  await user.click(button('Sign in'));
  await screen.findByText('Somebody else');
  expect(localStorage.getItem(OPENED)).toBeNull();
});

test('another account sees nothing of the first one', async () => {
  await open(`/c/${id(1)}`, { [INBOX]: () => page([direct(1, 'Secret', message('Hi'))]) });
  await heading('Secret');
  const other = (await signedIn('Somebody else').json()) as { user: object };
  serve({
    [REFRESH]: () => Response.json({ ...other, user: { ...other.user, id: id(77) } }),
    [INBOX]: () => pending().response,
  });
  await act(() => session.refresh());
  screen.getByText('Somebody else');
  expect(document.body.textContent).not.toContain('Secret');
});

test('after a night without a connection the times are still right', async () => {
  let works = true;
  await open('/', {
    [INBOX]: () => {
      if (!works) throw new TypeError('Failed to fetch');
      return page([direct(1, 'Mẹ', message('Hi'))]);
    },
  });
  await waitForRows(1);
  expect(rowTexts()[0]).toContain('10:30');
  works = false;
  vi.setSystemTime(new Date('2026-12-24T08:00:00'));
  act(() => {
    look('visible');
  });
  await pass(100);
  expect(rowTexts()[0]).toContain('Yesterday');

  // Also while the page stays open.
  vi.setSystemTime(new Date('2026-12-25T00:00:01'));
  await pass(60_000);
  expect(rowTexts()[0]).toContain('Wednesday');
});

describe('pages of the list', () => {
  const pages = (count: number) => (request: Request) => {
    const number = Number(new URL(request.url).searchParams.get('cursor') ?? '1');
    return page(
      [direct(number, `Person ${String(number)}`, message('Hi'))],
      number < count ? String(number + 1) : null,
    );
  };

  test('looking for an address reads each page once, and polls only the list', async () => {
    const { sent } = await open(`/c/${id(99)}`, { [INBOX]: pages(10) });
    await heading('This conversation is not here');
    expect(sent).toHaveLength(10);
    await pass(45_000);
    expect(sent).toHaveLength(13);
    screen.getByRole('heading', { name: 'This conversation is not here' });
    expect(rows()).toHaveLength(1);
  });

  test('a found conversation further down stays, without its pages in the list', async () => {
    const { sent } = await open(`/c/${id(3)}`, { [INBOX]: pages(10) });
    const title = await heading('Person 3');
    expect(sent).toHaveLength(3);
    await pass(15_000);
    expect(sent).toHaveLength(4);
    expect(title.isConnected).toBe(true);
    expect(rows()).toHaveLength(1);
  });

  test('a search that fails says so and can be tried again', async () => {
    let works = false;
    const { user } = await open(`/c/${id(2)}`, {
      [INBOX]: (request) =>
        works || !request.url.includes('cursor') ? pages(2)(request) : problem(500, { code: 'x' }),
    });
    const pane = within(await screen.findByRole('main'));
    await pane.findByText(/could not be loaded/);
    works = true;
    await user.click(pane.getByRole('button', { name: 'Try again' }));
    await heading('Person 2');
  });

  test('a search that failed starts again from the end of the list when the list recovers', async () => {
    let answer = (request: Request): Response => {
      if (request.url.includes('cursor=3')) throw new TypeError('Failed to fetch');
      return pages(4)(request);
    };
    await open(`/c/${id(4)}`, { [INBOX]: (request) => answer(request) });
    const pane = within(await screen.findByRole('main'));
    await pane.findByText(/could not be loaded/);
    answer = () => {
      throw new TypeError('Failed to fetch');
    };
    await pass(15_000);
    // Meanwhile it has moved up, before the page at which the search stopped.
    answer = (request) =>
      request.url.includes('cursor=2')
        ? page([direct(4, 'Person 4', message('New'))], '3')
        : pages(3)(request);
    await pass(15_000);
    await heading('Person 4');
  });

  test('a page that always fails is not asked for with every poll, and the error stays', async () => {
    const { sent } = await open(`/c/${id(3)}`, {
      [INBOX]: (request) =>
        request.url.includes('cursor') ? problem(500, { code: 'x' }) : pages(3)(request),
    });
    const pane = within(await screen.findByRole('main'));
    const error = await pane.findByText(/could not be loaded/);
    expect(sent).toHaveLength(2);
    await pass(45_000);
    expect(sent.slice(2).map(({ query }) => query)).toEqual(['', '', '']);
    expect(error.isConnected).toBe(true);
  });

  test('a double click on "Show more" loads one page, and the button says that it is busy', async () => {
    const slow = pending();
    const { sent, user } = await open('/', {
      [INBOX]: (request) => (request.url.includes('cursor=2') ? slow.response : pages(3)(request)),
    });
    await waitForRows(1);
    await user.dblClick(button('Show more'));
    expect(button('Loading…').getAttribute('aria-disabled')).toBe('true');
    await slow.answer(page([direct(2, 'Person 2', message('Hi'))], '3'));
    await waitForRows(2);
    await pass(100);
    expect(sent).toHaveLength(2);
    expect(button('Show more').getAttribute('aria-disabled')).toBeNull();
  });

  test('"Show more" can be pressed again after a failure', async () => {
    let works = false;
    const { user } = await open('/', {
      [INBOX]: (request) =>
        works || !request.url.includes('cursor') ? pages(2)(request) : problem(500, { code: 'x' }),
    });
    await waitForRows(1);
    await user.click(button('Show more'));
    await screen.findByText(/could not be updated/);
    works = true;
    await user.click(button('Show more'));
    await waitForRows(2);
  });
});

test('a conversation that arrives does not take the first-use form away while the user types', async () => {
  let items: Conversation[] = [];
  const { user } = await open('/', { [INBOX]: () => page(items) });
  await heading('Write to somebody first');
  await user.type(screen.getByLabelText('Username'), 'minh');
  items = [direct(1, 'Mẹ', message('Hi'))];
  await pass(15_000);
  await waitForRows(1);
  expect(screen.getByLabelText<HTMLInputElement>('Username').value).toBe('minh');
});

test('a deleted account has a name in the language of the user', async () => {
  localStorage.setItem('chat-core.locale', 'vi');
  const deleted = direct(1, 'Deleted user', message('Hi'));
  await open(`/c/${deleted.id}`, {
    [INBOX]: () =>
      page([
        {
          ...deleted,
          peer: { id: id(501), kind: 'user', display_name: 'Deleted user', deleted: true },
        },
      ]),
  });
  await heading('Tài khoản đã xóa');
  expect(document.body.textContent).not.toContain('Deleted user');
});
