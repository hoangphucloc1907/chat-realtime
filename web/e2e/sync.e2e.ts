import { expect, type Page } from '@playwright/test';
import { expectSignedOut, meet, openConversation, signOut, tokenOf, stored } from './account';
import { test } from './test';

const log = (page: Page) => page.getByRole('log', { name: 'Messages' });
const composer = (page: Page) => page.getByRole('textbox');
const bubble = (page: Page, text: string) => log(page).getByText(text, { exact: true });
const write = async (page: Page, text: string) => {
  await composer(page).fill(text);
  await composer(page).press('Enter');
};
/** Shorter than the 15 s after which a page without a WebSocket asks. */
const LIVE = { timeout: 5_000 };

/** Whether the page has a WebSocket that the gateway has welcomed. */
function watchSocket(page: Page) {
  const opened: string[] = [];
  page.on('websocket', (socket) => {
    socket.on('framereceived', ({ payload }) => {
      if (String(payload).includes('"hello_ok"')) opened.push(socket.url().split('?')[0] ?? '');
    });
  });
  return {
    opened,
    ready: () =>
      expect(() => {
        expect(opened.length).toBeGreaterThan(0);
      }).toPass(),
  };
}

test('a message arrives through the WebSocket at once, within the CSP', async ({
  page,
  request,
}) => {
  const violations: string[] = [];
  page.on('console', (message) => {
    if (/Content Security Policy/i.test(message.text())) violations.push(message.text());
  });
  const socket = watchSocket(page);
  const { anh, say, openAs } = await meet(request);
  await openAs(page, anh);
  await socket.ready();
  for (const text of ['One', 'Two', 'Three']) await say(text);
  await expect(bubble(page, 'Three')).toBeVisible(LIVE);
  await expect(log(page).locator('p[dir]')).toHaveText(['One', 'Two', 'Three']);
  expect(violations).toEqual([]);

  // Only this one address: another port of the same computer stays closed.
  await page.evaluate(() => {
    try {
      new WebSocket('ws://localhost:1/rt/v1');
    } catch {
      // Some browsers throw, others only report it.
    }
  });
  await expect(() => {
    expect(violations).toHaveLength(1);
  }).toPass();
});

test('what is written without a network survives a reload and is sent once', async ({
  page,
  request,
}) => {
  const { anh, openAs } = await meet(request);
  await openAs(page, anh);
  await page.route('**/v1/conversations/*/messages', (route) =>
    route.request().method() === 'POST' ? route.abort() : route.continue(),
  );
  await write(page, 'First');
  await write(page, 'Second');
  await expect(page.getByText('Waiting for the network')).toHaveCount(2);
  // On screen means in the local store.
  await expect(log(page).locator('p[dir]')).toHaveText(['First', 'Second']);
  await page.reload();
  await expect(log(page).locator('p[dir]')).toHaveText(['First', 'Second']);
  await page.unrouteAll();
  await page.evaluate(() => dispatchEvent(new Event('online')));
  await expect(page.getByText('Sent', { exact: true })).toBeVisible();
  await page.reload();
  await expect(log(page).locator('p[dir]')).toHaveText(['First', 'Second']);
  await expect(page.getByText('Sent', { exact: true })).toBeVisible();
});

test('two tabs: every message is in both, once and in the same order', async ({
  context,
  page,
  request,
}) => {
  const socket = watchSocket(page);
  const { id, anh, say, openAs } = await meet(request);
  await openAs(page, anh);
  await socket.ready();
  const second = await context.newPage();
  const socketOfSecond = watchSocket(second);
  await openConversation(second, id);
  await expect(composer(second)).toBeVisible();
  const connections = socket.opened.length;

  await Promise.all([
    (async () => {
      for (let number = 1; number <= 4; number++) await write(page, `A${String(number)}`);
    })(),
    (async () => {
      for (let number = 1; number <= 4; number++) await write(second, `B${String(number)}`);
    })(),
    (async () => {
      for (let number = 1; number <= 4; number++) await say(`C${String(number)}`);
    })(),
  ]);
  const texts = (tab: Page) => log(tab).locator('p[dir]').allTextContents();
  await expect(async () => {
    const [one, two] = [await texts(page), await texts(second)];
    expect(one).toHaveLength(12);
    expect(two).toEqual(one);
    for (const who of ['A', 'B', 'C']) {
      expect(one.filter((text) => text.startsWith(who))).toEqual(
        [1, 2, 3, 4].map((number) => who + String(number)),
      );
    }
  }).toPass({ timeout: 10_000 });
  await expect(page.getByText('Waiting for the network')).toHaveCount(0);
  // Both use the connection of the first tab (STORY-0405).
  await page.waitForTimeout(16_000);
  expect(socket.opened).toHaveLength(connections);
  expect(socketOfSecond.opened).toHaveLength(0);
});

test('signing out in one tab deletes the messages for all of them (FR-004)', async ({
  context,
  page,
  request,
}) => {
  const { id, anh, say, openAs } = await meet(request);
  await openAs(page, anh);
  await say('Secret');
  const second = await context.newPage();
  await openConversation(second, id);
  await expect(bubble(second, 'Secret')).toBeVisible();
  const stored = () =>
    second.evaluate(async () =>
      (await indexedDB.databases())
        .map(({ name }) => name)
        .filter((name) => name?.includes('data')),
    );
  expect(await stored()).toHaveLength(1);
  await signOut(page);
  await expectSignedOut(page);
  await expectSignedOut(second);
  await expect(async () => {
    expect(await stored()).toEqual([]);
  }).toPass();
});

test('after an interruption everything that was missed is there, also in conversations that are not open', async ({
  page,
  request,
}) => {
  const { id, anh, thu, say, openAs } = await meet(request);
  await say('Before');
  // The connection of the page goes through the test, which can cut it.
  const cuts: (() => void)[] = [];
  let isBlocked = false;
  await page.routeWebSocket(/\/rt\/v1/, (socket) => {
    if (isBlocked) {
      void socket.close({ code: 1012 });
      return;
    }
    const server = socket.connectToServer();
    cuts.push(() => {
      void server.close();
      void socket.close({ code: 1012 });
    });
  });
  const live = page.waitForEvent('websocket');
  await openAs(page, anh);
  await live;
  await expect(bubble(page, 'Before')).toBeVisible();
  // A second conversation: read once, then left.
  const token = await tokenOf(request, thu);
  const me = await request.get('/v1/me', { headers: await tokenOf(request, anh) });
  const { id: anhId } = (await me.json()) as { id: string };
  const group = await request.post('/v1/conversations/groups', {
    headers: { ...token, 'Idempotency-Key': crypto.randomUUID() },
    data: { title: 'Đà Lạt', member_ids: [anhId] },
  });
  const { id: groupId } = (await group.json()) as { id: string };
  const sayInGroup = (text: string) =>
    request.post(`/v1/conversations/${groupId}/messages`, {
      headers: token,
      data: { client_msg_id: crypto.randomUUID(), type: 'text', content: [{ type: 'text', text }] },
    });
  await sayInGroup('Nhóm 1');
  await openConversation(page, groupId);
  await expect(bubble(page, 'Nhóm 1')).toBeVisible();
  await openConversation(page, id);
  await expect(bubble(page, 'Before')).toBeVisible();

  isBlocked = true;
  for (const cut of cuts.splice(0)) cut();
  for (let number = 1; number <= 5; number++) {
    await say(`Missed ${String(number)}`);
    await sayInGroup(`Nhóm missed ${String(number)}`);
  }
  isBlocked = false;
  await expect(bubble(page, 'Missed 5')).toBeInViewport({ timeout: 30_000 });
  await expect(log(page).locator('p[dir]')).toHaveText([
    'Before',
    ...[1, 2, 3, 4, 5].map((number) => `Missed ${String(number)}`),
  ]);
  // Live again: faster than the poll.
  await expect.poll(() => cuts.length, { timeout: 30_000 }).toBeGreaterThan(0);
  await page.waitForTimeout(1_000);
  await say('Live');
  await expect(bubble(page, 'Live')).toBeVisible(LIVE);
  // The group is caught up in the background: "created", the first one and the five that were missed.
  await expect.poll(async () => (await stored(page, groupId)).length, { timeout: 15_000 }).toBe(7);
  // Complete without any request for its messages.
  await page.route(`**/v1/conversations/${groupId}/messages*`, (route) => route.abort());
  await page.getByRole('link', { name: /Đà Lạt/ }).click();
  await expect(bubble(page, 'Nhóm missed 5')).toBeVisible();
  await expect(bubble(page, 'Nhóm missed 1')).toBeVisible();
});

test('without a WebSocket new messages come with the poll', async ({ page, request }) => {
  const { anh, say, openAs } = await meet(request);
  await page.routeWebSocket(/\/rt\/v1/, (socket) => {
    void socket.close({ code: 1011 });
  });
  await openAs(page, anh);
  await say('Late, but there');
  await expect(bubble(page, 'Late, but there')).toBeVisible({ timeout: 20_000 });
});

test('a version that is too old says so and goes on', async ({ page, request }) => {
  const { anh, say, openAs } = await meet(request);
  await page.routeWebSocket(/\/rt\/v1/, (socket) => {
    void socket.close({ code: 4009 });
  });
  await openAs(page, anh);
  await expect(page.getByText('There is a new version.')).toBeVisible();
  await say('Still here');
  await expect(bubble(page, 'Still here')).toBeVisible({ timeout: 20_000 });
  await page.unrouteAll();
  await page.getByRole('button', { name: 'Reload the page' }).click();
  await expect(bubble(page, 'Still here')).toBeVisible();
});
