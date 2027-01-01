import { render, screen, waitFor, within } from '@testing-library/react';
import { describe, expect, test } from 'vitest';
import type { Schema } from '../api/generated/contract';
import { Picture } from '../features/chat/Picture';
import {
  direct,
  group,
  id,
  INBOX,
  look,
  message,
  open,
  page,
  pass,
  pending,
  rows,
  startAsChatUser,
  waitForRows,
  type Conversation,
  type Message,
} from '../test/chat';
import { ME, problem, type serve } from '../test/server';

startAsChatUser();

const ANH = id(501);
const THU = id(502);
const log = () => screen.getByRole('log', { name: 'Messages' });

function unread(conversation: Conversation, count: number): Conversation {
  const { me, head } = conversation;
  return {
    ...conversation,
    me: { ...me, last_read_seq: head.last_seq - count, unread_count: count },
  };
}
/** `authors`: who wrote each message. */
const write = (authors: string[], conversation = id(1)): Message[] =>
  authors.map((sender, index) =>
    message(`Text ${String(index + 1)}`, {
      id: id(1000 + index),
      conversation_id: conversation,
      seq: index + 1,
      sender_id: sender,
    }),
  );
const state = (user: string, delivered: number, read: number): Schema<'ReceiptState'> => ({
  user_id: user,
  last_delivered_seq: delivered,
  last_read_seq: read,
});
function routesOf(
  conversation: Conversation,
  messages: Message[],
  receipts: Schema<'ConversationReceipts'> = { items: [] },
): Parameters<typeof serve>[0] {
  const path = `/v1/conversations/${conversation.id}`;
  return {
    [INBOX]: () => page([conversation]),
    [`GET ${path}/messages`]: ({ url }) => {
      const after = Number(new URL(url).searchParams.get('after_seq') ?? 0);
      const items = messages.filter(({ seq }) => seq > after);
      const head = { ...conversation.head, last_seq: messages.length };
      return Response.json({ items, has_more_before: false, has_more_after: false, head });
    },
    [`GET ${path}/receipts`]: () => Response.json(receipts),
    [`GET ${path}/members`]: () => Response.json({ items: [] }),
  };
}

describe('unread counts in the list (FR-071, BR-013)', () => {
  test('are numbers up to 99, and words for a screen reader', async () => {
    const last = (seq: number) => message('Text', { seq });
    await open('/', {
      [INBOX]: () =>
        page([
          unread(direct(1, 'Huy', last(200)), 0),
          unread(direct(2, 'Mẹ', last(200)), 1),
          unread(direct(3, 'Khoa', last(200)), 99),
          unread(direct(4, 'Phương', last(200)), 100),
        ]),
    });
    await waitForRows(4);
    const names = rows().map((row) => row.textContent);
    expect(names[0]).not.toContain('unread');
    expect(names[1]).toContain('1 unread message');
    expect(names[2]).toContain('99 unread messages');
    expect(names[3]).toContain('99+ unread messages');
  });

  test('go when the conversation is read here, which the server learns', async () => {
    const messages = write([ANH, ANH]);
    const conversation = unread(direct(1, 'Ánh', messages.at(-1)), 2);
    const { sent } = await open(`/c/${conversation.id}`, {
      ...routesOf(conversation, messages),
      [`POST /v1/conversations/${conversation.id}/read`]: () => new Response(null, { status: 202 }),
    });
    await screen.findByText('Text 2');
    await waitFor(() => {
      expect(rows()[0]?.textContent).not.toContain('unread');
    });
    await pass(2_000);
    const reports = sent.filter(({ route }) => route.endsWith('/read'));
    expect(reports.at(-1)?.body).toEqual({ delivered_seq: 2, read_seq: 2 });
  });

  test('stay while the page is hidden, and go when somebody looks at it again', async () => {
    look('hidden');
    const messages = write([ANH, ANH]);
    const conversation = unread(direct(1, 'Ánh', messages.at(-1)), 2);
    look('visible');
    await open('/', routesOf(conversation, messages));
    await waitForRows(1);
    look('hidden');
    rows()[0]?.click();
    await within(await screen.findByRole('log')).findByText('Text 2');
    await pass(1_000);
    expect(rows()[0]?.textContent).toContain('2 unread messages');
    look('visible');
    await waitFor(() => {
      expect(rows()[0]?.textContent).not.toContain('unread');
    });
  });
});

describe('the line where the user stopped reading', () => {
  test('stands above the first new message until the conversation is left', async () => {
    const messages = write([ANH, ANH, ANH]);
    const conversation = unread(direct(1, 'Ánh', messages.at(-1)), 2);
    const { user } = await open(`/c/${conversation.id}`, routesOf(conversation, messages));
    const line = await within(await screen.findByRole('log')).findByText('2 new messages');
    const row = line.closest('[data-index]');
    expect(row?.textContent).toContain('Text 2');
    await pass(20_000);
    expect(within(log()).getByText('2 new messages')).toBeTruthy();

    await user.click(screen.getByRole('link', { name: 'Write to somebody' }));
    const [first] = rows();
    if (first === undefined) throw new Error('No conversation');
    await user.click(first);
    await within(await screen.findByRole('log')).findByText('Text 3');
    await pass(1_000);
    expect(within(log()).queryByText('2 new messages')).toBeNull();
  });

  test('with more new messages than fit the conversation opens there, and only what is on screen is read', async () => {
    const messages = write(Array<string>(45).fill(ANH));
    const conversation = unread(direct(1, 'Ánh', messages.at(-1)), 40);
    const { user } = await open(`/c/${conversation.id}`, routesOf(conversation, messages));
    const line = await within(await screen.findByRole('log')).findByText('40 new messages');
    expect(line.closest('[data-index]')?.textContent).toContain('Text 6');
    const jump = await screen.findByRole('button', { name: /new messages$/ });
    const count = parseInt(jump.textContent, 10);
    expect(count).toBeGreaterThan(25);
    await waitFor(() => {
      expect(rows()[0]?.textContent).toContain(`${String(count)} unread messages`);
    });
    expect(within(log()).queryByText('Text 45')).toBeNull();

    await user.click(jump);
    await within(log()).findByText('Text 45');
    await waitFor(() => {
      expect(rows()[0]?.textContent).not.toContain('unread');
    });
    expect(screen.queryByRole('button', { name: /new messages$/ })).toBeNull();
  });

  test('marks what arrived while nobody looked at the page, and not what arrives before their eyes', async () => {
    const messages = write([ANH]);
    const conversation = unread(direct(1, 'Ánh', messages.at(-1)), 0);
    await open(`/c/${conversation.id}`, routesOf(conversation, messages));
    await within(await screen.findByRole('log')).findByText('Text 1');
    await pass(1_000);
    const arrive = () => {
      const seq = messages.length + 1;
      messages.push(message(`Text ${String(seq)}`, { id: id(1000 + seq), seq, sender_id: ANH }));
    };
    arrive();
    await pass(15_000);
    // The poll has its answer by now; storing and drawing it takes real time.
    await within(log()).findByText('Text 2');
    await pass(1_000); // The poll that is running ends.
    expect(within(log()).queryByText(/new message/)).toBeNull();
    look('hidden');
    arrive();
    look('visible');
    await waitFor(() => {
      const line = within(log()).getByText('1 new message');
      expect(line.closest('[data-index]')?.textContent).toContain('Text 3');
    });
  });
});

describe('the state of the last own message (FR-060)', () => {
  const states = /^(Sent|Delivered|Seen by .*)$/;

  test.each([
    ['nothing yet', [state(ANH, 0, 0)], 'Sent'],
    ['arrived', [state(ANH, 2, 1)], 'Delivered'],
    ['read', [state(ANH, 2, 2)], 'Seen by Ánh'],
    ['a request that waits', [], 'Sent'],
  ])('1-1: %s', async (_, items, expected) => {
    const messages = write([ME, ME]);
    const conversation = direct(1, 'Ánh', messages.at(-1));
    await open(`/c/${conversation.id}`, routesOf(conversation, messages, { items }));
    await within(await screen.findByRole('log')).findByText(expected);
    // Under the last one only.
    const row = within(log()).getByText(states).closest('[data-index]');
    expect(row?.textContent).toContain('Text 2');
  });

  test.each([
    [[state(ANH, 2, 2), state(THU, 1, 1)], 'Sent'],
    [[state(ANH, 2, 2), state(THU, 2, 1)], 'Delivered'],
    [[state(ANH, 2, 2), state(THU, 2, 2)], 'Seen by everyone'],
  ])('in a group every other member counts: %j', async (items, expected) => {
    const messages = write([ANH, ME]);
    const last = messages.at(-1);
    if (last === undefined) throw new Error('No message');
    const conversation = { ...group(1, 'Đà Lạt', last), member_count: 3 };
    await open(`/c/${conversation.id}`, routesOf(conversation, messages, { items }));
    await within(await screen.findByRole('log')).findByText(expected);
    expect(within(log()).getAllByText(states)).toHaveLength(1);
  });

  test('a large group counts, and names nobody', async () => {
    const messages = write([ANH, ME]);
    const last = messages.at(-1);
    if (last === undefined) throw new Error('No message');
    const conversation = { ...group(1, 'Công ty', last), member_count: 60 };
    const counts = [{ seq: 2, delivered_count: 59, read_count: 0 }];
    await open(`/c/${conversation.id}`, routesOf(conversation, messages, { counts }));
    await within(await screen.findByRole('log')).findByText('Delivered');
  });
});

describe('who has read it so far, in a group (FR-061, BR-015)', () => {
  const person = (index: number) => ({ id: id(501 + index), name: `Person ${String(index + 1)}` });
  const member = ({ id: user, name }: ReturnType<typeof person>): Schema<'Member'> => ({
    user: { id: user, kind: 'user', username: null, display_name: name },
    member_type: 'user',
    role: 'member',
    joined_at: '2026-12-01T00:00:00Z',
  });
  /** A group in which I have written the second message, `readers` have read it and `others` have received it. */
  function setting(readers: number, others: number, later: Message[] = []) {
    const people = Array.from({ length: readers + others }, (_, index) => person(index));
    const messages = [...write([ANH, ME]), ...later];
    const last = messages.at(-1);
    if (last === undefined) throw new Error('No message');
    const conversation = { ...group(1, 'Đà Lạt', last), member_count: people.length + 1 };
    const items = people.map(({ id: user }, index) => state(user, 2, index < readers ? 2 : 1));
    const receipts: Schema<'ConversationReceipts'> = { items };
    const routes = {
      ...routesOf(conversation, messages, receipts),
      [`GET /v1/conversations/${id(1)}/members`]: () =>
        Response.json({ items: people.map(member), next_cursor: null }),
    };
    return { conversation, messages, items, receipts, routes };
  }
  const DETAILS = `GET /v1/conversations/${id(1)}/messages/${id(1001)}/receipts`;
  const receipt = (name: string | RegExp) => within(log()).findByRole('button', { name });

  test('pictures of at most five, then a number, and all names for a screen reader', async () => {
    const { routes, conversation } = setting(7, 42); // 50 people with me.
    await open(`/c/${conversation.id}`, routes);
    await screen.findByRole('log');
    const button = await receipt(
      'Delivered. Seen by Person 1, Person 2, Person 3, Person 4, Person 5, Person 6, and Person 7',
    );
    expect(button.textContent).toBe('Delivered12345+2');
    expect(button.querySelectorAll('[data-size=tiny]')).toHaveLength(5);
  });

  test('the names are there on hover and on focus, and Escape takes them away', async () => {
    const { routes, conversation } = setting(2, 1);
    const { user } = await open(`/c/${conversation.id}`, routes);
    await screen.findByRole('log');
    const button = await receipt(/^Delivered/);
    const names = () => within(button).queryByText('Seen by Person 1 and Person 2');
    expect(names()).toBeNull();
    await user.hover(button);
    expect(names()).not.toBeNull();
    await user.keyboard('{Escape}');
    expect(names()).toBeNull();
    await user.unhover(button);
    expect(names()).toBeNull();

    await user.click(screen.getByRole('button', { name: 'Add a picture or file' }));
    await user.tab({ shift: true });
    expect(document.activeElement).toBe(button);
    expect(names()).not.toBeNull();
    await user.tab();
    expect(names()).toBeNull();
  });

  test('51 people: a number and no names', async () => {
    const messages = write([ANH, ME]);
    const last = messages.at(-1);
    if (last === undefined) throw new Error('No message');
    const conversation = { ...group(1, 'Công ty', last), member_count: 51 };
    const counts = [{ seq: 2, delivered_count: 50, read_count: 45 }];
    const { user } = await open(`/c/${conversation.id}`, {
      ...routesOf(conversation, messages, { counts }),
      [`GET /v1/conversations/${id(1)}/members`]: () =>
        Response.json({ items: [person(0)].map(member) }),
      [DETAILS]: () => Response.json({ delivered_count: 50, read_count: 45 }),
    });
    await screen.findByRole('log');
    const button = await receipt('Seen by 45 people');
    expect(button.textContent).toBe('Seen by 45 people');
    expect(button.querySelectorAll('[data-size]')).toHaveLength(0);
    await user.click(button);
    const dialog = await screen.findByRole('dialog', { name: 'Message details' });
    expect(await within(dialog).findByText('Seen by 45 people')).toBeTruthy();
    expect(within(dialog).queryByRole('list')).toBeNull();
  });

  test('the last reader arrives while it is on screen, and the focus stays', async () => {
    const { routes, conversation, items } = setting(1, 1);
    await open(`/c/${conversation.id}`, routes);
    await screen.findByRole('log');
    const button = await receipt('Delivered. Seen by Person 1');
    button.focus();
    items[1] = state(THU, 2, 2);
    await pass(16_000);
    expect(await receipt('Seen by everyone')).toBe(button);
    expect(document.activeElement).toBe(button);
    expect(button.querySelectorAll('[data-size]')).toHaveLength(0);
  });

  test('somebody who joined later is not a reader, and the others are still everybody', async () => {
    const joined = message('', {
      id: id(1002),
      seq: 3,
      sender_id: ME,
      type: 'system.member_added',
      content: [
        { type: 'system', event: 'member_added', actor_id: ME, target_ids: [id(503)] } as never,
      ],
    });
    // Person 3 has just come; their pointer begins where they came.
    const { routes, conversation, items } = setting(3, 0, [joined]);
    items[1] = state(THU, 2, 1);
    await open(`/c/${conversation.id}`, routes);
    await screen.findByRole('log');
    await receipt('Delivered. Seen by Person 1');
    items[1] = state(THU, 2, 2);
    await pass(16_000);
    await receipt('Seen by everyone');
  });

  test('a former member sees no state and no details', async () => {
    const { routes, conversation } = setting(2, 0);
    const left = { ...conversation, me: { ...conversation.me, left_at_seq: 2 } };
    delete (left as Partial<Conversation>).member_count;
    await open(`/c/${conversation.id}`, { ...routes, [INBOX]: () => page([left]) });
    await within(await screen.findByRole('log')).findByText('Text 2');
    await pass(1_000);
    expect(within(log()).queryByText(/^(Sent|Delivered|Seen)/)).toBeNull();
    expect(within(log()).queryByRole('button')).toBeNull();
  });

  test('a 1-1 has no details', async () => {
    const messages = write([ANH, ME]);
    const conversation = direct(1, 'Ánh', messages.at(-1));
    const receipts = { items: [state(ANH, 2, 2)] };
    await open(`/c/${conversation.id}`, routesOf(conversation, messages, receipts));
    await within(await screen.findByRole('log')).findByText('Seen by Ánh');
    expect(within(log()).queryByRole('button')).toBeNull();
  });

  describe('the details of a message', () => {
    const names = (dialog: HTMLElement) =>
      within(dialog)
        .getAllByRole('list')
        .map((list) =>
          within(list)
            .getAllByRole('listitem')
            .map((item) => item.lastChild?.textContent),
        );

    test('name who has read and who has received it, and follow while they are open', async () => {
      const { routes, conversation, items } = setting(1, 2);
      const answer = {
        delivered_count: 3,
        read_count: 1,
        delivered_user_ids: [ANH, THU, id(503)],
        read_user_ids: [ANH],
      };
      const { user } = await open(`/c/${conversation.id}`, {
        ...routes,
        [DETAILS]: () => Response.json(answer),
      });
      await screen.findByRole('log');
      await user.click(await receipt(/^Delivered/));
      const dialog = await screen.findByRole('dialog', { name: 'Message details' });
      await within(dialog).findByText('Seen · 1');
      expect(within(dialog).getByText('Text 2')).toBeTruthy();
      expect(names(dialog)).toEqual([['Person 1'], ['Person 2', 'Person 3']]);

      answer.read_user_ids.push(THU);
      answer.read_count = 2;
      items[1] = state(THU, 2, 2);
      await pass(16_000);
      await waitFor(() => {
        expect(
          within(log()).queryByRole('button', { name: /Person 1 and Person 2$/ }),
        ).not.toBeNull();
      });
      await pass(1_000); // The details wait for more news before they ask.
      await within(dialog).findByText('Seen · 2');
      expect(names(dialog)).toEqual([['Person 1', 'Person 2'], ['Person 3']]);

      await user.click(within(dialog).getByRole('button', { name: 'Close' }));
      expect(screen.queryByRole('dialog')).toBeNull();
    });

    test('list the people by name, whatever the order of the server', async () => {
      const { routes, conversation } = setting(3, 0);
      const { user } = await open(`/c/${conversation.id}`, {
        ...routes,
        [DETAILS]: () =>
          Response.json({
            delivered_count: 3,
            read_count: 3,
            delivered_user_ids: [id(503), THU, ANH],
            read_user_ids: [id(503), THU, ANH],
          }),
      });
      await screen.findByRole('log');
      await user.click(await receipt('Seen by everyone'));
      const dialog = await screen.findByRole('dialog');
      await within(dialog).findByText('Seen · 3');
      expect(names(dialog)).toEqual([['Person 1', 'Person 2', 'Person 3']]);
    });

    test('do not ask a second time while an answer is on its way', async () => {
      const { routes, conversation, items } = setting(1, 1);
      const { user, sent } = await open(`/c/${conversation.id}`, {
        ...routes,
        [DETAILS]: () => pending().response,
      });
      await screen.findByRole('log');
      await user.click(await receipt(/^Delivered/));
      await screen.findByRole('dialog');
      items[1] = state(THU, 2, 2);
      await pass(16_000);
      await receipt('Seen by everyone'); // The news is here.
      await pass(2_000);
      expect(sent.filter(({ route }) => route === DETAILS)).toHaveLength(1);
    });

    test('open for a message of somebody else, and can be tried again', async () => {
      const { routes, conversation } = setting(1, 1);
      let answer = () => problem(503, { code: 'unavailable' });
      const { user } = await open(`/c/${conversation.id}`, {
        ...routes,
        [DETAILS.replace(id(1001), id(1000))]: () => answer(),
      });
      await screen.findByRole('log');
      const row = (await within(log()).findByText('Text 1')).closest<HTMLElement>('[data-index]');
      if (row === null) throw new Error('No row');
      await user.click(within(row).getByRole('button', { name: 'Message details' }));
      const dialog = await screen.findByRole('dialog');
      await within(dialog).findByText('Who has seen it could not be loaded.');
      answer = () =>
        Response.json({
          delivered_count: 0,
          read_count: 0,
          delivered_user_ids: [],
          read_user_ids: [],
        });
      await user.click(within(dialog).getByRole('button', { name: 'Try again' }));
      await within(dialog).findByText('Nobody has seen this message yet.');
      expect(within(dialog).queryByRole('list')).toBeNull();
    });

    test('follow without any news here, also after a request that failed, one request at a time', async () => {
      const { routes, conversation } = setting(1, 1);
      const answerOf = (...read: string[]) =>
        Response.json({
          delivered_count: 2,
          read_count: read.length,
          delivered_user_ids: [ANH, THU],
          read_user_ids: read,
        });
      const slow = pending();
      const answers = [
        () => slow.response,
        () => problem(503, { code: 'unavailable' }),
        () => answerOf(ANH, THU),
      ];
      const { user, sent } = await open(`/c/${conversation.id}`, {
        ...routes,
        [DETAILS]: () => (answers.shift() ?? (() => answerOf(ANH, THU)))(),
      });
      const asked = () => sent.filter(({ route }) => route === DETAILS).length;
      await screen.findByRole('log');
      await user.click(await receipt(/^Delivered/));
      const dialog = await screen.findByRole('dialog');
      await pass(8_000);
      expect(asked()).toBe(1);
      await slow.answer(answerOf(ANH));
      await within(dialog).findByText('Seen · 1');
      await pass(5_500);
      expect(asked()).toBe(2);
      expect(within(dialog).getByText('Seen · 1')).toBeTruthy();
      await pass(5_500);
      await within(dialog).findByText('Seen · 2');
      expect(asked()).toBe(3);
      await user.click(within(dialog).getByRole('button', { name: 'Close' }));
      await pass(12_000);
      expect(asked()).toBe(3);
    });

    test('say that they are not available while the feature is off, and do not ask again', async () => {
      const { routes, conversation } = setting(1, 1);
      const { user, sent } = await open(`/c/${conversation.id}`, {
        ...routes,
        [DETAILS]: () => problem(404, { code: 'not_found' }),
      });
      await screen.findByRole('log');
      await user.click(await receipt(/^Delivered/));
      const dialog = await screen.findByRole('dialog');
      await within(dialog).findByText('Who has seen it is not available at the moment.');
      expect(within(dialog).queryByRole('button', { name: 'Try again' })).toBeNull();
      await pass(12_000);
      expect(sent.filter(({ route }) => route === DETAILS)).toHaveLength(1);
    });
  });

  test('a picture shows a whole character, also of a name that ends with an emoji', () => {
    const { container } = render(<Picture name="Lan 🌸" id={ANH} size="tiny" />);
    expect(container.textContent).toBe('🌸');
  });
});
