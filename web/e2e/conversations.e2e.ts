import { expect, test, type Page } from '@playwright/test';
import { register, signIn, tokenOf } from './account';

const INBOX = '**/v1/sync/inbox*';
const list = (page: Page) => page.getByRole('navigation', { name: 'Conversations' });

test('find somebody, open the 1-1; they see it only once it has a message', async ({
  browser,
  page,
  request,
}) => {
  const [anh, thu] = [await register(request), await register(request)];
  await signIn(page, anh);
  const other = await (await browser.newContext()).newPage();
  await signIn(other, thu);

  await expect(page.getByRole('heading', { name: 'Write to somebody first' })).toBeVisible();
  await expect(page.getByText(anh.username)).toBeVisible();
  await page.getByLabel('Username').fill(thu.username.toUpperCase());
  await page.getByRole('button', { name: 'Find' }).click();
  await page.getByRole('button', { name: 'Send a message' }).click();
  await expect(page.getByRole('heading', { name: thu.name })).toBeVisible();
  await expect(list(page).getByRole('link', { name: thu.name })).toBeVisible();
  const id = page.url().split('/c/')[1] ?? '';

  // Still there after a reload, and not in the list of the other person.
  await page.reload();
  await expect(list(page).getByRole('link', { name: thu.name })).toBeVisible();
  await other.reload();
  await expect(other.getByRole('heading', { name: 'Write to somebody first' })).toBeVisible();

  const sent = await request.post(`/v1/conversations/${id}/messages`, {
    headers: await tokenOf(request, anh),
    data: {
      client_msg_id: crypto.randomUUID(),
      type: 'text',
      content: [{ type: 'text', text: 'Tới nơi chưa?' }],
    },
  });
  expect(sent.status()).toBe(201);
  // Without a WebSocket the list asks every 15 s.
  await expect(list(other).getByRole('link', { name: /Tới nơi chưa\?/ })).toBeVisible({
    timeout: 20_000,
  });
});

test('a token that the server no longer accepts is replaced without anybody noticing', async ({
  page,
  request,
}) => {
  // Without a WebSocket, or its first load would come at any moment.
  await page.route('**/v1/realtime/tickets', (route) => route.abort());
  await signIn(page, await register(request));
  // The answer to the first load is here.
  await expect(page.getByRole('heading', { name: 'Write to somebody first' })).toBeVisible();
  const answers: string[] = [];
  page.on('response', (response) => {
    const { pathname } = new URL(response.url());
    if (pathname.startsWith('/v1/')) answers.push(`${String(response.status())} ${pathname}`);
  });
  await page.route(
    INBOX,
    (route) =>
      route.continue({
        headers: { ...route.request().headers(), authorization: 'Bearer expired' },
      }),
    { times: 1 },
  );
  // Again until it asks: the heading is there a moment before the first load has ended, and until then the focus does
  // nothing.
  await expect(async () => {
    await page.evaluate(() => dispatchEvent(new Event('focus')));
    await expect.poll(() => answers.length, { timeout: 500 }).toBeGreaterThan(0);
  }).toPass({ timeout: 10_000 });

  await expect
    .poll(() => answers)
    .toEqual(['401 /v1/sync/inbox', '200 /v1/auth/refresh', '200 /v1/sync/inbox']);
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible();
});

test('a long list scrolls beside the page, not with it', async ({ page, request }) => {
  await page.route(INBOX, (route) =>
    route.fulfill({
      json: {
        items: Array.from({ length: 50 }, (_, index) => ({
          id: `0193b0e4-7c1a-7d32-9f0e-${String(index).padStart(12, '0')}`,
          kind: 'group',
          title: `Group ${String(index)}`,
          head: { last_seq: 1, last_mod_seq: 0, membership_version: 1 },
          me: { joined_at_seq: 0 },
          last_activity_at: new Date(Date.now() - index * 60_000).toISOString(),
        })),
      },
    }),
  );
  await signIn(page, await register(request));
  await expect(list(page).getByRole('link', { name: 'Group 0' })).toBeVisible();
  // Only the rows in sight and a few around them are in the page (CG-61).
  expect(await list(page).getByRole('link').count()).toBeLessThan(40);
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeInViewport();
  const tooHigh = await page.evaluate(() => document.documentElement.scrollHeight - innerHeight);
  expect(tooHigh).toBe(0);
  await list(page).evaluate((element) => {
    element.scrollTop = element.scrollHeight;
  });
  await expect(list(page).getByRole('link', { name: 'Group 49' })).toBeInViewport({ ratio: 1 });
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeInViewport();
});
