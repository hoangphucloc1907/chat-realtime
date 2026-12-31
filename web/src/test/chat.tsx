import { act, cleanup, render, screen, waitFor, within } from '@testing-library/react';
import userEvent, { type UserEvent } from '@testing-library/user-event';
import { afterEach, beforeEach, expect, vi } from 'vitest';
import type { Schema } from '../api/generated/contract';
import { session } from '../api/session';
import { App } from '../app/App';
import { deleteStoresWithoutSession } from '../data/engine';
import { forgetOpenedOnSignOut } from '../data/openedConversations';
import { deleteStores } from '../sync/store';
import { serve, signedIn } from './server';
import { settled } from './settled';

// A signed-in user in front of the whole client, with a replaced network and clock.

export type Conversation = Schema<'ConversationSummary'>;
export type Message = Schema<'Message'>;

export const INBOX = 'GET /v1/sync/inbox';
export const LOOKUP = 'GET /v1/users/lookup';
export const DIRECT = 'POST /v1/conversations/direct';
export const REFRESH = 'POST /v1/auth/refresh';
export const id = (number: number) => `0193b0e4-7c1a-7d32-9f0e-${String(number).padStart(12, '0')}`;
export const NOW = new Date('2026-12-23T10:30:00'); // A Wednesday, in the time zone of the browser.

export const message = (text: string, more: Partial<Message> = {}): Message => ({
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

/** By default the one with the smaller number has the later activity, so that a list of them has the order of the server. */
export function direct(
  number: number,
  name: string,
  last?: Message,
  at = new Date(NOW.getTime() + 999 - number),
): Conversation {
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
      last_read_seq: last?.seq ?? 0,
      last_delivered_seq: last?.seq ?? 0,
      unread_count: 0,
      request_state: 'none',
    },
  };
}
export const group = (number: number, title: string, last: Message): Conversation => ({
  ...direct(number, '', last),
  kind: 'group',
  title,
  peer: null,
  member_count: 5,
});
export const page = (items: Conversation[], next: string | null = null) =>
  Response.json({ items, next_cursor: next });

const stops: (() => void)[] = [];
export async function open(address: string, routes: Parameters<typeof serve>[0]) {
  serve({ [REFRESH]: () => signedIn() });
  stops.push(session.start(), forgetOpenedOnSignOut(), deleteStoresWithoutSession());
  await session.refresh();
  const sent = serve({ [REFRESH]: () => signedIn(), ...routes });
  history.replaceState(null, '', address);
  const view = render(<App />);
  const user = userEvent.setup({ advanceTimers: vi.advanceTimersByTime.bind(vi) });
  return { sent, user, view };
}

export const list = () => screen.getByRole('navigation', { name: 'Conversations' });
export const rows = () =>
  within(list())
    .queryAllByRole('link')
    .filter((link) => link.getAttribute('href')?.startsWith('/c/'));
export const rowTexts = () => rows().map((row) => row.textContent);
export const waitForRows = (count: number) =>
  waitFor(() => {
    expect(rows()).toHaveLength(count);
  });
export const button = (name: string | RegExp) => screen.getByRole('button', { name });
/** Language, theme, status, password and sign-out are behind this button. */
export const settings = () => screen.findByRole('button', { name: 'Settings' });
export async function choose(user: UserEvent, name: string | RegExp) {
  await user.click(await settings());
  await user.click(within(screen.getByRole('group', { name: 'Settings' })).getByText(name));
}
export const heading = (name: string) => screen.findByRole('heading', { level: 1, name });

export function look(visibility: 'visible' | 'hidden') {
  vi.spyOn(document, 'visibilityState', 'get').mockReturnValue(visibility);
  document.dispatchEvent(new Event('visibilitychange'));
}
/**
 * Time goes by in small steps, and what was stored on the way is on screen afterwards. The clock moves on a little more
 * than that while the client comes to rest.
 */
export async function pass(milliseconds: number) {
  await settled();
  for (let left = milliseconds; left > 0; left -= 5_000) {
    await act(() => vi.advanceTimersByTimeAsync(Math.min(left, 5_000)));
    await settled();
  }
}

/** An answer that arrives when the test says so. */
export function pending() {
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
export function stopAll() {
  for (const stop of stops.splice(0)) stop();
}

export function startAsChatUser() {
  beforeEach(() => {
    vi.useFakeTimers({
      toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'],
      shouldAdvanceTime: true,
    });
    vi.setSystemTime(NOW);
    localStorage.setItem('chat-core.locale', 'en');
  });
  afterEach(async () => {
    cleanup();
    stopAll();
    vi.useRealTimers();
    await deleteStores();
    vi.restoreAllMocks();
  });
}
