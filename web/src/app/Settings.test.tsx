import { screen, waitFor, within } from '@testing-library/react';
import { describe, expect, test } from 'vitest';
import {
  button,
  choose,
  direct,
  heading,
  INBOX,
  message,
  open,
  page,
  pending,
  settings,
  startAsChatUser,
} from '../test/chat';
import { noContent, problem } from '../test/server';

startAsChatUser();
const LOGOUT = 'POST /v1/auth/logout';
const menu = () => screen.queryByRole('group', { name: 'Settings' });
async function start(more: Parameters<typeof open>[1] = {}) {
  const inbox = () => page([direct(1, 'Mẹ', message('Con ăn cơm chưa?'))]);
  const opened = await open('/', { [INBOX]: inbox, ...more });
  // It takes the focus, so not in the middle of a test.
  await heading('Choose a conversation');
  return opened;
}

describe('the settings menu (design.md §3)', () => {
  test('has everything about the user, in this order, right after its button for the keyboard', async () => {
    const { user } = await start();
    const opener = await settings();
    expect(opener.getAttribute('aria-expanded')).toBe('false');
    await user.click(opener);
    expect(opener.getAttribute('aria-expanded')).toBe('true');
    const items = within(screen.getByRole('group', { name: 'Settings' }));
    expect(
      [...(menu()?.querySelectorAll('a, button') ?? [])].map((item) => item.textContent),
    ).toEqual([
      'Profile picture',
      'Notifications ',
      'Online status',
      'Change password',
      'Language English',
      'Theme Light',
      'Sign out',
    ]);
    await user.tab();
    expect(document.activeElement).toBe(items.getByRole('link', { name: 'Profile picture' }));
  });

  test('Escape and its button close it, and the focus goes back', async () => {
    const { user } = await start();
    const opener = await settings();
    await user.click(opener);
    await user.tab();
    await user.keyboard('{Escape}');
    expect(menu()).toBeNull();
    expect(document.activeElement).toBe(opener);

    // Also a click beside it: the button lies there then (web/e2e/look.e2e.ts).
    await user.click(opener);
    await user.click(opener);
    expect(menu()).toBeNull();
    expect(document.activeElement).toBe(opener);
  });

  test('the focus leaves it with the keyboard: closed, and the focus stays where it went', async () => {
    const { user } = await start();
    await user.click(await settings());
    await user.tab({ shift: true });
    await user.tab({ shift: true });
    expect(menu()).toBeNull();
    expect(document.activeElement).not.toBe(button('Settings'));
  });

  test('language and theme change at once, and the menu stays', async () => {
    const { user } = await start();
    await choose(user, 'Theme');
    screen.getByRole('button', { name: 'Theme Dark' });
    expect(document.documentElement.dataset.theme).toBe('dark');
    await user.click(screen.getByRole('button', { name: 'Language English' }));
    screen.getByRole('button', { name: 'Ngôn ngữ Tiếng Việt' });
    expect(document.documentElement.lang).toBe('vi');
    delete document.documentElement.dataset.theme;
  });

  test('a page that it leads to closes it', async () => {
    const { user } = await start();
    await choose(user, 'Change password');
    await heading('Change password');
    expect(menu()).toBeNull();
    // The page is there already, so nothing on it takes the focus.
    await choose(user, 'Change password');
    expect(menu()).toBeNull();
    expect(document.activeElement).toBe(button('Settings'));
  });

  test('a failed sign-out closes it, because it would cover what is said about it', async () => {
    const { user } = await start({ [LOGOUT]: () => problem(503, { code: 'unavailable' }) });
    await choose(user, 'Sign out');
    expect((await screen.findByRole('alert')).textContent).toContain('You are still signed in');
    expect(menu()).toBeNull();
    expect(document.activeElement).toBe(button('Settings'));
  });

  test('how signing out goes is visible without the menu', async () => {
    const slow = pending();
    let isDown = true;
    const { user } = await start({ [LOGOUT]: () => (isDown ? slow.response : noContent()) });
    await choose(user, 'Sign out');
    expect(button('Signing out…').getAttribute('aria-disabled')).toBe('true');
    await user.keyboard('{Escape}');
    const states = () => screen.getAllByRole('status').map(({ textContent }) => textContent);
    expect(states()).toContain('Signing out…');

    await slow.answer(problem(503, { code: 'unavailable' }));
    expect((await screen.findByRole('alert')).textContent).toContain('You are still signed in');
    await waitFor(() => {
      expect(states()).not.toContain('Signing out…');
    });
    isDown = false;
    await choose(user, 'Sign out');
    await heading('Sign in');
  });
});
