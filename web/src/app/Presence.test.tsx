import { act, screen, waitFor, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, test, vi } from 'vitest';
import {
  button,
  direct,
  group,
  heading,
  id,
  INBOX,
  message,
  NOW,
  open,
  page,
  pass,
  pending,
  REFRESH,
  rows,
  startAsChatUser,
  waitForRows,
} from '../test/chat';
import { ME, problem, signedIn, TICKET } from '../test/server';
import { FakeSocket } from '../test/tabs';

// STORY-0504: online, last seen and hiding it (FR-062, FR-063).

startAsChatUser();
beforeEach(() => {
  vi.stubGlobal('WebSocket', FakeSocket);
  FakeSocket.all = [];
  // The test clock does not move this one.
  vi.spyOn(performance, 'now').mockImplementation(() => Date.now() - NOW.getTime());
});
afterEach(() => {
  vi.unstubAllGlobals();
});

const ANH = id(501);
const TS = '2026-12-26T00:00:00Z'; // Of every frame of the test socket.
const before = (minutes: number) => new Date(Date.parse(TS) - minutes * 60_000).toISOString();
const HOUR = 60;
const DAY = 24 * HOUR;
const inbox = () =>
  page([
    direct(1, 'Ánh', message('Hi')),
    direct(2, 'Huy', message('Hi', { conversation_id: id(2) })),
    group(3, 'Nhóm', message('Hi', { conversation_id: id(3) })),
  ]);
const routes = {
  [INBOX]: inbox,
  [TICKET]: () => Response.json({ ticket: 't', url: 'ws://host/rt/v1' }, { status: 201 }),
  [`GET /v1/conversations/${id(3)}/members`]: () => Response.json({ items: [] }),
};
const say = (type: string, data: object) =>
  act(async () => {
    FakeSocket.all.at(-1)?.say(type, data);
    await Promise.resolve();
  });
const tell = (user: string, status: string, seen: string | null = null) =>
  say('presence', { user_id: user, status, last_seen_at: seen });
async function connect(capabilities = ['receipts.v1', 'presence.v1']) {
  await waitFor(() => {
    expect(FakeSocket.all.at(-1)?.onopen).toBeTruthy();
  });
  FakeSocket.all.at(-1)?.onopen?.();
  await say('hello_ok', { capabilities, data_epoch: 1 });
}
const asked = () =>
  (FakeSocket.all.at(-1)?.sent ?? [])
    .filter(({ type }) => type === 'presence_subscribe')
    .map((frame) => (frame as unknown as { data: { user_ids: string[] } }).data.user_ids);
/** A frame about somebody the client has not asked for yet would be ignored. */
const askedFor = (person: string) =>
  waitFor(
    () => {
      expect(asked().at(-1)).toContain(person);
    },
    { timeout: 4_000 },
  );
const header = () => {
  const found = screen.getByRole('heading', { level: 1, name: 'Ánh' }).closest('header');
  if (found === null) throw new Error('No header');
  return found;
};

describe('status of the others (FR-062)', () => {
  test('the client says that it knows presence, and asks for the people on screen', async () => {
    await open('/', routes);
    await waitForRows(3);
    await connect();
    await pass(1_000);
    expect(FakeSocket.all[0]?.sent[0]).toMatchObject({
      type: 'hello',
      data: { capabilities: ['receipts.v1', 'presence.v1'] },
    });
    expect(asked().at(-1)?.toSorted()).toEqual([ANH, id(502)]); // The group has nobody to ask for.
  });

  test('is in the list, in words for a screen reader', async () => {
    await open('/', routes);
    await waitForRows(3);
    await connect();
    await askedFor(ANH);
    expect(rows()[0]?.textContent).not.toContain('Online');
    await tell(ANH, 'online');
    expect(rows()[0]?.textContent).toContain('Online');
    expect(rows()[1]?.textContent).not.toContain('Online');
    await tell(ANH, 'offline', before(1));
    expect(rows()[0]?.textContent).not.toContain('Online');
  });

  test.each([
    [0, 'Last seen just now'],
    [1, 'Last seen 1 minute ago'],
    [59, 'Last seen 59 minutes ago'],
    [HOUR, 'Last seen 1 hour ago'],
    [23 * HOUR, 'Last seen 23 hours ago'],
    [DAY, 'Last seen 1 day ago'],
    [6 * DAY, 'Last seen 6 days ago'],
    [30 * DAY, 'Last seen on Nov 26, 2026'],
    [-3, 'Last seen just now'], // Never "in 3 minutes".
  ])('is in the header of a 1-1: %d minutes', async (minutes, text) => {
    await open(`/c/${id(1)}`, routes);
    await connect();
    await askedFor(ANH);
    await tell(ANH, 'offline', before(minutes));
    expect(header().textContent).toContain(text);
    expect(header().textContent).toContain('@user1');
  });

  test('"last seen" keeps counting while the page is open', async () => {
    await open(`/c/${id(1)}`, routes);
    await connect();
    await askedFor(ANH);
    await tell(ANH, 'offline', before(0));
    expect(header().textContent).toContain('Last seen just now');
    for (let step = 0; step < 2; step++) {
      await pass(40_000); // Without an answer to its pings the client would give up.
      await say('pong', {});
    }
    expect(header().textContent).toContain('Last seen 1 minute ago');
    await tell(ANH, 'online');
    expect(header().textContent).toContain('Online');
  });

  test('somebody who was never here is offline', async () => {
    await open(`/c/${id(1)}`, routes);
    await connect();
    await askedFor(ANH);
    await tell(ANH, 'offline');
    expect(within(header()).getByText(/Offline/)).toBeTruthy();
  });

  test('nothing is left when the connection ends, also after the next one begins', async () => {
    await open(`/c/${id(1)}`, routes);
    await connect();
    await askedFor(ANH);
    await tell(ANH, 'online');
    expect(header().textContent).toContain('Online');
    await act(async () => {
      FakeSocket.all.at(-1)?.onclose?.({ code: 1006 });
      await Promise.resolve();
    });
    expect(header().textContent).not.toContain('Online');
    expect(rows()[0]?.textContent).not.toContain('Online');
    await pass(1_500); // The next attempt waits for up to 1 s.
    expect(FakeSocket.all).toHaveLength(2);
    await connect();
    expect(header().textContent).not.toContain('Online');
    expect(rows()[0]?.textContent).not.toContain('Online');
    expect(asked()).toEqual([expect.arrayContaining([ANH])]);
  });

  test('nothing is there while the browser is offline', async () => {
    await open(`/c/${id(1)}`, routes);
    await connect();
    await askedFor(ANH);
    await tell(ANH, 'online');
    vi.spyOn(navigator, 'onLine', 'get').mockReturnValue(false);
    await act(async () => {
      dispatchEvent(new Event('offline'));
      await Promise.resolve();
    });
    expect(header().textContent).not.toContain('Online');
  });

  test('on a phone nobody is asked for in the list that the conversation covers', async () => {
    const matchMedia = window.matchMedia.bind(window);
    vi.spyOn(window, 'matchMedia').mockImplementation((query) =>
      query.includes('width') ? matchMedia('not all') : matchMedia(query),
    );
    const { user } = await open(`/c/${id(1)}`, routes);
    await connect();
    await pass(1_000);
    await askedFor(ANH);
    await pass(1_000);
    expect(asked()).toEqual([[ANH]]);
    await user.click(screen.getByRole('link', { name: 'Back to the list' }));
    await askedFor(id(502));
    expect(asked().at(-1)?.toSorted()).toEqual([ANH, id(502)]);
  });

  test('a gateway without presence is not asked', async () => {
    await open('/', routes);
    await waitForRows(3);
    await connect(['receipts.v1']);
    await pass(1_000);
    expect(asked()).toEqual([]);
  });
});

describe('hiding the own status (FR-063)', () => {
  const ME_PATH = 'GET /v1/me';
  const CHANGE = 'PATCH /v1/me';
  const me = (isHidden: boolean) => ({
    id: ME,
    status: 'active',
    display_name: 'Ngọc Ánh',
    locale: 'en',
    presence_hidden: isHidden,
    push_preview_enabled: true,
  });
  const box = () => screen.getByRole<HTMLInputElement>('checkbox', { name: 'Hide my status' });

  test('is reached from the list, says that it works both ways, and stores the choice', async () => {
    let isHidden = false;
    const { sent, user } = await open('/', {
      ...routes,
      [ME_PATH]: () => Response.json(me(isHidden)),
      [CHANGE]: (_, body) => {
        isHidden = (body as { presence_hidden: boolean }).presence_hidden;
        return Response.json(me(isHidden));
      },
    });
    await user.click(screen.getByRole('link', { name: 'Online status' }));
    await heading('Online status');
    await waitFor(box);
    const hint = document.getElementById(box().getAttribute('aria-describedby') ?? '');
    expect(hint?.textContent).toContain('you do not see theirs either');
    expect(box().checked).toBe(false);

    await user.click(box());
    await screen.findByText('Your status is hidden.');
    expect(box().checked).toBe(true);
    await user.click(box());
    await screen.findByText('Others can see your status again.');
    expect(sent.filter(({ route }) => route === CHANGE).map(({ body }) => body)).toEqual([
      { presence_hidden: true },
      { presence_hidden: false },
    ]);

    // Also on the next visit.
    await user.click(box());
    await screen.findByText('Your status is hidden.');
    await user.click(button('Go back'));
    await user.click(screen.getByRole('link', { name: 'Online status' }));
    await waitFor(() => {
      expect(box().checked).toBe(true);
    });
  });

  test('shows what another device has chosen', async () => {
    await open('/status', { ...routes, [ME_PATH]: () => Response.json(me(true)) });
    await heading('Online status');
    await waitFor(() => {
      expect(box().checked).toBe(true);
    });
  });

  test.each([
    [problem(404, { code: 'not_found' }), 'cannot be changed at the moment'],
    [problem(429, { code: 'rate_limited', retry_after_seconds: 90 }), 'Wait 2 minutes'],
  ])('a choice that was not stored is taken back, and said (%#)', async (answer, text) => {
    const { user } = await open('/status', {
      ...routes,
      [ME_PATH]: () => Response.json(me(false)),
      [CHANGE]: () => answer.clone(),
      [REFRESH]: () => signedIn(),
    });
    await heading('Online status');
    await user.click(await waitFor(box));
    expect((await screen.findByRole('alert')).textContent).toContain(text);
    expect(box().checked).toBe(false);
  });

  test('after a lost answer the box shows what the server has stored', async () => {
    let isHidden = true;
    const { user } = await open('/status', {
      ...routes,
      [ME_PATH]: () => Response.json(me(isHidden)),
      [CHANGE]: () => {
        isHidden = false;
        throw new TypeError('Failed to fetch');
      },
    });
    await user.click(await waitFor(box));
    await screen.findByRole('alert');
    await waitFor(() => {
      expect(box().checked).toBe(false);
    });
  });

  test('without an answer there is no box that could be wrong, and a button to try again', async () => {
    let isDown = true;
    const { user } = await open('/status', {
      ...routes,
      [ME_PATH]: () => (isDown ? problem(503, { code: 'unavailable' }) : Response.json(me(true))),
    });
    expect((await screen.findByRole('alert')).textContent).toContain(
      'It is not known whether your status is hidden.',
    );
    expect(screen.queryByRole('checkbox')).toBeNull();
    isDown = false;
    await user.click(button('Try again'));
    expect((await waitFor(box)).checked).toBe(true);
  });

  test('a slow answer to an earlier visit does not replace a newer choice', async () => {
    const slow = pending();
    let visits = 0;
    let isHidden = false;
    const { user } = await open('/status', {
      ...routes,
      [ME_PATH]: () => (++visits === 1 ? slow.response : Response.json(me(isHidden))),
      [CHANGE]: () => Response.json(me((isHidden = true))),
    });
    await heading('Online status');
    await user.click(button('Go back'));
    await user.click(screen.getByRole('link', { name: 'Online status' }));
    await user.click(await waitFor(box));
    await screen.findByText('Your status is hidden.');
    await slow.answer(Response.json(me(false)));
    expect(box().checked).toBe(true);
    screen.getByText('Your status is hidden.');
  });
});
