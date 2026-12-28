import { act, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, test, vi } from 'vitest';
import type { Message } from '../api/messages';
import type { Schema } from '../api/generated/contract';
import { session } from '../api/session';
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
  startAsChatUser,
  type Conversation,
} from '../test/chat';
import { ME, problem, serve, signedIn } from '../test/server';
import { App } from './App';

startAsChatUser();

const FRIEND = id(501);
const at = (minutes: number) => new Date(NOW.getTime() + minutes * 60_000).toISOString();

/** The messages of one conversation as the server keeps them (F02, F04). */
function createStore(conversation: Conversation, texts: string[] = []) {
  const path = `/v1/conversations/${conversation.id}/messages`;
  const stored: Message[] = [];
  function add(text: string, more: Partial<Message> = {}) {
    const seq = stored.length + 1;
    const entry = message(text, {
      id: id(1000 + seq),
      conversation_id: conversation.id,
      seq,
      sender_id: FRIEND,
      client_msg_id: null,
      ...more,
    });
    stored.push(entry);
    return entry;
  }
  for (const text of texts) add(text);
  const store = {
    stored,
    add,
    membershipVersion: 1,
    get: (request: Request) => {
      const query = new URL(request.url).searchParams;
      const limit = Number(query.get('limit') ?? 50);
      const after = query.get('after_seq');
      const items =
        after === null
          ? stored.filter(({ seq }) => seq < Number(query.get('before_seq'))).slice(-limit)
          : stored.filter(({ seq }) => seq > Number(after)).slice(0, limit);
      return Response.json({
        items,
        has_more_before: (items[0]?.seq ?? 1) > 1,
        has_more_after: (items.at(-1)?.seq ?? stored.length) < stored.length,
        head: {
          last_seq: stored.length,
          last_mod_seq: 0,
          membership_version: store.membershipVersion,
        },
      });
    },
    post: (_: Request, body: unknown) => {
      const { client_msg_id: key, content } = body as Schema<'MessageDraft'>;
      const known = stored.find(({ client_msg_id: other }) => other === key);
      if (known !== undefined) return Response.json(known);
      const [block] = content as Schema<'TextBlock'>[];
      const entry = add(block?.text ?? '', {
        sender_id: ME,
        client_msg_id: key,
        created_at: at(0),
      });
      return Response.json(entry, { status: 201 });
    },
    routes: {} as Parameters<typeof serve>[0],
    READ: `GET ${path}`,
    SEND: `POST ${path}`,
  };
  store.routes = {
    [store.READ]: (request) => store.get(request),
    [store.SEND]: (request, body) => store.post(request, body),
  };
  return store;
}

const friend = direct(1, 'Minh Thư', message('Hi'));
const team = group(3, 'Đà Lạt', message('Hi'));
const log = () => screen.getByRole('log', { name: 'Messages' });
const bubbles = () =>
  [...log().querySelectorAll('[data-index]')].map(
    (row) => row.querySelector('p[dir]')?.textContent,
  );
const input = () => screen.getByRole<HTMLTextAreaElement>('textbox');
const waitForBubbles = (expected: string[]) =>
  waitFor(() => {
    expect(bubbles()).toEqual(expected);
  });

async function openFriend(texts: string[] = [], routes: Parameters<typeof serve>[0] = {}) {
  const store = createStore(friend, texts);
  const opened = await open(`/c/${friend.id}`, {
    [INBOX]: () => page([friend, team]),
    ...store.routes,
    ...routes,
  });
  await heading('Minh Thư');
  return { store, ...opened };
}

describe('reading (FR-042)', () => {
  test('shows the messages by seq, grouped, with the day and without HTML', async () => {
    const store = createStore(friend);
    store.add('Yesterday 1', { created_at: at(-24 * 60) });
    store.add('Today 1', { created_at: at(-60) });
    store.add('Today 2', { created_at: at(-59) });
    store.add('Later', { created_at: at(-10) });
    store.add('<img src=x onerror=alert(1)> <b>bold</b>', { sender_id: ME, created_at: at(-9) });
    await open(`/c/${friend.id}`, {
      [INBOX]: () => page([friend]),
      [store.READ]: async (request) => {
        // Also when the server sends them in another order.
        const body = (await store.get(request).json()) as { items: Message[] };
        return Response.json({ ...body, items: body.items.reverse() });
      },
    });
    await waitForBubbles([
      'Yesterday 1',
      'Today 1',
      'Today 2',
      'Later',
      '<img src=x onerror=alert(1)> <b>bold</b>',
    ]);
    expect(log().querySelector('img, b')).toBeNull();
    const times = [...log().querySelectorAll('time')].map(({ textContent }) => textContent);
    expect(times).toEqual(['10:30', '09:30', '10:20', '10:21']);
    expect(log().textContent).toMatch(/Yesterday.*Yesterday 1.*Today.*Today 1/);
    expect(within(log()).getAllByText(/^(Yesterday|Today)$/)).toHaveLength(2);
  });

  test('after opening the page again the stored messages are there before the server answers', async () => {
    const { view, store } = await openFriend(['One', 'Two']);
    await waitForBubbles(['One', 'Two']);
    view.unmount();
    const slow = pending();
    serve({ [INBOX]: () => slow.response, [store.READ]: () => slow.response });
    render(<App />);
    await waitForBubbles(['One', 'Two']);
    expect(document.querySelector('[aria-live="polite"]:not(button *)')?.textContent).toBe('');
  });

  test('older messages come when they are needed, once, and only those in sight are in the page', async () => {
    const texts = Array.from({ length: 120 }, (_, index) => `Number ${String(index + 1)}`);
    const { sent, store } = await openFriend(texts);
    await waitFor(() => {
      expect(bubbles()).not.toEqual([]);
    });
    log().scrollTop = 0;
    fireEvent.scroll(log());
    await waitFor(() => {
      expect(sent.filter(({ query }) => query === '?before_seq=71')).toHaveLength(1);
    });
    await pass(100);
    expect(bubbles().length).toBeLessThan(40);
    expect(store.stored).toHaveLength(120);
  });

  test('a new message arrives with the next poll and is announced, history is not', async () => {
    const { store } = await openFriend(['Old']);
    await waitForBubbles(['Old']);
    store.add('New');
    await pass(15_000);
    await waitForBubbles(['Old', 'New']);
    const announced = document.querySelector('[aria-live="polite"]:not(button *)');
    expect(announced?.textContent).toBe('Minh Thư: New');
  });

  test('the first message of an empty conversation comes into a region that is there already', async () => {
    const { store } = await openFriend();
    await screen.findByText(/No messages yet/);
    const region = document.querySelector('[aria-live="polite"]:not(button *)');
    expect(region?.textContent).toBe('');
    store.add('First');
    await pass(15_000);
    await waitForBubbles(['First']);
    expect(region?.isConnected).toBe(true);
    expect(region?.textContent).toBe('Minh Thư: First');
  });

  test('after a long pause all pages in between are read, without a gap', async () => {
    const { store, sent } = await openFriend(['1']);
    await waitForBubbles(['1']);
    for (let number = 2; number <= 230; number++) store.add(String(number));
    await pass(15_000);
    await waitFor(() => {
      expect(sent.map(({ query }) => query).filter((query) => query.includes('after'))).toEqual([
        '?after_seq=1&limit=100',
        '?after_seq=101&limit=100',
        '?after_seq=201&limit=100',
      ]);
    });
  });

  test('a first load that fails can be tried again; a later one keeps the messages', async () => {
    let works = false;
    const store = createStore(friend, ['Hello']);
    const { user } = await open(`/c/${friend.id}`, {
      [INBOX]: () => page([friend]),
      [store.READ]: (request) => (works ? store.get(request) : problem(500, { code: 'x' })),
    });
    await screen.findByText('The messages could not be loaded.');
    works = true;
    await user.click(button('Try again'));
    await waitForBubbles(['Hello']);
    works = false;
    await pass(15_000);
    screen.getByText(/New messages could not be loaded/);
    await waitForBubbles(['Hello']);
  });

  test('an unknown type shows its fallback, a recalled message says so', async () => {
    const store = createStore(friend);
    store.add('', { type: 'poll', content: [{ type: 'poll' }], fallback: 'Lunch?' });
    store.add('', { content: null, fallback: null, deleted_at: at(0) });
    await open(`/c/${friend.id}`, { [INBOX]: () => page([friend]), ...store.routes });
    await waitForBubbles(['Lunch?', 'This message was recalled']);
  });

  test('a conversation that nobody can read any more says so', async () => {
    await openFriend([], {
      [`GET /v1/conversations/${friend.id}/messages`]: () => problem(404, { code: 'not_found' }),
    });
    await heading('This conversation is not here');
    expect(screen.queryByRole('textbox')).toBeNull();
  });
});

describe('safe rendering (FR-040, FR-049, TH-05)', () => {
  const openWith = async (...messages: Partial<Message>[]) => {
    const store = createStore(friend);
    for (const more of messages) store.add('', more);
    const opened = await open(`/c/${friend.id}`, {
      [INBOX]: () => page([friend]),
      ...store.routes,
    });
    await screen.findByRole('log');
    return { store, ...opened };
  };
  const text = (value: string) => ({ content: [{ type: 'text' as const, text: value }] });

  test('an address becomes a link that gives the page neither access nor a referrer', async () => {
    await openWith(text('Xem https://example.com/đường?q=1. Nhé'));
    const link = await screen.findByRole<HTMLAnchorElement>('link', { name: /example\.com/ });
    expect(link.textContent).toBe('https://example.com/đường?q=1');
    expect(link.getAttribute('href')).toBe('https://example.com/%C4%91%C6%B0%E1%BB%9Dng?q=1');
    expect(link.target).toBe('_blank');
    expect(link.rel.split(' ').sort()).toEqual(['noopener', 'noreferrer']);
    expect(link.referrerPolicy).toBe('no-referrer');
    expect(link.dir).toBe('ltr');
    expect(link.closest('p')?.textContent).toBe('Xem https://example.com/đường?q=1. Nhé');
  });

  test('other schemes, HTML and disguised addresses stay text', async () => {
    const texts = [
      'javascript:alert(1)',
      'data:text/html,<script>alert(1)</script>',
      '<a href="https://x.example" onclick="alert(1)">x</a>'.replace(
        'https://x.example',
        'javascript:x',
      ),
      'https://bank.example@evil.example',
      'https://example.com/\u202Egnp.exe',
    ];
    await openWith(...texts.map(text));
    await waitForBubbles(texts);
    expect(log().querySelector('a, script')).toBeNull();
  });

  test('a fallback is plain text, also when it contains an address', async () => {
    await openWith({ type: 'poll', content: [{ type: 'poll' }], fallback: 'https://example.com' });
    await waitForBubbles(['https://example.com']);
    expect(log().querySelector('a')).toBeNull();
  });

  test('a message whose fallback is broken, too, says so, and new ones still arrive', async () => {
    const { store } = await openWith(
      { type: 'poll', content: [{ type: 'poll' }], fallback: { evil: 1 } as unknown as string },
      { created_at: 'nonsense', fallback: '' },
      { created_at: 'nonsense', fallback: { evil: 1 } as unknown as string },
      text('After'),
    );
    const cannot = 'This message cannot be shown in this version. Reload the page to update it.';
    await waitForBubbles([cannot, cannot, cannot, 'After']);
    expect(screen.queryByText('This page ran into a problem')).toBeNull();
    store.add('Later');
    await pass(15_000);
    await waitForBubbles([cannot, cannot, cannot, 'After', 'Later']);
  });

  test('a message that is not as in the contract shows its fallback or says so, and the others stay', async () => {
    const broken = (more: object) => more as Partial<Message>;
    await openWith(
      text('Before'),
      broken({ content: [{ type: 'text', text: { evil: true } }], fallback: 'Fallback' }),
      broken({ type: 'poll', content: [{ type: 'poll' }], fallback: null }),
      broken({ type: 'text', content: 'text', fallback: 'No list' }),
      broken({
        type: 'system.x',
        content: [{ type: 'system', event: 'member_added', target_ids: 7 }],
        fallback: 'Somebody came',
      }),
      // Nothing that is drawn can use it; the boundary of the row does.
      broken({ created_at: 'nonsense', ...text('No time'), fallback: 'No time' }),
      text('After'),
    );
    await waitFor(() => {
      expect(bubbles()).toHaveLength(7);
    });
    expect(bubbles().slice(0, 4)).toEqual([
      'Before',
      'Fallback',
      'This message cannot be shown in this version. Reload the page to update it.',
      'No list',
    ]);
    expect(bubbles()[4]).toBe('Somebody came');
    expect(bubbles()[5]).toBe('No time');
    expect(bubbles()[6]).toBe('After');
  });
});

describe('writing (FR-040)', () => {
  test('Enter sends once, Shift+Enter starts a new line, and the focus stays', async () => {
    const { user, sent, store } = await openFriend(['Hi']);
    await waitForBubbles(['Hi']);
    await user.click(input());
    await user.keyboard('  One{Shift>}{Enter}{/Shift}Two  {Enter}');
    await waitForBubbles(['Hi', 'One\nTwo']);
    await screen.findByText('Sent');
    expect(input().value).toBe('');
    expect(document.activeElement).toBe(input());
    expect(sent.filter(({ route }) => route === store.SEND)).toMatchObject([
      { body: { type: 'text', content: [{ type: 'text', text: 'One\nTwo' }] } },
    ]);
    await user.keyboard('   {Enter}');
    expect(store.stored).toHaveLength(2);
  });

  test('Enter does not send while an input method is composing', async () => {
    const { store } = await openFriend(['Hi']);
    await waitForBubbles(['Hi']);
    fireEvent.change(input(), { target: { value: 'Chào' } });
    fireEvent.keyDown(input(), { key: 'Enter', isComposing: true });
    fireEvent.keyDown(input(), { key: 'Enter', keyCode: 229 }); // Safari
    await waitForBubbles(['Hi']);
    expect(input().value).toBe('Chào');
    fireEvent.keyDown(input(), { key: 'Enter' });
    await waitForBubbles(['Hi', 'Chào']);
    await waitFor(() => {
      expect(store.stored).toHaveLength(2);
    });
  });

  test('after a lost answer the same client_msg_id is sent again by itself, and there is one message', async () => {
    let isLost = true;
    const { user, sent, store } = await openFriend(['Hi'], {
      [`POST /v1/conversations/${friend.id}/messages`]: (request, body) => {
        const answer = store2.post(request, body);
        if (isLost) throw new TypeError('Failed to fetch');
        return answer;
      },
    });
    const store2 = store;
    await waitForBubbles(['Hi']);
    await user.type(input(), 'Only once{Enter}');
    await screen.findByText('Waiting for the network');
    await waitForBubbles(['Hi', 'Only once']);
    isLost = false;
    await pass(2_000); // At most 1 s before the first repetition, however short it is.
    await screen.findByText('Sent');
    const ids = sent
      .filter(({ route }) => route === store.SEND)
      .map(({ body }) => (body as Schema<'MessageDraft'>).client_msg_id);
    expect(ids.length).toBeGreaterThanOrEqual(2);
    expect(new Set(ids).size).toBe(1);
    await waitForBubbles(['Hi', 'Only once']);
  });

  test('a lost answer is also settled when the message comes with a poll', async () => {
    const { user, store } = await openFriend(['Hi'], {
      [`POST /v1/conversations/${friend.id}/messages`]: (request, body) => {
        store2.post(request, body);
        throw new TypeError('Failed to fetch');
      },
    });
    const store2 = store;
    await waitForBubbles(['Hi']);
    await user.type(input(), 'Only once{Enter}');
    await screen.findByText('Waiting for the network');
    await pass(15_000);
    await screen.findByText('Sent');
    expect(screen.queryByText('Waiting for the network')).toBeNull();
    await waitForBubbles(['Hi', 'Only once']);
  });

  test('a poll while a message is being sent causes no duplicate and no wrong order', async () => {
    const answers = [pending(), pending()];
    let count = 0;
    const { user, store } = await openFriend(['Hi'], {
      [`POST /v1/conversations/${friend.id}/messages`]: () =>
        answers[count++]?.response ?? Response.error(),
    });
    await waitForBubbles(['Hi']);
    const mine = async (index: number, text: string) => {
      await user.type(input(), `${text}{Enter}`);
      await waitFor(() => lastSent(index)); // It goes through the local store first.
      return () => {
        const { client_msg_id: key } = lastSent(index);
        return store.add(text, { sender_id: ME, client_msg_id: key });
      };
    };
    const posts: Schema<'MessageDraft'>[] = [];
    const lastSent = (index: number) => {
      const draft = posts[index];
      if (draft === undefined) throw new Error('Not sent yet');
      return draft;
    };
    const fetchBefore = globalThis.fetch;
    globalThis.fetch = async (request) => {
      if (request instanceof Request && request.method === 'POST') {
        posts.push((await request.clone().json()) as Schema<'MessageDraft'>);
      }
      return fetchBefore(request);
    };

    // The poll brings the message before its own answer arrives.
    const first = (await mine(0, 'First'))();
    await pass(15_000);
    await waitForBubbles(['Hi', 'First']);
    await answers[0]?.answer(Response.json(first, { status: 201 }));
    await waitForBubbles(['Hi', 'First']);

    // Somebody else was faster: their message has the smaller seq and comes first.
    const store2nd = await mine(1, 'Second');
    await pass(100);
    store.add('Of the other person');
    const second = store2nd();
    await answers[1]?.answer(Response.json(second, { status: 201 }));
    await waitForBubbles(['Hi', 'First', 'Of the other person', 'Second']);
  });

  test('an answer to a poll that is older than the confirmed message does not repeat it', async () => {
    const slow = pending();
    let isSlow = false;
    const store = createStore(friend, ['Hi']);
    const { user } = await open(`/c/${friend.id}`, {
      [INBOX]: () => page([friend]),
      ...store.routes,
      [store.READ]: (request) => (isSlow ? slow.response : store.get(request)),
    });
    await waitForBubbles(['Hi']);
    isSlow = true;
    await pass(15_000);
    await user.type(input(), 'Mine{Enter}');
    await screen.findByText('Sent');
    await slow.answer(
      Response.json({ items: store.stored.slice(1), has_more_before: true, has_more_after: false }),
    );
    await pass(100);
    await waitForBubbles(['Hi', 'Mine']);
  });

  test.each([
    [problem(404, { code: 'not_found' }), 'You can no longer write in this conversation.'],
    [problem(415, { code: 'unsupported_media_type' }), 'Something went wrong'],
  ])('a refused message stays, says why and can be deleted', async (answer, reason) => {
    const { user } = await openFriend(['Hi'], {
      [`POST /v1/conversations/${friend.id}/messages`]: () => answer,
    });
    await waitForBubbles(['Hi']);
    await user.type(input(), 'Refused{Enter}');
    await screen.findByText(new RegExp(reason));
    await user.click(button('Delete'));
    await waitForBubbles(['Hi']);
  });

  test.each([
    ['an error of the server', () => problem(503, { code: 'unavailable' })],
    ['a page of something in between', () => Response.json({})],
    ['an answer without content', () => Response.json(null)],
  ])('after %s nobody knows whether it was stored: no "Sent", no "Delete"', async (_, answer) => {
    let isBroken = true;
    const store = createStore(friend, ['Hi']);
    const { user } = await open(`/c/${friend.id}`, {
      [INBOX]: () => page([friend]),
      ...store.routes,
      [store.SEND]: (request, body) => (isBroken ? answer() : store.post(request, body)),
    });
    await waitForBubbles(['Hi']);
    await user.type(input(), 'Maybe{Enter}');
    await screen.findByText(/^The server is not responding/);
    expect(screen.queryByText('Sent')).toBeNull();
    expect(screen.queryByRole('button', { name: 'Delete' })).toBeNull();
    isBroken = false;
    await user.click(button('Try again'));
    await screen.findByText('Sent');
  });

  test.each([
    [
      'no api runs behind the proxy',
      () => new Response('404 page not found\n', { status: 404 }),
      /^The server is not responding/,
    ],
    [
      'the user sends too fast',
      () => problem(429, { code: 'rate_limited', retry_after_seconds: 30 }),
      /^You are sending too fast/,
    ],
  ])('while %s the message is waiting, not failed, and can be deleted', async (_, answer, text) => {
    const { user } = await openFriend(['Hi'], {
      [`POST /v1/conversations/${friend.id}/messages`]: answer,
    });
    await waitForBubbles(['Hi']);
    await user.type(input(), 'Later{Enter}');
    await screen.findByText(text);
    expect(screen.queryByText(/Not sent/)).toBeNull();
    expect(button('Try again')).toBeDefined();
    await user.click(button('Delete'));
    await waitForBubbles(['Hi']);
  });

  test('messages behind one that got no answer wait for it, so the order stays (FR-050)', async () => {
    let isOffline = true;
    const store = createStore(friend, ['Hi']);
    const { user, sent } = await open(`/c/${friend.id}`, {
      [INBOX]: () => page([friend]),
      ...store.routes,
      [store.SEND]: (request, body) => {
        if (isOffline) throw new TypeError('Failed to fetch');
        return store.post(request, body);
      },
    });
    const textsSent = () =>
      sent
        .filter(({ route }) => route === store.SEND)
        .map(({ body }) => {
          const [block] = (body as Schema<'MessageDraft'>).content as Schema<'TextBlock'>[];
          return block?.text;
        });
    await waitForBubbles(['Hi']);
    await user.type(input(), 'Do not{Enter}open the door{Enter}');
    await waitFor(() => {
      expect(screen.getAllByText('Waiting for the network')).toHaveLength(2);
    });
    await pass(10_000);
    // The second one was not even tried.
    expect(new Set(textsSent())).toEqual(new Set(['Do not']));
    expect(store.stored).toHaveLength(1);
    await waitForBubbles(['Hi', 'Do not', 'open the door']);
    isOffline = false;
    await user.type(input(), 'please{Enter}');
    act(() => {
      dispatchEvent(new Event('online')); // Nobody has to wait for the end of a long pause.
    });
    await waitFor(() => {
      expect(store.stored.map(({ fallback }) => fallback)).toEqual([
        'Hi',
        'Do not',
        'open the door',
        'please',
      ]);
    });
    await waitForBubbles(['Hi', 'Do not', 'open the door', 'please']);
    const ids = sent
      .filter(({ route }) => route === store.SEND)
      .map(({ body }) => (body as Schema<'MessageDraft'>).client_msg_id);
    expect(new Set(ids).size).toBe(3);
  });

  test('a message that was stored above the loaded page is not shown at the end', async () => {
    let works = false;
    const store = createStore(friend, ['Hi']);
    const { user } = await open(`/c/${friend.id}`, {
      [INBOX]: () => page([friend]),
      [store.READ]: (request) => (works ? store.get(request) : problem(500, { code: 'x' })),
      [store.SEND]: (request, body) => {
        const answer = store.post(request, body);
        if (!works) throw new TypeError('Failed to fetch');
        return answer;
      },
    });
    await screen.findByText('The messages could not be loaded.');
    await user.type(input(), 'Stored long ago{Enter}');
    await screen.findByText('Waiting for the network');
    // What is missing is still said, next to the message.
    screen.getByText('The messages could not be loaded.');
    for (let number = 1; number <= 60; number++) store.add(String(number));
    works = true;
    await user.click(button('Try again'));
    await pass(31_000); // The longest pause before the message is sent again.
    await waitFor(() => {
      expect(bubbles().at(-1)).toBe('60');
    });
    expect(screen.queryByText('Waiting for the network')).toBeNull();
  });

  test('without a network the bar says so, and goes when it is back', async () => {
    let isOffline = false;
    const store = createStore(friend, ['Hi']);
    await open(`/c/${friend.id}`, {
      [INBOX]: () => {
        if (isOffline) throw new TypeError('Failed to fetch');
        return page([friend]);
      },
      ...store.routes,
    });
    await waitForBubbles(['Hi']);
    const text = 'You are offline. Your messages will be sent when you are back.';
    expect(screen.queryByText(text)).toBeNull();
    isOffline = true;
    await pass(15_000);
    screen.getByText(text);
    isOffline = false;
    await pass(15_000);
    expect(screen.queryByText(text)).toBeNull();
  });

  test('a message that the browser cannot store comes back into the composer', async () => {
    const { user } = await openFriend(['Hi']);
    await waitForBubbles(['Hi']);
    await user.type(input(), 'Too much');
    vi.spyOn(IDBObjectStore.prototype, 'add').mockImplementation(() => {
      throw new DOMException('Full', 'QuotaExceededError');
    });
    await user.keyboard('{Enter}');
    await screen.findByText(/Your browser did not store the message/);
    expect(input().value).toBe('Too much');
    // Also when something was written meanwhile, and in its own conversation.
    fireEvent.keyDown(input(), { key: 'Enter' });
    fireEvent.change(input(), { target: { value: 'More' } });
    await waitFor(() => {
      expect(input().value).toBe('Too much\nMore');
    });
    fireEvent.change(input(), { target: { value: 'Too much' } });
    fireEvent.keyDown(input(), { key: 'Enter' });
    await user.click(screen.getByRole('link', { name: /Đà Lạt/ }));
    await user.click(screen.getByRole('link', { name: /Minh Thư/ }));
    await waitFor(() => {
      expect(input().value).toBe('Too much');
    });
    vi.restoreAllMocks();
    await user.type(input(), '{Enter}');
    await waitForBubbles(['Hi', 'Too much']);
    expect(screen.queryByText(/did not store/)).toBeNull();
  });

  test('a text over the limit is not sent and stays in the composer; an emoji is one character', async () => {
    const { store } = await openFriend(['Hi']);
    await waitForBubbles(['Hi']);
    fireEvent.change(input(), { target: { value: '😀'.repeat(4001) } });
    fireEvent.keyDown(input(), { key: 'Enter' });
    screen.getByText('At most 4,000 characters fit in one message. This one has 4,001.');
    expect(input().value).toHaveLength(8002);
    fireEvent.change(input(), { target: { value: '😀'.repeat(4000) } });
    fireEvent.keyDown(input(), { key: 'Enter' });
    await waitFor(() => {
      expect(store.stored).toHaveLength(2);
    });
  });
});

describe('several conversations and accounts', () => {
  test('messages, a message on its way and a draft stay in their conversation', async () => {
    const slow = pending();
    const other = createStore(team, ['In the group']);
    const { user } = await openFriend(['In the 1-1'], {
      ...other.routes,
      [`GET /v1/conversations/${team.id}/members`]: () => Response.json({ items: [] }),
      [`POST /v1/conversations/${friend.id}/messages`]: () => slow.response,
    });
    await waitForBubbles(['In the 1-1']);
    await user.type(input(), 'On its way{Enter}');
    await user.type(input(), 'Half a sent');

    await user.click(screen.getByRole('link', { name: /Đà Lạt/ }));
    await waitForBubbles(['In the group']);
    expect(input().value).toBe('');

    await user.click(screen.getByRole('link', { name: /Minh Thư/ }));
    await waitForBubbles(['In the 1-1', 'On its way']);
    expect(input().value).toBe('Half a sent');
  });

  test('another account sees no message and no draft of the first one, and sends nothing for it', async () => {
    const { user, store } = await openFriend(['Secret message'], {
      [`POST /v1/conversations/${friend.id}/messages`]: () => problem(500, { code: 'x' }),
    });
    await waitForBubbles(['Secret message']);
    await user.type(input(), 'Secret failure{Enter}');
    await screen.findByText(/^The server is not responding/);
    await user.type(input(), 'Secret draft');

    const other = (await signedIn('Somebody else').json()) as { user: object };
    const sent = serve({
      [REFRESH]: () => Response.json({ ...other, user: { ...other.user, id: id(77) } }),
      [INBOX]: () => page([friend]),
      [store.READ]: () =>
        Response.json({ items: [], has_more_before: false, has_more_after: false }),
    });
    await act(() => session.refresh());
    await screen.findByText('Somebody else');
    await screen.findByText(/No messages yet/);
    expect(input().value).toBe('');
    expect(document.body.textContent).not.toContain('Secret');
    await pass(30_000);
    expect(sent.filter(({ route }) => route === store.SEND)).toEqual([]);
  });

  test('a message that waits for its turn is not sent with the session of another account', async () => {
    const slow = pending();
    const { user, store } = await openFriend(['Hi'], {
      [`POST /v1/conversations/${friend.id}/messages`]: () => slow.response,
    });
    await waitForBubbles(['Hi']);
    await user.type(input(), 'First{Enter}');
    await user.type(input(), 'Second{Enter}');
    const other = (await signedIn('Somebody else').json()) as { user: object };
    const sent = serve({
      [REFRESH]: () => Response.json({ ...other, user: { ...other.user, id: id(77) } }),
      [INBOX]: () => page([]),
      [store.SEND]: (request, body) => store.post(request, body),
    });
    await act(() => session.refresh());
    await screen.findByText('Somebody else');
    await slow.answer(problem(500, { code: 'x' }));
    await pass(1_000);
    expect(sent.map(({ route }) => route)).not.toContain(store.SEND);
  });

  test('somebody who was added again does not see the messages of before (BR-008)', async () => {
    const store = createStore(friend, ['Before']);
    let inbox = [friend];
    await open(`/c/${friend.id}`, { [INBOX]: () => page(inbox), ...store.routes });
    await waitForBubbles(['Before']);
    inbox = [{ ...friend, me: { ...friend.me, joined_at_seq: 5 } }];
    store.stored.length = 0;
    store.add('After', { seq: 6 });
    await pass(15_000);
    await waitForBubbles(['After']);
  });
});

describe('names in groups (FR-025, OQ-035)', () => {
  const MEMBERS = `GET /v1/conversations/${team.id}/members`;
  const member = (number: number, name: string) => ({
    user: { id: id(number), kind: 'user', display_name: name },
    member_type: 'user',
    role: 'member',
    joined_at: at(0),
  });
  const system = (event: string, more: object) => ({
    type: `system.${event}`,
    content: [{ type: 'system' as const, event, ...more }],
    fallback: 'Text of the server',
  });

  test('come from all pages of the members, again when the version changes', async () => {
    const store = createStore(team);
    store.add('From Huy', { sender_id: id(601) });
    store.add('From somebody who left', { sender_id: id(699) });
    let members = [member(601, 'Quốc Huy')];
    const { sent } = await open(`/c/${team.id}`, {
      [INBOX]: () => page([team]),
      ...store.routes,
      [MEMBERS]: ({ url }) =>
        url.includes('cursor=2')
          ? Response.json({ items: [member(602, 'Khoa')], next_cursor: null })
          : Response.json({ items: members, next_cursor: '2' }),
    });
    await screen.findByText('Quốc Huy');
    within(log()).getByText('Former member');
    const asked = () => sent.filter(({ route }) => route === MEMBERS).length;
    await pass(30_000);
    expect(asked()).toBe(2);

    // Huy leaves and Mai comes: the head of the messages says so first.
    store.membershipVersion = 3;
    members = [member(603, 'Mai')];
    store.add('From Mai', { sender_id: id(603) });
    await pass(15_000);
    await within(log()).findByText('Mai');
    within(log()).getByText('Quốc Huy'); // A name that is known stays.
    expect(asked()).toBe(4);
  });

  test('somebody who comes while the members are read gets a name as well', async () => {
    const store = createStore(team, ['Hi']);
    const slow = pending();
    let count = 0;
    await open(`/c/${team.id}`, {
      [INBOX]: () => page([team]),
      ...store.routes,
      [MEMBERS]: () =>
        ++count === 1
          ? slow.response
          : Response.json({ items: [member(501, 'Thư'), member(603, 'Mai')] }),
    });
    await waitForBubbles(['Hi']);
    store.membershipVersion = 2;
    store.add('From Mai', { sender_id: id(603) });
    await pass(15_000);
    await waitForBubbles(['Hi', 'From Mai']);
    await slow.answer(Response.json({ items: [member(501, 'Thư')] }));
    await within(log()).findByText('Mai');
  });

  test('somebody who has just come is never called a former member', async () => {
    const store = createStore(team, ['Hi']);
    const slow = pending();
    let isSlow = false;
    await open(`/c/${team.id}`, {
      [INBOX]: () => page([team]),
      ...store.routes,
      [MEMBERS]: () => (isSlow ? slow.response : Response.json({ items: [member(501, 'Thư')] })),
    });
    await screen.findByText('Thư');
    isSlow = true;
    store.membershipVersion = 2;
    store.add('From Mai', { sender_id: id(603) });
    await pass(15_000);
    await waitForBubbles(['Hi', 'From Mai']);
    expect(document.body.textContent).not.toContain('Former member');
    await slow.answer(Response.json({ items: [member(501, 'Thư'), member(603, 'Mai')] }));
    within(log()).getByText('Mai');
  });

  test('system messages name the people', async () => {
    const store = createStore(team);
    const [huy, mai, khoa, thu] = [id(601), id(602), id(603), id(604)];
    store.add('', system('member_added', { actor_id: ME, target_ids: [huy, mai] }));
    store.add('', system('member_added', { actor_id: huy, target_ids: [huy, mai, khoa, thu] }));
    store.add(
      '',
      system('role_changed', { actor_id: huy, target_ids: [mai], data: { role: 'admin' } }),
    );
    store.add(
      '',
      system('role_changed', { actor_id: huy, target_ids: [ME], data: { role: 'member' } }),
    );
    store.add(
      '',
      system('role_changed', { actor_id: huy, target_ids: [ME], data: { role: 'new' } }),
    );
    store.add('', system('owner_transferred', { actor_id: huy, target_ids: [ME] }));
    store.add('', system('owner_transferred', { actor_id: huy, target_ids: [mai] }));
    await open(`/c/${team.id}`, {
      [INBOX]: () => page([team]),
      ...store.routes,
      [MEMBERS]: () =>
        Response.json({
          items: [member(601, 'Huy'), member(602, 'Mai'), member(603, 'Khoa'), member(604, 'Thư')],
        }),
    });
    await waitForBubbles([
      'You added Huy and Mai to the group',
      'Huy added Huy, Mai, and 2 other people to the group',
      'Huy made Mai an admin',
      'Huy removed your admin role',
      'Text of the server',
      'Huy made you the owner of the group',
      'Huy made Mai the owner of the group',
    ]);
  });

  test('a former member reads on, without the list of members and without a composer', async () => {
    const store = createStore(team);
    store.add('Old', { sender_id: id(601) });
    const { sent } = await open(`/c/${team.id}`, {
      [INBOX]: () => page([{ ...team, me: { ...team.me, left_at_seq: 1 } }]),
      ...store.routes,
    });
    await waitForBubbles(['Old']);
    within(log()).getByText('Former member');
    screen.getByText(/You are no longer in this group/);
    expect(screen.queryByRole('textbox')).toBeNull();
    expect(sent.map(({ route }) => route)).not.toContain(MEMBERS);
  });
});
